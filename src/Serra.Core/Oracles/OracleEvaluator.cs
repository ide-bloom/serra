using System.Globalization;
using Serra.Core.Catalog;
using Serra.Core.Imaging;
using Serra.Core.Platform;
using Serra.Core.Results;
using Serra.Core.Workloads;

namespace Serra.Core.Oracles;

/// <summary>
/// Compares a run against the baseline oracle. Each check is one oracle from the workload's
/// <c>oracles</c> section; every broken oracle becomes a violation the report can show as evidence.
/// </summary>
public static class OracleEvaluator
{
    public static IReadOnlyList<OracleViolation> Evaluate(Workload workload, Oracle oracle, TrialRun run, MitigationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(workload);
        ArgumentNullException.ThrowIfNull(oracle);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(catalog);
        var violations = new List<OracleViolation>();

        if (!run.Launched)
        {
            violations.Add(new OracleViolation("launch", "process starts", run.LaunchError ?? "process did not start"));
            return violations;
        }

        if (!run.Completed)
        {
            var failed = run.Steps.FirstOrDefault(s => !s.Passed);
            var actual = run.TimedOut ? "timed out" : failed is null ? "did not complete" : $"step {failed.Index} ({failed.Step}) failed: {failed.Detail}";
            violations.Add(new OracleViolation("completion", "workload completes", actual));
        }

        if (workload.Oracles.ExitCode && oracle.ExpectedExitCode is { } expected && run.ExitCode != expected)
        {
            violations.Add(new OracleViolation("exit-code", ExitCodes.Describe(expected), run.ExitCode is { } code ? ExitCodes.Describe(code) : "none"));
        }

        if (workload.Oracles.NoCrash && run.Crashes.Count > 0)
        {
            var crash = run.Crashes[0];
            violations.Add(new OracleViolation("no-crash", "no crash or WER report", $"{crash.Source}: {crash.Image} (PID {crash.ProcessId}) {crash.Detail}"));
        }

        if (workload.Oracles.NoEnforcementEvents)
        {
            var underTest = run.Enforced.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var e in run.Events.Where(e => !e.IsAudit && e.MitigationId is not null && underTest.Contains(e.MitigationId)))
            {
                violations.Add(new OracleViolation("no-enforcement-event", $"no {e.MitigationId} enforcement event", $"event {e.EventId}: {e.Detail}"));
            }
        }

        if (workload.Oracles.Checkpoints)
        {
            foreach (var (key, value) in oracle.Checkpoints)
            {
                if (!run.Checkpoints.TryGetValue(key, out var actual))
                {
                    violations.Add(new OracleViolation("checkpoint", $"{key} = {value}", "not reached"));
                }
                else if (!string.Equals(actual, value, StringComparison.Ordinal))
                {
                    violations.Add(new OracleViolation("checkpoint", $"{key} = {value}", actual));
                }
            }
        }

        if (workload.Oracles.ScreenshotTolerance is { } tolerance)
        {
            foreach (var (name, hash) in oracle.Screenshots)
            {
                if (!run.Screenshots.TryGetValue(name, out var actual))
                {
                    violations.Add(new OracleViolation("screenshot", $"{name} captured", "not captured"));
                    continue;
                }

                var distance = PerceptualHash.Distance(hash, actual);
                if (distance > tolerance)
                {
                    violations.Add(new OracleViolation("screenshot", $"{name} within distance {tolerance}", distance.ToString(CultureInfo.InvariantCulture)));
                }
            }
        }

        return violations;
    }

    /// <summary>
    /// Builds the oracle from baseline runs: the most common exit code among completed runs and the
    /// majority value of each checkpoint. Runs that disagree with the oracle count as flaky.
    /// </summary>
    public static (Oracle Oracle, int Failures) BuildOracle(IReadOnlyList<TrialRun> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var good = runs.Where(r => r.Launched && r.Completed && r.Crashes.Count == 0).ToList();
        if (good.Count == 0)
        {
            return (new Oracle(), runs.Count);
        }

        var exitCode = good.Where(r => r.ExitCode is not null)
            .GroupBy(r => r.ExitCode!.Value)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Select(g => (uint?)g.Key)
            .FirstOrDefault();

        var checkpoints = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in good.SelectMany(r => r.Checkpoints.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var majority = good.Where(r => r.Checkpoints.ContainsKey(key))
                .GroupBy(r => r.Checkpoints[key], StringComparer.Ordinal)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                .First();
            checkpoints[key] = majority.Key;
        }

        // Screenshots vary slightly from run to run, so the oracle keeps the first completed run's hash
        // and the tolerance absorbs the noise.
        var screenshots = new Dictionary<string, ulong>(good[0].Screenshots, StringComparer.Ordinal);

        var oracle = new Oracle { ExpectedExitCode = exitCode, Checkpoints = checkpoints, Screenshots = screenshots };
        var failures = runs.Count(r =>
            !(r.Launched && r.Completed && r.Crashes.Count == 0)
            || r.ExitCode != exitCode
            || checkpoints.Any(c => !r.Checkpoints.TryGetValue(c.Key, out var v) || v != c.Value));
        return (oracle, failures);
    }
}
