namespace Serra.Core.Results;

/// <summary>One process observed in a trial's job object.</summary>
public sealed record ProcessRecord(int ProcessId, int? ParentProcessId, string ImagePath, uint? ExitCode, bool AbnormalExit);

/// <summary>A Security-Mitigations event attributed to a trial's process tree.</summary>
public sealed record MitigationEventRecord(
    int EventId,
    DateTimeOffset Time,
    int ProcessId,
    string ProcessPath,
    string? MitigationId,
    bool IsAudit,
    string Detail);

/// <summary>A sign that a process crashed: a failure exit status, a WER report or an Application Error event.</summary>
public sealed record CrashSignal(string Source, int ProcessId, string Image, string Detail);

/// <summary>The outcome of one workload step or console expectation.</summary>
public sealed record StepResult(int Index, string Step, bool Passed, string? Detail);

/// <summary>An oracle that a run broke, with what the baseline expected and what the run produced.</summary>
public sealed record OracleViolation(string Oracle, string Expected, string Actual);

/// <summary>
/// Everything one workload run produced, mitigated or not. The oracle evaluator compares these
/// against the baseline; the report shows them as evidence.
/// </summary>
public sealed record TrialRun
{
    public required string Id { get; init; }

    public required string Purpose { get; init; }

    public DateTimeOffset Started { get; init; }

    public double DurationMs { get; init; }

    public IReadOnlyList<string> Enforced { get; init; } = [];

    public IReadOnlyList<string> Audited { get; init; } = [];

    /// <summary>Mitigations applied as temporary per-image settings rather than creation attributes.</summary>
    public IReadOnlyList<string> AppliedPerImage { get; init; } = [];

    public bool Launched { get; init; }

    public string? LaunchError { get; init; }

    public uint? ExitCode { get; init; }

    public bool TimedOut { get; init; }

    /// <summary>True when the workload ran to the end: every step and console expectation passed.</summary>
    public bool Completed { get; init; }

    public IReadOnlyList<ProcessRecord> Processes { get; init; } = [];

    public IReadOnlyList<MitigationEventRecord> Events { get; init; } = [];

    public IReadOnlyList<CrashSignal> Crashes { get; init; } = [];

    public IReadOnlyList<StepResult> Steps { get; init; } = [];

    /// <summary>Checkpoint values (UI values, titles, file hashes) keyed by a stable checkpoint id.</summary>
    public IReadOnlyDictionary<string, string> Checkpoints { get; init; } = new Dictionary<string, string>();

    /// <summary>Perceptual hashes of screenshot checkpoints, keyed by checkpoint name.</summary>
    public IReadOnlyDictionary<string, ulong> Screenshots { get; init; } = new Dictionary<string, ulong>();

    public IReadOnlyList<OracleViolation> Violations { get; init; } = [];

    public bool Passed { get; init; }
}

/// <summary>What the unmitigated workload does, established from several baseline runs.</summary>
public sealed record Oracle
{
    public uint? ExpectedExitCode { get; init; }

    public IReadOnlyDictionary<string, string> Checkpoints { get; init; } = new Dictionary<string, string>();

    public IReadOnlyDictionary<string, ulong> Screenshots { get; init; } = new Dictionary<string, ulong>();
}

/// <summary>The baseline: N unmitigated runs, the oracle they establish and the measured flake rate.</summary>
public sealed record BaselineResult
{
    public required string App { get; init; }

    public DateTimeOffset Created { get; init; }

    public required MachineInfo Machine { get; init; }

    public required Oracle Oracle { get; init; }

    public int Runs { get; init; }

    public int Failures { get; init; }

    public double FlakeRate => Runs == 0 ? 0 : (double)Failures / Runs;

    public IReadOnlyList<TrialRun> RunRecords { get; init; } = [];
}

/// <summary>The machine a baseline or search ran on.</summary>
public sealed record MachineInfo(
    string Name,
    int Build,
    int Revision,
    string DisplayVersion,
    string Architecture,
    bool Elevated,
    bool ShadowStackHardware);
