using System.Collections.Immutable;
using Serra.Core.Catalog;
using Serra.Core.Results;

namespace Serra.Search;

/// <summary>One workload run to perform: mitigations to enforce and mitigations to audit.</summary>
public sealed record TrialRequest(ImmutableSortedSet<string> Enforce, ImmutableSortedSet<string> Audit, string Purpose);

/// <summary>
/// Runs the workload once. The real implementation (Serra.Workload) launches the process with the
/// requested mitigations, drives the workload and evaluates the oracles; tests substitute synthetic
/// compatibility predicates.
/// </summary>
public interface ITrialExecutor
{
    /// <summary>Runs the workload and returns the evaluated run; <see cref="TrialRun.Passed"/> reflects the oracles.</summary>
    Task<TrialRun> RunAsync(TrialRequest request, CancellationToken cancellationToken);
}

/// <summary>Search tuning. Defaults match the CLI's defaults.</summary>
public sealed class SearchOptions
{
    public TimeSpan Budget { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>Passing runs a configuration needs before it counts as compatible.</summary>
    public int RunsPerConfig { get; init; } = 3;

    /// <summary>Cap on runs for one configuration. Defaults to twice <see cref="RunsPerConfig"/> plus one.</summary>
    public int? MaxRunsPerConfig { get; init; }

    /// <summary>Significance level for the flake test against the baseline.</summary>
    public double Alpha { get; init; } = 0.05;

    public bool AuditPrediction { get; init; } = true;

    public int EffectiveMaxRuns => Math.Max(MaxRunsPerConfig ?? (RunsPerConfig * 2) + 1, RunsPerConfig);
}

/// <summary>What the search may test, and why everything else is out.</summary>
public sealed record SearchPlan(
    ImmutableSortedSet<string> Candidates,
    ImmutableSortedSet<string> AuditCandidates,
    IReadOnlyDictionary<string, TrialMethod> Methods,
    IReadOnlyDictionary<string, string> NotApplicable,
    IReadOnlyDictionary<string, string> Excluded);

/// <summary>Live progress, reported after every run.</summary>
public sealed record SearchProgress(
    string Phase,
    int ConfigurationsTried,
    int RunsCompleted,
    IReadOnlyList<string> CurrentConfig,
    TimeSpan Elapsed,
    TimeSpan Remaining,
    TrialRun? LastRun);

/// <summary>What the search engine returns; the caller wraps it into a <see cref="SearchResult"/>.</summary>
public sealed record SearchOutcome(
    ImmutableSortedSet<string> FinalConfig,
    IReadOnlyList<MitigationOutcome> Mitigations,
    IReadOnlyList<ConfigVerdict> Verdicts,
    IReadOnlyList<TrialRun> Runs,
    ImmutableSortedSet<string> AuditPredicted,
    bool BudgetExhausted,
    ImmutableSortedSet<string> Untested);

/// <summary>Machine and image facts that decide which mitigations a search can test.</summary>
public sealed record PlanContext(
    int Build,
    int ImageBitness,
    bool ShadowStackHardware,
    bool Elevated,
    bool PerImageOnly,
    IReadOnlySet<string>? Include,
    IReadOnlySet<string> Exclude,
    IReadOnlyDictionary<string, string> ProbeFailures);
