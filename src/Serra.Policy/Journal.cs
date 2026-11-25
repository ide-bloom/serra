using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serra.Policy;

/// <summary>A registry value captured byte for byte.</summary>
public sealed record RegistryValueSnapshot(string Name, string Kind, string Data);

/// <summary>A registry key and everything under it.</summary>
public sealed record RegistryKeySnapshot(IReadOnlyList<RegistryValueSnapshot> Values, IReadOnlyDictionary<string, RegistryKeySnapshot> SubKeys);

/// <summary>The complete per-image settings for one image (its Image File Execution Options key), or the fact that there were none.</summary>
public sealed record ImageSettingsSnapshot(string Image, bool Existed, RegistryKeySnapshot? Key);

/// <summary>Reads and restores per-image settings. The Windows implementation works on Image File Execution Options.</summary>
public interface IImageSettingsStore
{
    ImageSettingsSnapshot Capture(string image);

    /// <summary>Puts the image's settings back exactly as captured, deleting anything added since.</summary>
    void Restore(ImageSettingsSnapshot snapshot);
}

/// <summary>Kinds of journaled operation.</summary>
public enum JournalOperation
{
    /// <summary>Temporary per-image settings for one search trial.</summary>
    ImageTrial,

    /// <summary>A policy applied with <c>serra apply</c>.</summary>
    PolicyApply,

    /// <summary>A <c>serra rollback</c> of an earlier apply.</summary>
    PolicyRollback,
}

/// <summary>Lifecycle of a journal entry.</summary>
public enum JournalState
{
    /// <summary>Written before the system change; if Serra stops now, recovery restores the snapshots.</summary>
    Pending,

    /// <summary>The operation finished normally.</summary>
    Completed,

    /// <summary>An unfinished operation that startup recovery restored.</summary>
    Recovered,

    /// <summary>A completed apply that a later rollback undid.</summary>
    RolledBack,
}

/// <summary>
/// One journal record. <see cref="Restore"/> is always the state recovery must put back if the
/// operation did not finish: the "before" settings for trials and applies, and the target state for rollbacks.
/// </summary>
public sealed record JournalEntry
{
    public required string Id { get; init; }

    public JournalOperation Operation { get; init; }

    public JournalState State { get; init; }

    public DateTimeOffset Created { get; init; }

    public DateTimeOffset? Updated { get; init; }

    public int ProcessId { get; init; }

    public IReadOnlyList<ImageSettingsSnapshot> Restore { get; init; } = [];

    public string? BackupDirectory { get; init; }

    public string? PolicyPath { get; init; }

    /// <summary>For a rollback, the apply entry it undoes.</summary>
    public string? RollsBack { get; init; }

    public string? Note { get; init; }
}

/// <summary>
/// The crash-safe journal in <c>%ProgramData%\Serra\journal</c>. Every system change is recorded as
/// Pending before it happens, and each record is replaced atomically, so whatever point Serra stops
/// at, recovery knows exactly what to restore.
/// </summary>
public sealed class Journal
{
    public Journal(string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        Directory = Path.GetFullPath(directory);
    }

    public string Directory { get; }

    public JournalEntry Begin(JournalOperation operation, IReadOnlyList<ImageSettingsSnapshot> restore, string? backupDirectory = null,
        string? policyPath = null, string? rollsBack = null, string? note = null)
    {
        var entry = new JournalEntry
        {
            Id = $"{DateTimeOffset.UtcNow:yyyyMMddTHHmmssfff}-{Guid.NewGuid():N}"[..34],
            Operation = operation,
            State = JournalState.Pending,
            Created = DateTimeOffset.UtcNow,
            ProcessId = Environment.ProcessId,
            Restore = restore,
            BackupDirectory = backupDirectory,
            PolicyPath = policyPath,
            RollsBack = rollsBack,
            Note = note,
        };
        Write(entry);
        return entry;
    }

    public JournalEntry Transition(JournalEntry entry, JournalState state)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var updated = entry with { State = state, Updated = DateTimeOffset.UtcNow };
        Write(updated);
        return updated;
    }

    public IReadOnlyList<JournalEntry> List()
    {
        if (!System.IO.Directory.Exists(Directory))
        {
            return [];
        }

        var entries = new List<JournalEntry>();
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*.json"))
        {
            using var stream = File.OpenRead(file);
            var entry = JsonSerializer.Deserialize(stream, PolicyJsonContext.Default.JournalEntry);
            if (entry is not null)
            {
                entries.Add(entry);
            }
        }

        return [.. entries.OrderBy(e => e.Created).ThenBy(e => e.Id, StringComparer.Ordinal)];
    }

    public IReadOnlyList<JournalEntry> Pending() => [.. List().Where(e => e.State == JournalState.Pending)];

    public JournalEntry? Get(string id) => List().FirstOrDefault(e => e.Id == id);

    private void Write(JournalEntry entry)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var path = Path.Combine(Directory, entry.Id + ".json");
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, entry, PolicyJsonContext.Default.JournalEntry);
            // Flush to disk before the rename so a power loss cannot leave a renamed but empty record.
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>Result of replaying the journal at startup.</summary>
public sealed record RecoveryReport(IReadOnlyList<JournalEntry> Recovered, IReadOnlyList<(JournalEntry Entry, string Error)> Failed);

/// <summary>Replays unfinished journal entries so an interrupted trial or apply never leaves settings behind.</summary>
public sealed class JournalRecovery(Journal journal, IImageSettingsStore store)
{
    public RecoveryReport Recover()
    {
        var recovered = new List<JournalEntry>();
        var failed = new List<(JournalEntry, string)>();
        foreach (var entry in journal.Pending())
        {
            // An entry written by a still-running Serra (a parallel search, say) is not abandoned.
            if (entry.ProcessId != Environment.ProcessId && IsAlive(entry.ProcessId, entry.Created))
            {
                continue;
            }

            try
            {
                foreach (var snapshot in entry.Restore.Reverse())
                {
                    store.Restore(snapshot);
                }

                recovered.Add(journal.Transition(entry, JournalState.Recovered));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException)
            {
                failed.Add((entry, ex.Message));
            }
        }

        return new RecoveryReport(recovered, failed);
    }

    private static bool IsAlive(int processId, DateTimeOffset created)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            // A reused PID belongs to a process that started after the entry was written.
            return !process.HasExited && process.StartTime.ToUniversalTime() <= created.UtcDateTime
                && process.ProcessName.StartsWith("serra", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return false;
        }
    }
}

/// <summary>Source-generated JSON metadata for policy, journal and fleet types.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(JournalEntry))]
[JsonSerializable(typeof(List<ImageSettingsSnapshot>))]
[JsonSerializable(typeof(FleetMergeResult))]
public sealed partial class PolicyJsonContext : JsonSerializerContext;
