using System.Collections.Concurrent;
using System.Globalization;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.EventHandlers;
using FlaUI.UIA3;
using Serra.Core.Workloads;

namespace Serra.Workload.Uia;

/// <summary>
/// Records a GUI workload from UI Automation events: invocations, selections and value changes become
/// steps, and the user adds checkpoints with commands on stdin ("checkpoint" for the focused element's
/// value, "title" for the window title, "screenshot", "stop").
/// </summary>
internal sealed class GuiRecorder(int pid, string name, string executable, IReadOnlyList<string> arguments) : IDisposable
{
    private readonly UIA3Automation _automation = new();
    private readonly Application _app = Application.Attach(pid);
    private readonly ConcurrentQueue<GuiStep> _steps = new();
    private readonly List<IDisposable> _handlers = [];
    private readonly object _valueLock = new();
    private (ElementSelector Selector, string Value)? _pendingValue;
    private int _screenshots;

    public Core.Workloads.Workload Run(TextReader commands, Action<string> emit)
    {
        var window = WaitForWindow(TimeSpan.FromSeconds(30)) ?? throw new InvalidOperationException("The application did not open a window within 30 seconds.");
        Add(new GuiStep { Kind = GuiStepKind.WaitWindow, Title = window.Title }, emit);
        Subscribe(window, emit);

        var stop = false;
        var reader = Task.Run(() =>
        {
            while (!stop && commands.ReadLine() is { } line)
            {
                switch (line.Trim())
                {
                    case "checkpoint":
                        AddCheckpoint(emit);
                        break;
                    case "title":
                        FlushValue(emit);
                        Add(new GuiStep { Kind = GuiStepKind.ExpectTitle }, emit);
                        break;
                    case "screenshot":
                        FlushValue(emit);
                        Add(new GuiStep { Kind = GuiStepKind.Screenshot, Name = string.Create(CultureInfo.InvariantCulture, $"shot{++_screenshots}") }, emit);
                        break;
                    case "stop":
                        stop = true;
                        break;
                    default:
                        break;
                }
            }
        });

        while (!stop && !UiaSupport.ProcessExited(pid) && !reader.IsCompleted)
        {
            Thread.Sleep(100);
        }

        stop = true;
        FlushValue(emit);
        Add(new GuiStep { Kind = GuiStepKind.Close }, emit);

        var workload = new Core.Workloads.Workload
        {
            Name = name,
            Kind = WorkloadKind.Gui,
            Target = new TargetSpec { Executable = executable },
            Oracles = { ScreenshotTolerance = _screenshots > 0 ? 10 : null },
        };
        workload.Target.Arguments.AddRange(arguments);
        workload.Steps.AddRange(_steps);
        return workload;
    }

    private Window? WaitForWindow(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline && !UiaSupport.ProcessExited(pid))
        {
            if (UiaSupport.Windows(_app, _automation).FirstOrDefault() is { } w)
            {
                return w;
            }

            Thread.Sleep(200);
        }

        return null;
    }

    private void Subscribe(Window window, Action<string> emit)
    {
        var events = _automation.EventLibrary;
        _handlers.Add(window.RegisterAutomationEvent(events.Invoke.InvokedEvent, TreeScope.Descendants, (element, _) =>
        {
            FlushValue(emit);
            Add(new GuiStep { Kind = GuiStepKind.Invoke, Element = UiaSupport.SelectorFor(element) }, emit);
        }));
        _handlers.Add(window.RegisterAutomationEvent(events.SelectionItem.ElementSelectedEvent, TreeScope.Descendants, (element, _) =>
        {
            FlushValue(emit);
            var container = element.Parent ?? element;
            Add(new GuiStep { Kind = GuiStepKind.Select, Element = UiaSupport.SelectorFor(container), Value = element.Name }, emit);
        }));
        _handlers.Add(window.RegisterPropertyChangedEvent(TreeScope.Descendants, (element, _, value) =>
        {
            // Typing raises one change per keystroke; keep the latest and emit one setValue later.
            lock (_valueLock)
            {
                var selector = UiaSupport.SelectorFor(element);
                if (_pendingValue is { } pending && pending.Selector.ToString() != selector.ToString())
                {
                    FlushValue(emit);
                }

                _pendingValue = (selector, value?.ToString() ?? string.Empty);
            }
        }, _automation.PropertyLibrary.Value.Value));
    }

    private void AddCheckpoint(Action<string> emit)
    {
        FlushValue(emit);
        var focused = _automation.FocusedElement();
        if (focused is null)
        {
            return;
        }

        Add(new GuiStep { Kind = GuiStepKind.ExpectValue, Element = UiaSupport.SelectorFor(focused) }, emit);
    }

    private void FlushValue(Action<string> emit)
    {
        lock (_valueLock)
        {
            if (_pendingValue is { } pending)
            {
                _pendingValue = null;
                Add(new GuiStep { Kind = GuiStepKind.SetValue, Element = pending.Selector, Value = pending.Value }, emit);
            }
        }
    }

    private void Add(GuiStep step, Action<string> emit)
    {
        _steps.Enqueue(step);
        var target = step.Element.IsEmpty ? string.Empty : $" [{step.Element}]";
        var value = step.Value ?? step.Title ?? step.Name;
        emit($"{step.Kind}{target}{(value is null ? string.Empty : $" = {value}")}");
    }

    public void Dispose()
    {
        foreach (var h in _handlers)
        {
            h.Dispose();
        }

        _app.Dispose();
        _automation.Dispose();
    }
}
