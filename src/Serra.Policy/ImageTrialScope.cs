using System.Runtime.Versioning;

namespace Serra.Policy;

/// <summary>
/// Applies per-image settings for exactly one trial. The image's previous settings are journaled
/// before anything changes and restored when the scope is disposed; if Serra dies first, startup
/// recovery restores them from the journal.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ImageTrialScope : IAsyncDisposable
{
    private readonly Journal _journal;
    private readonly IImageSettingsStore _store;
    private JournalEntry? _entry;

    private ImageTrialScope(Journal journal, IImageSettingsStore store)
    {
        _journal = journal;
        _store = store;
    }

    public static async Task<ImageTrialScope> ApplyAsync(Journal journal, IImageSettingsStore store, ProcessMitigationCmdlets cmdlets,
        string image, IReadOnlyCollection<string> cmdletOptions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(cmdlets);
        var scope = new ImageTrialScope(journal, store);
        if (cmdletOptions.Count == 0)
        {
            return scope;
        }

        if (!Elevation.IsElevated)
        {
            throw new ElevationRequiredException("Per-image trial settings require an elevated terminal.");
        }

        var snapshot = store.Capture(image);
        scope._entry = journal.Begin(JournalOperation.ImageTrial, [snapshot], note: $"{image}: {string.Join(",", cmdletOptions)}");
        try
        {
            await cmdlets.SetImageAsync(image, cmdletOptions, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await scope.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return scope;
    }

    public ValueTask DisposeAsync()
    {
        if (_entry is { } entry)
        {
            _entry = null;
            foreach (var snapshot in entry.Restore)
            {
                _store.Restore(snapshot);
            }

            _journal.Transition(entry, JournalState.Completed);
        }

        return ValueTask.CompletedTask;
    }
}
