namespace Serra.Core.Results;

/// <summary>What the UI Automation host (serra-uia) reports after replaying a GUI workload.</summary>
public sealed record GuiReplayResult
{
    public IReadOnlyList<StepResult> Steps { get; init; } = [];

    public IReadOnlyDictionary<string, string> Checkpoints { get; init; } = new Dictionary<string, string>();

    public IReadOnlyDictionary<string, ulong> Screenshots { get; init; } = new Dictionary<string, ulong>();

    /// <summary>True when every step passed.</summary>
    public bool Completed { get; init; }

    /// <summary>True when the workload closed the application itself (a close step).</summary>
    public bool ClosedApplication { get; init; }

    public string? Error { get; init; }
}
