using System.Globalization;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace Serra.Core.Workloads;

/// <summary>Raised when a workload file is malformed; the message names the offending line.</summary>
public sealed class WorkloadFormatException : Exception
{
    public WorkloadFormatException()
    {
    }

    public WorkloadFormatException(string message)
        : base(message)
    {
    }

    public WorkloadFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Reads and writes workload YAML. Uses YamlDotNet's representation model rather than its
/// reflection-based serializer so that it works unchanged in the Native AOT CLI.
/// </summary>
public static class WorkloadYaml
{
    private static readonly Dictionary<string, GuiStepKind> StepNames = new(StringComparer.Ordinal)
    {
        ["launch"] = GuiStepKind.Launch,
        ["waitWindow"] = GuiStepKind.WaitWindow,
        ["invoke"] = GuiStepKind.Invoke,
        ["setValue"] = GuiStepKind.SetValue,
        ["select"] = GuiStepKind.Select,
        ["keys"] = GuiStepKind.Keys,
        ["wait"] = GuiStepKind.Wait,
        ["expectElement"] = GuiStepKind.ExpectElement,
        ["expectValue"] = GuiStepKind.ExpectValue,
        ["expectTitle"] = GuiStepKind.ExpectTitle,
        ["expectFile"] = GuiStepKind.ExpectFile,
        ["screenshot"] = GuiStepKind.Screenshot,
        ["close"] = GuiStepKind.Close,
    };

    public static Workload Load(string path)
    {
        var workload = Parse(File.ReadAllText(path), path);
        workload.SourcePath = Path.GetFullPath(path);
        return workload;
    }

