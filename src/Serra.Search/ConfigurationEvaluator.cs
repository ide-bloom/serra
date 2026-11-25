using System.Collections.Immutable;
using System.Globalization;
using Serra.Core.Results;
using Serra.Core.Stats;

namespace Serra.Search;

/// <summary>Thrown inside the search when the time budget is spent; the engine reports the best proven result.</summary>
internal sealed class BudgetExhaustedException : Exception
{
    public BudgetExhaustedException()
        : base("The search time budget is exhausted.")
    {
    }
}

/// <summary>
/// Evaluates configurations under flake control and caches every verdict, so the delta debugger and
/// the minimizer never pay twice for the same configuration.
/// </summary>
internal sealed class ConfigurationEvaluator(
    ITrialExecutor executor,
    SearchOptions options,
    int baselineFailures,
    int baselineRuns,
    DateTimeOffset deadline,
    TimeProvider time,
    Action<TrialRun, IReadOnlyList<string>> onRun,
    Action<ConfigVerdict> onVerdict)
{
    private readonly Dictionary<string, ConfigVerdict> _cache = new(StringComparer.Ordinal);
    private readonly List<ConfigVerdict> _verdicts = [];

    public IReadOnlyList<ConfigVerdict> Verdicts => _verdicts;

    public static string Key(IEnumerable<string> config) => string.Join("+", config.Order(StringComparer.Ordinal));

    public bool TryGetCached(ImmutableSortedSet<string> config, out ConfigVerdict verdict) => _cache.TryGetValue(Key(config), out verdict!);

    public void EnsureBudget()
    {
        if (time.GetUtcNow() >= deadline)
        {
            throw new BudgetExhaustedException();
        }
    }

    public async Task<TrialRun> RunOnceAsync(TrialRequest request, CancellationToken cancellationToken)
    {
        EnsureBudget();
        var run = await executor.RunAsync(request, cancellationToken).ConfigureAwait(false);
        onRun(run, request.Enforce);
        return run;
    }

    public async Task<ConfigVerdict> EvaluateAsync(ImmutableSortedSet<string> config, string purpose, CancellationToken cancellationToken)
    {
        var key = Key(config);
        if (_cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        ConfigVerdict verdict;
        if (config.IsEmpty)
        {
            // The unmitigated workload is the baseline itself.
            verdict = new ConfigVerdict(key, [], true, baselineRuns - baselineFailures, baselineFailures, null, "baseline (no mitigations)", [], false);
        }
        else
        {
            verdict = await RunUntilDecidedAsync(config, key, purpose, cancellationToken).ConfigureAwait(false);
        }

        _cache[key] = verdict;
        _verdicts.Add(verdict);
        onVerdict(verdict);
        return verdict;
    }

    private async Task<ConfigVerdict> RunUntilDecidedAsync(ImmutableSortedSet<string> config, string key, string purpose, CancellationToken cancellationToken)
    {
        int passes = 0, failures = 0;
        var runIds = new List<string>();
        TrialRun? firstFailure = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var run = await RunOnceAsync(new TrialRequest(config, [], purpose), cancellationToken).ConfigureAwait(false);
            runIds.Add(run.Id);
            if (run.Passed)
            {
                passes++;
            }
            else
            {
                failures++;
                firstFailure ??= run;
            }

            var hard = HardEvidence(run, config);
            var (decision, p) = FlakeStatistics.Decide(passes, failures, options.RunsPerConfig, options.EffectiveMaxRuns,
                baselineFailures, baselineRuns, options.Alpha, hard is not null);
            if (decision == ConfigDecision.NeedMoreRuns)
            {
                continue;
            }

            var compatible = decision == ConfigDecision.Compatible;
            string reason;
            if (hard is not null)
            {
                reason = $"enforcement event {hard.EventId} for {hard.MitigationId} in {run.Id}: {hard.Detail}";
            }
            else if (compatible)
            {
                reason = failures == 0
                    ? $"passed {passes}/{passes} runs"
                    : string.Create(CultureInfo.InvariantCulture, $"passed {passes} of {passes + failures} runs; failures within baseline flake rate (p={p:0.###})");
            }
            else
            {
                var violation = firstFailure is { Violations.Count: > 0 } ff ? ff.Violations[0] : null;
                var why = violation is null ? "runs failed" : $"{violation.Oracle}: expected {violation.Expected}, got {violation.Actual}";
                reason = p is { } pv
                    ? string.Create(CultureInfo.InvariantCulture, $"failed {failures} of {passes + failures} runs (p={pv:0.###} against baseline {baselineFailures}/{baselineRuns}); {why}")
                    : $"failed {failures} of {passes + failures} runs without reaching {options.RunsPerConfig} passes; {why}";
            }

            return new ConfigVerdict(key, [.. config], compatible, passes, failures, p, reason, runIds, hard is not null);
        }
    }

    /// <summary>An enforcement event for a mitigation under test is deterministic proof, never flake.</summary>
    public static MitigationEventRecord? HardEvidence(TrialRun run, IReadOnlySet<string> config) =>
        run.Events.FirstOrDefault(e => !e.IsAudit && e.MitigationId is not null && config.Contains(e.MitigationId));
}
