using System.Runtime.Versioning;
using System.Text.Json;
using Serra.Core.Catalog;
using Serra.Core.Platform;

namespace Serra.Policy;

/// <summary>Raised when a policy operation needs an elevated process.</summary>
public sealed class ElevationRequiredException : Exception
{
    public ElevationRequiredException()
        : base("This operation changes machine-wide settings and must run from an elevated terminal.")
    {
    }

    public ElevationRequiredException(string message)
        : base(message)
    {
    }

    public ElevationRequiredException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Applies Exploit Protection policies with a journal and a full backup, and rolls them back exactly.
/// The backup holds both the exported XML (for people) and the raw per-image registry values (for exact restore).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PolicyService(Journal journal, IImageSettingsStore store, ProcessMitigationCmdlets cmdlets, string backupsDirectory)
{
    public static PolicyService CreateDefault() =>
        new(new Journal(SerraPaths.JournalDirectory), new RegistryImageSettingsStore(), new ProcessMitigationCmdlets(), SerraPaths.BackupsDirectory);

    public Journal Journal => journal;

    public async Task<JournalEntry> ApplyAsync(string policyPath, CancellationToken cancellationToken)
    {
        RequireElevation();
        var document = ExploitProtectionXml.Parse(await File.ReadAllTextAsync(policyPath, cancellationToken).ConfigureAwait(false));
        if (document.HasSystemConfig)
        {
            throw new InvalidDataException("The policy contains system-wide settings (SystemConfig). Serra only applies per-application settings.");
        }

        if (document.Apps.Count == 0)
        {
            throw new InvalidDataException("The policy contains no applications.");
        }

        var images = document.Apps.Select(a => a.Executable).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        images.ForEach(ExploitProtectionXml.ValidateExecutable);
        var snapshots = images.Select(store.Capture).ToList();

        var backup = Path.Combine(backupsDirectory, $"{DateTimeOffset.UtcNow:yyyyMMddTHHmmss}-{Guid.NewGuid():N}"[..24]);
        Directory.CreateDirectory(backup);
        await File.WriteAllTextAsync(Path.Combine(backup, "snapshots.json"),
            JsonSerializer.Serialize(snapshots, PolicyJsonContext.Default.ListImageSettingsSnapshot), cancellationToken).ConfigureAwait(false);
        File.Copy(policyPath, Path.Combine(backup, "policy.xml"), overwrite: true);
        await cmdlets.ExportRegistryConfigAsync(Path.Combine(backup, "before.xml"), cancellationToken).ConfigureAwait(false);

        var entry = journal.Begin(JournalOperation.PolicyApply, snapshots, backup, Path.GetFullPath(policyPath), note: string.Join(", ", images));
        try
        {
            await cmdlets.ImportPolicyAsync(policyPath, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // A failed import must not leave half-applied settings behind.
            foreach (var snapshot in snapshots)
            {
                store.Restore(snapshot);
            }

            journal.Transition(entry, JournalState.Recovered);
            throw;
        }

        return journal.Transition(entry, JournalState.Completed);
    }

    /// <summary>The most recent completed apply that has not been rolled back.</summary>
    public JournalEntry? LatestApply() =>
        journal.List().LastOrDefault(e => e.Operation == JournalOperation.PolicyApply && e.State == JournalState.Completed);

    public JournalEntry Rollback(string? applyId = null)
    {
        RequireElevation();
        var target = applyId is null ? LatestApply() : journal.Get(applyId);
        if (target is null || target.Operation != JournalOperation.PolicyApply || target.State != JournalState.Completed)
        {
            throw new InvalidOperationException(applyId is null ? "There is no applied policy to roll back." : $"'{applyId}' is not an applied policy that can be rolled back.");
        }

        var entry = journal.Begin(JournalOperation.PolicyRollback, target.Restore, target.BackupDirectory, target.PolicyPath, target.Id);
        foreach (var snapshot in target.Restore.Reverse())
        {
            store.Restore(snapshot);
        }

        journal.Transition(target, JournalState.RolledBack);
        return journal.Transition(entry, JournalState.Completed);
    }

    private static void RequireElevation()
    {
        if (!Elevation.IsElevated)
        {
            throw new ElevationRequiredException();
        }
    }
}
