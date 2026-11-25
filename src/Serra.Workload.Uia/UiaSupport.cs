using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Serra.Core.Imaging;
using Serra.Core.Workloads;

namespace Serra.Workload.Uia;

/// <summary>Shared UI Automation plumbing for the replayer and the recorder.</summary>
internal static class UiaSupport
{
    public static bool ProcessExited(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    public static Window[] Windows(Application app, UIA3Automation automation)
    {
        try
        {
            return app.GetAllTopLevelWindows(automation);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or TimeoutException)
        {
            return [];
        }
    }

    public static ConditionBase Condition(ConditionFactory cf, ElementSelector selector)
    {
        var parts = new List<ConditionBase>();
        if (selector.AutomationId is not null)
        {
            parts.Add(cf.ByAutomationId(selector.AutomationId));
        }

        if (selector.Name is not null)
        {
            parts.Add(cf.ByName(selector.Name));
        }

        if (selector.ClassName is not null)
        {
            parts.Add(cf.ByClassName(selector.ClassName));
        }

        if (selector.ControlType is not null)
        {
            parts.Add(cf.ByControlType(Enum.Parse<ControlType>(selector.ControlType, ignoreCase: true)));
        }

        return parts.Count == 1 ? parts[0] : new AndCondition(parts.ToArray());
    }

    public static AutomationElement? Find(Application app, UIA3Automation automation, ElementSelector selector)
    {
        foreach (var window in Windows(app, automation))
        {
            try
            {
                var found = window.FindFirstDescendant(cf => Condition(cf, selector));
                if (found is not null)
                {
                    return found;
                }
            }
            catch (COMException)
            {
                // The window went away while being searched; try the next one.
            }
        }

        return null;
    }

    /// <summary>The value a checkpoint compares: the Value pattern if present, else the element name.</summary>
    public static string ValueOf(AutomationElement element)
    {
        if (element.Patterns.Value.TryGetPattern(out var value))
        {
            return value.Value.ValueOrDefault ?? string.Empty;
        }

        return element.Name ?? string.Empty;
    }

    public static ElementSelector SelectorFor(AutomationElement element)
    {
        var id = element.Properties.AutomationId.ValueOrDefault;
        if (!string.IsNullOrEmpty(id))
        {
            return new ElementSelector { AutomationId = id };
        }

        return new ElementSelector
        {
            Name = element.Properties.Name.ValueOrDefault,
            ControlType = element.Properties.ControlType.ValueOrDefault.ToString(),
        };
    }

    public static ulong HashScreenshot(AutomationElement element)
    {
        using var capture = Capture.Element(element);
        var bitmap = capture.Bitmap;
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[data.Stride * data.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            var luminance = PerceptualHash.LuminanceFromBgra(bytes, data.Width, data.Height, data.Stride);
            return PerceptualHash.Compute(luminance, data.Width, data.Height);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
