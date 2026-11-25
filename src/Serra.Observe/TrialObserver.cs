using System.Globalization;
using Serra.Core.Catalog;
using Serra.Core.Platform;
using Serra.Core.Results;

namespace Serra.Observe;

/// <summary>What the observer attributed to one trial.</summary>
public sealed record Observation(IReadOnlyList<MitigationEventRecord> Events, IReadOnlyList<CrashSignal> Crashes);

/// <summary>
/// Collects the evidence for one trial after it ends: Security-Mitigations events (enforce and audit)
/// and crash signals for the trial's process tree, plus failure exit statuses from the job.
/// Events are matched on process id within the trial's time window, and on image path, so a
/// recycled PID from an unrelated process cannot be blamed.
/// </summary>
public sealed class TrialObserver(MitigationCatalog catalog)
{
    /// <summary>
    /// The event log delivers Security-Mitigations events asynchronously; on Windows 11 they typically
    /// become visible about a second after the process exits, so wait this long before querying.
    /// </summary>
    public TimeSpan SettleDelay { get; init; } = TimeSpan.FromMilliseconds(1500);

    /// <summary>
    /// How long to keep polling for events after an anomalous run (a failure exit status or an
    /// incomplete workload); events can land in the log well after the process has exited.
    /// </summary>
    public TimeSpan AnomalyWait { get; init; } = TimeSpan.FromSeconds(3);

    /// <param name="started">When the trial started.</param>
    /// <param name="ended">When the trial ended.</param>
    /// <param name="processes">The trial's process tree.</param>
    /// <param name="processIds">Every process id seen in the trial's job.</param>
    /// <param name="anomalous">True when the run looks wrong or audits mitigations, so evidence is worth waiting for.</param>
    /// <param name="cancellationToken">Cancels the collection.</param>
    public async Task<Observation> CollectAsync(DateTimeOffset started, DateTimeOffset ended, IReadOnlyList<ProcessRecord> processes,
        IReadOnlyCollection<int> processIds, bool anomalous, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(processIds);
        await Task.Delay(SettleDelay, cancellationToken).ConfigureAwait(false);

        var pids = processIds.Concat(processes.Select(p => p.ProcessId)).ToHashSet();
        var images = processes.Select(p => Path.GetFileName(p.ImagePath)).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var since = started.AddSeconds(-1).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var until = ended.AddSeconds(5);

        var events = QueryEvents(since, until, pids, images);
        var deadline = DateTime.UtcNow + AnomalyWait;
        while (anomalous && events.Count == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            events = QueryEvents(since, until, pids, images);
        }

        return new Observation(events, CollectCrashes(since, processes, pids, images));
    }

    private List<MitigationEventRecord> QueryEvents(string since, DateTimeOffset until, HashSet<int> pids, HashSet<string> images)
    {
        var events = new List<MitigationEventRecord>();
        foreach (var channel in (string[])[MitigationEventParser.KernelChannel, MitigationEventParser.UserChannel])
        {
            foreach (var xml in EventLogReader.Query(channel, $"*[System[TimeCreated[@SystemTime>='{since}']]]"))
            {
                var raw = MitigationEventParser.ParseXml(xml);
                var pid = MitigationEventParser.ProcessIdOf(raw);
                if (pid is null || !pids.Contains(pid.Value) || raw.Time > until)
                {
                    continue;
                }

                var path = raw.Data.GetValueOrDefault("ProcessPath");
                if (path is not null && images.Count > 0 && !images.Contains(Path.GetFileName(path)))
                {
                    continue;
                }

                events.Add(MitigationEventParser.ToRecord(raw, catalog));
            }
        }

        return events;
    }

    private static List<CrashSignal> CollectCrashes(string since, IReadOnlyList<ProcessRecord> processes, HashSet<int> pids, HashSet<string> images)
    {
        var crashes = new List<CrashSignal>();
        foreach (var p in processes)
        {
            if (p.ExitCode is { } code && ExitCodes.IsCrash(code) && code != ExitCodes.TerminatedBySerra)
            {
                crashes.Add(new CrashSignal("exit status", p.ProcessId, Path.GetFileName(p.ImagePath), ExitCodes.Describe(code)));
            }
        }

        var crashQuery = $"*[System[(EventID=1000 or EventID=1001) and TimeCreated[@SystemTime>='{since}']]]";
        foreach (var xml in EventLogReader.Query("Application", crashQuery))
        {
            var crash = MitigationEventParser.ToCrash(MitigationEventParser.ParseXml(xml));
            if (crash is null)
            {
                continue;
            }

            var matchesPid = crash.ProcessId != 0 && pids.Contains(crash.ProcessId);
            var matchesImage = crash.ProcessId == 0 && images.Contains(crash.Image);
            if (matchesPid || matchesImage)
            {
                crashes.Add(crash);
            }
        }

        return crashes;
    }
}
