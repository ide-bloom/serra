namespace Serra.Core.Workloads;

/// <summary>Whether a workload drives a console program or a windowed application.</summary>
public enum WorkloadKind
{
    Console,
    Gui,
}

/// <summary>
/// A recorded, replayable workload: what to launch, what to do with it, and how to tell whether it
/// behaved like the unmitigated baseline. Stored as YAML under <c>workloads/&lt;app&gt;.yaml</c>.
/// </summary>
public sealed class Workload
{
    public required string Name { get; set; }

    public WorkloadKind Kind { get; set; }

    public required TargetSpec Target { get; set; }

    /// <summary>How long one run may take before Serra terminates the process tree.</summary>
    public int TimeoutSeconds { get; set; } = 60;

    public ConsoleSpec Console { get; set; } = new();

    public List<GuiStep> Steps { get; } = [];

    public OracleOptions Oracles { get; set; } = new();

    /// <summary>The file the workload was loaded from; relative paths resolve against its folder.</summary>
    public string? SourcePath { get; set; }

    /// <summary>The image file name policies are keyed on, for example <c>app.exe</c>.</summary>
    public string ImageName => Path.GetFileName(Target.Executable);

    /// <summary>Resolves a path from the workload against the workload file's folder.</summary>
    public string ResolvePath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var expanded = Environment.ExpandEnvironmentVariables(path);
        if (Path.IsPathFullyQualified(expanded) || expanded.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return expanded;
        }

        var baseDir = SourcePath is null ? Environment.CurrentDirectory : Path.GetDirectoryName(Path.GetFullPath(SourcePath))!;
        return Path.GetFullPath(Path.Combine(baseDir, expanded));
    }

    public string ResolvedExecutable => ResolvePath(Target.Executable);

    /// <summary>Arguments with environment variables (<c>%NAME%</c>) expanded.</summary>
    public IReadOnlyList<string> ResolvedArguments => [.. Target.Arguments.Select(Environment.ExpandEnvironmentVariables)];

    public string ResolvedWorkingDirectory =>
        Target.WorkingDirectory is { Length: > 0 } wd ? ResolvePath(wd) : Path.GetDirectoryName(ResolvedExecutable)!;
}

/// <summary>The process a workload launches.</summary>
public sealed class TargetSpec
{
    public required string Executable { get; set; }

    public List<string> Arguments { get; } = [];

    public string? WorkingDirectory { get; set; }

    public Dictionary<string, string> Environment { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Console workload input and expectations.</summary>
public sealed class ConsoleSpec
{
    /// <summary>Text written to standard input, after which the stream is closed.</summary>
    public string? Stdin { get; set; }

    /// <summary>When set, the run only completes if the process exits with this code.</summary>
    public int? ExpectedExitCode { get; set; }

    /// <summary>Regular expressions that must each match somewhere in standard output.</summary>
    public List<string> StdoutPatterns { get; } = [];

    /// <summary>Regular expressions that must each match somewhere in standard error.</summary>
    public List<string> StderrPatterns { get; } = [];

    public List<FileExpectation> Files { get; } = [];
}

/// <summary>An output file the workload must produce.</summary>
public sealed class FileExpectation
{
    public required string Path { get; set; }

    /// <summary>The expected SHA-256 (hex). When omitted the baseline's hash is the oracle.</summary>
    public string? Sha256 { get; set; }
}

/// <summary>Which oracles decide whether a mitigated run behaved like the baseline.</summary>
public sealed class OracleOptions
{
    public bool ExitCode { get; set; } = true;

    public bool NoCrash { get; set; } = true;

    public bool NoEnforcementEvents { get; set; } = true;

    public bool Checkpoints { get; set; } = true;

    /// <summary>Maximum Hamming distance between perceptual hashes; null disables screenshot comparison.</summary>
    public int? ScreenshotTolerance { get; set; }
}

/// <summary>The kinds of GUI workload step.</summary>
public enum GuiStepKind
{
    Launch,
    WaitWindow,
    Invoke,
    SetValue,
    Select,
    Keys,
    Wait,
    ExpectElement,
    ExpectValue,
    ExpectTitle,
    ExpectFile,
    Screenshot,
    Close,
}

/// <summary>Finds a UI Automation element. All set properties must match.</summary>
public sealed class ElementSelector
{
    public string? AutomationId { get; set; }

    public string? Name { get; set; }

    public string? ClassName { get; set; }

    public string? ControlType { get; set; }

    public bool IsEmpty => AutomationId is null && Name is null && ClassName is null && ControlType is null;

    public override string ToString()
    {
        var parts = new List<string>();
        if (AutomationId is not null)
        {
            parts.Add($"automationId={AutomationId}");
        }

        if (Name is not null)
        {
            parts.Add($"name={Name}");
        }

        if (ClassName is not null)
        {
            parts.Add($"className={ClassName}");
        }

        if (ControlType is not null)
        {
            parts.Add($"controlType={ControlType}");
        }

        return string.Join(", ", parts);
    }
}

/// <summary>
/// One step of a GUI workload. Which properties apply depends on <see cref="Kind"/>; expectation steps
/// without an explicit value become checkpoints whose value the baseline establishes.
/// </summary>
public sealed class GuiStep
{
    public GuiStepKind Kind { get; set; }

    public ElementSelector Element { get; set; } = new();

    /// <summary>Value to set, item to select, text to type, or expected value.</summary>
    public string? Value { get; set; }

    /// <summary>Window title to wait for or expect.</summary>
    public string? Title { get; set; }

    /// <summary>Keys pressed together, for example <c>[CONTROL, S]</c>.</summary>
    public List<string> Keys { get; } = [];

    public string? Path { get; set; }

    public string? Sha256 { get; set; }

    /// <summary>Name of a screenshot checkpoint.</summary>
    public string? Name { get; set; }

    public double TimeoutSeconds { get; set; } = 10;

    /// <summary>Delay for <see cref="GuiStepKind.Wait"/>.</summary>
    public double Seconds { get; set; }

    /// <summary>True for steps that compare something against an expected or baseline value.</summary>
    public bool IsCheckpoint => Kind is GuiStepKind.ExpectElement or GuiStepKind.ExpectValue or GuiStepKind.ExpectTitle
        or GuiStepKind.ExpectFile or GuiStepKind.Screenshot;
}
