using System.Globalization;
using System.Xml.Linq;
using Serra.Core.Catalog;
using Serra.Core.Platform;
using Serra.Core.Results;

namespace Serra.Observe;

/// <summary>A rendered Windows event: its id, time and named data fields.</summary>
public sealed record RawEvent(string Provider, int EventId, DateTimeOffset Time, IReadOnlyDictionary<string, string> Data, IReadOnlyList<string> UnnamedData);

/// <summary>Parses rendered event XML and maps Security-Mitigations events to catalog mitigations.</summary>
public static class MitigationEventParser
{
    public const string KernelChannel = "Microsoft-Windows-Security-Mitigations/KernelMode";
    public const string UserChannel = "Microsoft-Windows-Security-Mitigations/UserMode";
    public const string ProviderGuid = "fae10392-f0af-4ac0-b8ff-9f4d920c3cdf";

    private static readonly XNamespace Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

    public static RawEvent ParseXml(string xml)
    {
        var root = XElement.Parse(xml);
        var system = root.Element(Ns + "System") ?? throw new FormatException("Event XML has no System element.");
        var provider = system.Element(Ns + "Provider")?.Attribute("Name")?.Value ?? string.Empty;
        var id = int.Parse(system.Element(Ns + "EventID")?.Value ?? "0", CultureInfo.InvariantCulture);
        var timeText = system.Element(Ns + "TimeCreated")?.Attribute("SystemTime")?.Value;
        var time = timeText is null ? DateTimeOffset.MinValue : DateTimeOffset.Parse(timeText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        var named = new Dictionary<string, string>(StringComparer.Ordinal);
        var unnamed = new List<string>();
        foreach (var data in root.Element(Ns + "EventData")?.Elements(Ns + "Data") ?? [])
        {
            if (data.Attribute("Name")?.Value is { } name)
            {
                named[name] = data.Value;
            }
            else
            {
                unnamed.Add(data.Value);
            }
        }

        return new RawEvent(provider, id, time, named, unnamed);
    }

    /// <summary>The process the event is about: <c>ProcessId</c> or <c>CallingProcessId</c>, depending on the event.</summary>
    public static int? ProcessIdOf(RawEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        foreach (var key in (string[])["ProcessId", "CallingProcessId"])
        {
            if (e.Data.TryGetValue(key, out var text) && TryParsePid(text, out var pid))
            {
                return pid;
            }
        }

        return null;
    }

    /// <summary>Maps an event to a mitigation and whether it is an audit (would-have-blocked) event.</summary>
    public static (string? MitigationId, bool IsAudit) Classify(int eventId, MitigationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        foreach (var m in catalog.All)
        {
            if (m.AuditEvents.Contains(eventId))
            {
                return (m.Id, true);
            }
        }

        // Several catalog entries can share an enforcement event (shadow stack and strict mode); the
        // first in catalog order is the parent mitigation.
        foreach (var m in catalog.All)
        {
            if (m.EnforceEvents.Contains(eventId))
            {
                return (m.Id, false);
            }
        }

        return (null, false);
    }

    public static MitigationEventRecord ToRecord(RawEvent e, MitigationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(e);
        var (id, audit) = Classify(e.EventId, catalog);
        var path = e.Data.GetValueOrDefault("ProcessPath") ?? string.Empty;
        var detail = e.Data.GetValueOrDefault("ImageName")
            ?? e.Data.GetValueOrDefault("ChildImagePathName")
            ?? e.Data.GetValueOrDefault("ModuleFullPath")
            ?? e.Data.GetValueOrDefault("APIName")
            ?? e.Data.GetValueOrDefault("HookedAPI")
            ?? e.Data.GetValueOrDefault("ControlPcImageName");
        var text = (id, audit) switch
        {
            (null, _) => $"Security-Mitigations event {e.EventId}",
            (_, true) => $"{id} would have blocked {Path.GetFileName(path)}",
            _ => $"{id} blocked {Path.GetFileName(path)}",
        };
        if (!string.IsNullOrEmpty(detail))
        {
            text += $" ({detail})";
        }

        return new MitigationEventRecord(e.EventId, e.Time, ProcessIdOf(e) ?? 0, path, id, audit, text);
    }

    /// <summary>Recognizes Application Error (1000) and Windows Error Reporting crash (1001) events.</summary>
    public static CrashSignal? ToCrash(RawEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Provider == "Application Error" && e.EventId == 1000)
        {
            var app = e.Data.GetValueOrDefault("AppName") ?? (e.UnnamedData.Count > 0 ? e.UnnamedData[0] : string.Empty);
            var pidText = e.Data.GetValueOrDefault("ProcessId") ?? (e.UnnamedData.Count > 8 ? e.UnnamedData[8] : null);
            var code = e.Data.GetValueOrDefault("ExceptionCode") ?? (e.UnnamedData.Count > 6 ? e.UnnamedData[6] : string.Empty);
            var pid = pidText is not null && TryParsePid(pidText, out var p) ? p : 0;
            var described = TryParseHex(code, out var c) ? ExitCodes.Describe(c) : code;
            return new CrashSignal("Application Error event 1000", pid, app, $"exception {described}");
        }

        if (e.Provider == "Windows Error Reporting" && e.EventId == 1001
            && e.Data.TryGetValue("EventName", out var name) && name is "APPCRASH" or "BEX" or "BEX64" or "MoAppCrash" or "FailFast")
        {
            return new CrashSignal("WER report (event 1001)", 0, e.Data.GetValueOrDefault("P1") ?? string.Empty, $"{name} report {e.Data.GetValueOrDefault("ReportId")}");
        }

        return null;
    }

    internal static bool TryParsePid(string text, out int pid)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            var ok = TryParseHex(text, out var v);
            pid = (int)v;
            return ok;
        }

        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid);
    }

    private static bool TryParseHex(string text, out uint value)
    {
        var span = text.AsSpan().Trim();
        if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            span = span[2..];
        }

        return uint.TryParse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }
}
