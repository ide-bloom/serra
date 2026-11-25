using System.Globalization;
using System.Security.Cryptography;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Serra.Core.Results;
using Serra.Core.Workloads;

namespace Serra.Workload.Uia;

/// <summary>Replays a GUI workload against a running process and records step results and checkpoints.</summary>
internal sealed class Replayer(Core.Workloads.Workload workload, int pid) : IDisposable
{
    private readonly UIA3Automation _automation = new();
    private readonly Application _app = Application.Attach(pid);
    private readonly Dictionary<string, string> _checkpoints = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ulong> _screenshots = new(StringComparer.Ordinal);
    private bool _closed;

    public GuiReplayResult Run()
    {
        var results = new List<StepResult>();
        for (var i = 0; i < workload.Steps.Count; i++)
        {
            var step = workload.Steps[i];
            string? detail;
            bool passed;
            try
            {
                (passed, detail) = Execute(i, step);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                (passed, detail) = (false, $"{ex.GetType().Name}: {ex.Message}");
            }

            results.Add(new StepResult(i, Describe(step), passed, detail));
            if (!passed)
            {
                break;
            }
        }

        return new GuiReplayResult
        {
            Steps = results,
            Checkpoints = _checkpoints,
            Screenshots = _screenshots,
            Completed = results.Count == workload.Steps.Count && results.TrueForAll(r => r.Passed),
            ClosedApplication = _closed,
        };
    }

    private (bool, string?) Execute(int index, GuiStep step)
    {
        if (step.Kind != GuiStepKind.ExpectFile && UiaSupport.ProcessExited(pid))
        {
            return (false, "the application exited");
        }

        switch (step.Kind)
        {
            case GuiStepKind.Launch:
                return (true, "attached");
            case GuiStepKind.WaitWindow:
                {
                    var window = WaitFor(() => UiaSupport.Windows(_app, _automation).FirstOrDefault(w => step.Title is null || TitleOf(w).Contains(step.Title, StringComparison.Ordinal)), step.TimeoutSeconds);
                    return window is null ? (false, $"no window{(step.Title is null ? string.Empty : $" titled '{step.Title}'")} within {step.TimeoutSeconds}s") : (true, TitleOf(window));
                }

            case GuiStepKind.Invoke:
                {
                    var element = FindOrFail(step);
                    if (element.Patterns.Invoke.TryGetPattern(out var invoke))
                    {
                        invoke.Invoke();
                    }
                    else
                    {
                        element.Click();
                    }

                    return (true, null);
                }

            case GuiStepKind.SetValue:
                {
                    var element = FindOrFail(step);
                    if (!element.Patterns.Value.TryGetPattern(out var value))
                    {
                        return (false, "element does not support the Value pattern");
                    }

                    value.SetValue(step.Value!);
                    return (true, null);
                }

            case GuiStepKind.Select:
                {
                    var element = FindOrFail(step);
                    var item = element.FindFirstDescendant(cf => cf.ByName(step.Value!));
                    if (item is not null && item.Patterns.SelectionItem.TryGetPattern(out var sel))
                    {
                        sel.Select();
                        return (true, null);
                    }

                    element.AsComboBox().Select(step.Value!);
                    return (true, null);
                }

            case GuiStepKind.Keys:
                {
                    UiaSupport.Windows(_app, _automation).FirstOrDefault()?.Focus();
                    if (step.Value is not null)
                    {
                        Keyboard.Type(step.Value);
                    }

                    if (step.Keys.Count > 0)
                    {
                        Keyboard.TypeSimultaneously([.. step.Keys.Select(k => Enum.Parse<VirtualKeyShort>(k.StartsWith("KEY_", StringComparison.OrdinalIgnoreCase) || k.Length > 1 ? k : "KEY_" + k, ignoreCase: true))]);
                    }

                    return (true, null);
                }

            case GuiStepKind.Wait:
                Thread.Sleep(TimeSpan.FromSeconds(step.Seconds));
                return (true, null);
            case GuiStepKind.ExpectElement:
                FindOrFail(step);
                _checkpoints[$"step{index}:element"] = "present";
                return (true, null);
            case GuiStepKind.ExpectValue:
                {
                    var element = FindOrFail(step);
                    var actual = UiaSupport.ValueOf(element);
                    if (step.Value is not null)
                    {
                        // Give asynchronous UI updates time to land before declaring a mismatch.
                        var deadline = DateTime.UtcNow.AddSeconds(step.TimeoutSeconds);
                        while (actual != step.Value && DateTime.UtcNow < deadline)
                        {
                            Thread.Sleep(100);
                            actual = UiaSupport.ValueOf(element);
                        }

                        return actual == step.Value ? (true, actual) : (false, $"expected '{step.Value}', got '{actual}'");
                    }

                    _checkpoints[$"step{index}:value"] = actual;
                    return (true, actual);
                }

            case GuiStepKind.ExpectTitle:
                {
                    var window = UiaSupport.Windows(_app, _automation).FirstOrDefault();
                    if (window is null)
                    {
                        return (false, "no window");
                    }

                    var title = TitleOf(window);
                    if (step.Title is not null)
                    {
                        return title == step.Title ? (true, title) : (false, $"expected '{step.Title}', got '{title}'");
                    }

                    _checkpoints[$"step{index}:title"] = title;
                    return (true, title);
                }

            case GuiStepKind.ExpectFile:
                {
                    var path = workload.ResolvePath(step.Path!);
                    if (!File.Exists(path))
                    {
                        return (false, $"{path} does not exist");
                    }

                    using var stream = File.OpenRead(path);
                    var hash = Convert.ToHexStringLower(SHA256.HashData(stream));
                    if (step.Sha256 is not null)
                    {
                        return string.Equals(hash, step.Sha256, StringComparison.OrdinalIgnoreCase) ? (true, hash) : (false, $"sha256 {hash}");
                    }

                    _checkpoints[$"step{index}:file"] = hash;
                    return (true, hash);
                }

            case GuiStepKind.Screenshot:
                {
                    var window = UiaSupport.Windows(_app, _automation).FirstOrDefault();
                    if (window is null)
                    {
                        return (false, "no window to capture");
                    }

                    var hash = UiaSupport.HashScreenshot(window);
                    _screenshots[step.Name!] = hash;
                    return (true, hash.ToString("x16", CultureInfo.InvariantCulture));
                }

            case GuiStepKind.Close:
                {
                    foreach (var window in UiaSupport.Windows(_app, _automation))
                    {
                        window.Close();
                    }

                    _closed = true;
                    return (true, null);
                }

            default:
                return (false, $"unsupported step {step.Kind}");
        }
    }

    private AutomationElement FindOrFail(GuiStep step) =>
        WaitFor(() => UiaSupport.Find(_app, _automation, step.Element), step.TimeoutSeconds)
        ?? throw new InvalidOperationException($"element not found: {step.Element}");

    private T? WaitFor<T>(Func<T?> probe, double seconds)
        where T : class
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            var value = probe();
            if (value is not null || DateTime.UtcNow >= deadline || UiaSupport.ProcessExited(pid))
            {
                return value;
            }

            Thread.Sleep(100);
        }
    }

    private static string TitleOf(Window window) => window.Title ?? string.Empty;

    private static string Describe(GuiStep step) => step.Element.IsEmpty
        ? step.Kind.ToString()
        : $"{step.Kind} [{step.Element}]";

    public void Dispose()
    {
        _app.Dispose();
        _automation.Dispose();
    }
}
