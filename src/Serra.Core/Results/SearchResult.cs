namespace Serra.Core.Results;

/// <summary>Where a mitigation ended up after a search.</summary>
public enum MitigationStatus
{
    /// <summary>Part of the strongest proven-compatible configuration.</summary>
    Enabled,

    /// <summary>Proven to break the workload, alone or in combination.</summary>
    Incompatible,

    /// <summary>Left out because a mitigation it requires is incompatible, or it conflicts with an enabled one.</summary>
    Blocked,

    /// <summary>The time budget ran out before the mitigation was proven either way.</summary>
    Untested,

    /// <summary>Cannot be tested here: wrong build, bitness or hardware, or it needs elevation.</summary>
    NotApplicable,

    /// <summary>Removed with --exclude or not named in --include.</summary>
    Excluded,
}

/// <summary>One link in the chain of evidence behind a mitigation's status.</summary>
public sealed record Evidence(string Kind, string? TrialId, string Detail, int? EventId = null);

/// <summary>A mitigation's final status and the evidence for it.</summary>
public sealed record MitigationOutcome(
    string Id,
    string Name,
    MitigationStatus Status,
    int Weight,
    string Method,
    IReadOnlyList<Evidence> Evidence);

/// <summary>The decision about one configuration, from one or more runs under flake control.</summary>
public sealed record ConfigVerdict(
    string Key,
    IReadOnlyList<string> Config,
    bool Compatible,
    int Passes,
    int Failures,
    double? PValue,
    string Reason,
    IReadOnlyList<string> RunIds,
    bool HardEvidence);

/// <summary>A hardening score: enabled weight over the weight possible on this build.</summary>
public sealed record HardeningScore(int Achieved, int Maximum, IReadOnlyList<ScoreLine> Lines)
{
    public double Percent => Maximum == 0 ? 0 : Math.Round(100.0 * Achieved / Maximum, 1);
}

/// <summary>One mitigation's contribution to the score.</summary>
public sealed record ScoreLine(string Id, int Weight, bool Counted, bool Enabled, string Rationale);

/// <summary>Everything a search produced; saved as <c>runs/&lt;app&gt;/search.json</c>.</summary>
public sealed record SearchResult
{
    public required string App { get; init; }

    public required string Executable { get; init; }

    public required MachineInfo Machine { get; init; }

    public DateTimeOffset Started { get; init; }

    public DateTimeOffset Finished { get; init; }

    public double BudgetMinutes { get; init; }

    public bool BudgetExhausted { get; init; }

    public int RunsPerConfig { get; init; }

    public int BaselineRuns { get; init; }

    public int BaselineFailures { get; init; }

    public string TrialMode { get; init; } = "auto";

    public IReadOnlyList<string> FinalConfig { get; init; } = [];

    public IReadOnlyList<string> AuditPredicted { get; init; } = [];

    public IReadOnlyList<MitigationOutcome> Mitigations { get; init; } = [];

    public required HardeningScore Score { get; init; }

    public IReadOnlyList<ConfigVerdict> Verdicts { get; init; } = [];

    public IReadOnlyList<TrialRun> Runs { get; init; } = [];

    public IReadOnlyList<string> Untested { get; init; } = [];
}