    public static Workload Parse(string yaml, string? sourceName = null)
    {
        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(yaml));
        }
        catch (YamlException ex)
        {
            throw new WorkloadFormatException($"{sourceName ?? "workload"}: invalid YAML at line {ex.Start.Line}: {ex.Message}", ex);
        }

        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root)
        {
            throw new WorkloadFormatException($"{sourceName ?? "workload"}: the document must be a mapping.");
        }

        var reader = new NodeReader(sourceName ?? "workload");
        return reader.ReadWorkload(root);
    }

    public static void Save(Workload workload, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, Serialize(workload));
    }

    public static string Serialize(Workload workload)
    {
        ArgumentNullException.ThrowIfNull(workload);
        var root = new YamlMappingNode
        {
            { "name", workload.Name },
            { "kind", workload.Kind == WorkloadKind.Gui ? "gui" : "console" },
        };

        var target = new YamlMappingNode { { "executable", workload.Target.Executable } };
        if (workload.Target.Arguments.Count > 0)
        {
            target.Add("arguments", new YamlSequenceNode(workload.Target.Arguments.Select(a => new YamlScalarNode(a) { Style = ScalarStyle.DoubleQuoted })) { Style = SequenceStyle.Flow });
        }

        if (workload.Target.WorkingDirectory is not null)
        {
            target.Add("workingDirectory", workload.Target.WorkingDirectory);
        }

        if (workload.Target.Environment.Count > 0)
        {
            var env = new YamlMappingNode();
            foreach (var (k, v) in workload.Target.Environment.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                env.Add(k, v);
            }

            target.Add("environment", env);
        }

        root.Add("target", target);
        root.Add("timeoutSeconds", workload.TimeoutSeconds.ToString(CultureInfo.InvariantCulture));

        if (workload.Kind == WorkloadKind.Console)
        {
            root.Add("console", WriteConsole(workload.Console));
        }
        else
        {
            var steps = new YamlSequenceNode();
            foreach (var step in workload.Steps)
            {
                steps.Add(WriteStep(step));
            }

            root.Add("steps", steps);
        }

        var oracles = new YamlMappingNode
        {
            { "exitCode", Bool(workload.Oracles.ExitCode) },
            { "noCrash", Bool(workload.Oracles.NoCrash) },
            { "noEnforcementEvents", Bool(workload.Oracles.NoEnforcementEvents) },
            { "checkpoints", Bool(workload.Oracles.Checkpoints) },
        };
        if (workload.Oracles.ScreenshotTolerance is { } tol)
        {
            oracles.Add("screenshotTolerance", tol.ToString(CultureInfo.InvariantCulture));
        }

        root.Add("oracles", oracles);

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        new YamlStream(new YamlDocument(root)).Save(writer, assignAnchors: false);
        var text = writer.ToString();
        // YamlDotNet terminates every document with an explicit end marker; workload files are single documents.
        if (text.EndsWith("...\n", StringComparison.Ordinal) || text.EndsWith("...\r\n", StringComparison.Ordinal))
        {
            text = text[..text.LastIndexOf("...", StringComparison.Ordinal)];
        }

        return text.ReplaceLineEndings("\n");
    }

    private static YamlMappingNode WriteConsole(ConsoleSpec console)
    {
        var node = new YamlMappingNode();
        if (console.Stdin is not null)
        {
            node.Add("stdin", new YamlScalarNode(console.Stdin) { Style = ScalarStyle.DoubleQuoted });
        }

        var expect = new YamlMappingNode();
        if (console.ExpectedExitCode is { } code)
        {
            expect.Add("exitCode", code.ToString(CultureInfo.InvariantCulture));
        }

        if (console.StdoutPatterns.Count > 0)
        {
            expect.Add("stdout", Strings(console.StdoutPatterns));
        }

        if (console.StderrPatterns.Count > 0)
        {
            expect.Add("stderr", Strings(console.StderrPatterns));
        }

        if (console.Files.Count > 0)
        {
            var files = new YamlSequenceNode();
            foreach (var f in console.Files)
            {
                var fm = new YamlMappingNode { { "path", f.Path } };
                if (f.Sha256 is not null)
                {
                    fm.Add("sha256", f.Sha256);
                }

                fm.Style = MappingStyle.Flow;
                files.Add(fm);
            }

            expect.Add("files", files);
        }

        node.Add("expect", expect);
        return node;
    }

    private static YamlMappingNode WriteStep(GuiStep step)
    {
        var name = StepNames.First(p => p.Value == step.Kind).Key;
        var body = new YamlMappingNode { Style = MappingStyle.Flow };
        var e = step.Element;
        if (e.AutomationId is not null)
        {
            body.Add("automationId", Quoted(e.AutomationId));
        }

        if (e.Name is not null)
        {
            body.Add("name", Quoted(e.Name));
        }

        if (e.ClassName is not null)
        {
            body.Add("className", Quoted(e.ClassName));
        }

        if (e.ControlType is not null)
        {
            body.Add("controlType", Quoted(e.ControlType));
        }

        if (step.Title is not null)
        {
            body.Add("title", Quoted(step.Title));
        }

        if (step.Value is not null)
        {
            body.Add(step.Kind == GuiStepKind.Keys ? "text" : step.Kind == GuiStepKind.Select ? "item" : "value", Quoted(step.Value));
        }

        if (step.Keys.Count > 0)
        {
            body.Add("press", new YamlSequenceNode(step.Keys.Select(k => new YamlScalarNode(k))) { Style = SequenceStyle.Flow });
        }

        if (step.Path is not null)
        {
            body.Add("path", Quoted(step.Path));
        }

        if (step.Sha256 is not null)
        {
            body.Add("sha256", step.Sha256);
        }

        if (step.Name is not null)
        {
            body.Add("name", Quoted(step.Name));
        }

        if (step.Kind == GuiStepKind.Wait)
        {
            body.Add("seconds", step.Seconds.ToString(CultureInfo.InvariantCulture));
        }
        else if (step.Kind is GuiStepKind.WaitWindow or GuiStepKind.ExpectElement && Math.Abs(step.TimeoutSeconds - 10) > 0.001)
        {
            body.Add("timeout", step.TimeoutSeconds.ToString(CultureInfo.InvariantCulture));
        }

        return new YamlMappingNode { { name, body } };
    }

    private static YamlScalarNode Quoted(string value) => new(value) { Style = ScalarStyle.DoubleQuoted };

    private static YamlScalarNode Bool(bool value) => new(value ? "true" : "false");

    private static YamlSequenceNode Strings(IEnumerable<string> values) =>
        new(values.Select(v => new YamlScalarNode(v) { Style = ScalarStyle.SingleQuoted }));

    private sealed class NodeReader(string source)
    {
        public Workload ReadWorkload(YamlMappingNode root)
        {
            var name = RequiredString(root, "name");
            var kindText = OptionalString(root, "kind") ?? "console";
            var kind = kindText switch
            {
                "console" => WorkloadKind.Console,
                "gui" => WorkloadKind.Gui,
                _ => throw Fail(root, $"kind must be 'console' or 'gui', not '{kindText}'."),
            };

            var targetNode = Mapping(root, "target") ?? throw Fail(root, "a 'target' mapping is required.");
            var target = new TargetSpec { Executable = RequiredString(targetNode, "executable") };
            target.Arguments.AddRange(StringList(targetNode, "arguments"));
            target.WorkingDirectory = OptionalString(targetNode, "workingDirectory");
            if (Mapping(targetNode, "environment") is { } env)
            {
                foreach (var (k, v) in env.Children)
                {
                    target.Environment[Scalar(k)] = Scalar(v);
                }
            }

            var workload = new Workload { Name = name, Kind = kind, Target = target };
            if (OptionalString(root, "timeoutSeconds") is { } timeout)
            {
                workload.TimeoutSeconds = ParseInt(root, timeout, "timeoutSeconds");
                if (workload.TimeoutSeconds <= 0)
                {
                    throw Fail(root, "timeoutSeconds must be positive.");
                }
            }

            if (Mapping(root, "console") is { } console)
            {
                ReadConsole(console, workload.Console);
            }

            if (Child(root, "steps") is { } stepsNode)
            {
                if (stepsNode is not YamlSequenceNode steps)
                {
                    throw Fail(stepsNode, "'steps' must be a list.");
                }

                foreach (var stepNode in steps)
                {
                    workload.Steps.Add(ReadStep(stepNode));
                }
            }

            if (kind == WorkloadKind.Gui && workload.Steps.Count == 0)
            {
                throw Fail(root, "a GUI workload needs at least one step.");
            }

            if (Mapping(root, "oracles") is { } oracles)
            {
                workload.Oracles.ExitCode = OptionalBool(oracles, "exitCode") ?? true;
                workload.Oracles.NoCrash = OptionalBool(oracles, "noCrash") ?? true;
                workload.Oracles.NoEnforcementEvents = OptionalBool(oracles, "noEnforcementEvents") ?? true;
                workload.Oracles.Checkpoints = OptionalBool(oracles, "checkpoints") ?? true;
                if (OptionalString(oracles, "screenshotTolerance") is { } tol)
                {
                    workload.Oracles.ScreenshotTolerance = ParseInt(oracles, tol, "screenshotTolerance");
                    if (workload.Oracles.ScreenshotTolerance is < 0 or > 64)
                    {
                        throw Fail(oracles, "screenshotTolerance must be between 0 and 64.");
                    }
                }
            }

            return workload;
        }

        private void ReadConsole(YamlMappingNode node, ConsoleSpec console)
        {
            console.Stdin = OptionalString(node, "stdin");
            if (Mapping(node, "expect") is not { } expect)
            {
                return;
            }

            if (OptionalString(expect, "exitCode") is { } code)
            {
                console.ExpectedExitCode = ParseInt(expect, code, "exitCode");
            }

            console.StdoutPatterns.AddRange(StringList(expect, "stdout"));
            console.StderrPatterns.AddRange(StringList(expect, "stderr"));
            foreach (var pattern in console.StdoutPatterns.Concat(console.StderrPatterns))
            {
                try
                {
                    _ = new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));
                }
                catch (ArgumentException ex)
                {
                    throw Fail(expect, $"invalid output pattern '{pattern}': {ex.Message}");
                }
            }

            if (Child(expect, "files") is YamlSequenceNode files)
            {
                foreach (var f in files)
                {
                    if (f is not YamlMappingNode fm)
                    {
                        throw Fail(f, "each expected file must be a mapping with 'path'.");
                    }

                    console.Files.Add(new FileExpectation { Path = RequiredString(fm, "path"), Sha256 = OptionalString(fm, "sha256") });
                }
            }
        }

        private GuiStep ReadStep(YamlNode node)
        {
            if (node is not YamlMappingNode map || map.Children.Count != 1)
            {
                throw Fail(node, "each step must be a mapping with exactly one key, for example '- invoke: { automationId: ok }'.");
            }

            var (keyNode, bodyNode) = map.Children.First();
            var key = Scalar(keyNode);
            if (!StepNames.TryGetValue(key, out var kind))
            {
                throw Fail(keyNode, $"unknown step '{key}'. Known steps: {string.Join(", ", StepNames.Keys)}.");
            }

            var step = new GuiStep { Kind = kind };
            if (bodyNode is YamlScalarNode { Value: null or "" or "~" })
            {
                return Check(step, map);
            }

            if (bodyNode is not YamlMappingNode body)
            {
                throw Fail(bodyNode, $"the '{key}' step needs a mapping of arguments.");
            }

            step.Element = new ElementSelector
            {
                AutomationId = OptionalString(body, "automationId"),
                ClassName = OptionalString(body, "className"),
                ControlType = OptionalString(body, "controlType"),
            };
            var nameValue = OptionalString(body, "name");
            if (kind == GuiStepKind.Screenshot)
            {
                step.Name = nameValue;
            }
            else
            {
                step.Element.Name = nameValue;
            }

            step.Title = OptionalString(body, "title");
            step.Value = OptionalString(body, "value") ?? OptionalString(body, "item") ?? OptionalString(body, "text");
            step.Keys.AddRange(StringList(body, "press"));
            step.Path = OptionalString(body, "path");
            step.Sha256 = OptionalString(body, "sha256");
            if (OptionalString(body, "timeout") is { } t)
            {
                step.TimeoutSeconds = ParseDouble(body, t, "timeout");
            }

            if (OptionalString(body, "seconds") is { } s)
            {
                step.Seconds = ParseDouble(body, s, "seconds");
            }

            return Check(step, map);
        }

        private GuiStep Check(GuiStep step, YamlNode node)
        {
            switch (step.Kind)
            {
                case GuiStepKind.Invoke or GuiStepKind.SetValue or GuiStepKind.Select or GuiStepKind.ExpectElement or GuiStepKind.ExpectValue
                    when step.Element.IsEmpty:
                    throw Fail(node, $"the {step.Kind} step needs an element selector (automationId, name, className or controlType).");
                case GuiStepKind.SetValue or GuiStepKind.Select when step.Value is null:
                    throw Fail(node, $"the {step.Kind} step needs a value.");
                case GuiStepKind.Keys when step.Value is null && step.Keys.Count == 0:
                    throw Fail(node, "the keys step needs 'text' or 'press'.");
                case GuiStepKind.ExpectFile when step.Path is null:
                    throw Fail(node, "the expectFile step needs a path.");
                case GuiStepKind.Screenshot when string.IsNullOrEmpty(step.Name):
                    throw Fail(node, "the screenshot step needs a name.");
                case GuiStepKind.Wait when step.Seconds <= 0:
                    throw Fail(node, "the wait step needs a positive 'seconds'.");
                default:
                    return step;
            }
        }

        private static YamlNode? Child(YamlMappingNode node, string key) =>
            node.Children.TryGetValue(new YamlScalarNode(key), out var child) ? child : null;

        private YamlMappingNode? Mapping(YamlMappingNode node, string key) => Child(node, key) switch
        {
            null => null,
            YamlMappingNode m => m,
            YamlScalarNode { Value: null or "" or "~" } => null,
            var other => throw Fail(other, $"'{key}' must be a mapping."),
        };

        private string RequiredString(YamlMappingNode node, string key) =>
            OptionalString(node, key) is { Length: > 0 } s ? s : throw Fail(node, $"'{key}' is required.");

        private string? OptionalString(YamlMappingNode node, string key) => Child(node, key) switch
        {
            null => null,
            YamlScalarNode { Value: "~" } => null,
            YamlScalarNode s => s.Value,
            var other => throw Fail(other, $"'{key}' must be a single value."),
        };

        private bool? OptionalBool(YamlMappingNode node, string key) => OptionalString(node, key) switch
        {
            null => null,
            "true" or "yes" or "on" => true,
            "false" or "no" or "off" => false,
            var other => throw Fail(node, $"'{key}' must be true or false, not '{other}'."),
        };

        private List<string> StringList(YamlMappingNode node, string key) => Child(node, key) switch
        {
            null => [],
            YamlSequenceNode seq => seq.Children.Select(Scalar).ToList(),
            YamlScalarNode s when s.Value is { Length: > 0 } v => [v],
            var other => throw Fail(other, $"'{key}' must be a list."),
        };

        private string Scalar(YamlNode node) =>
            node is YamlScalarNode s ? s.Value ?? string.Empty : throw Fail(node, "expected a single value.");

        private int ParseInt(YamlNode node, string text, string key) =>
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : throw Fail(node, $"'{key}' must be an integer.");

        private double ParseDouble(YamlNode node, string text, string key) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : throw Fail(node, $"'{key}' must be a number.");

        private WorkloadFormatException Fail(YamlNode node, string message) =>
            new($"{source}:{node.Start.Line}: {message}");
    }
}
