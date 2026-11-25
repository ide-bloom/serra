using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using Serra.Core.Catalog;
using Serra.Core.Results;

namespace Serra.Observe.Etw;

/// <summary>A process start or stop seen by the kernel provider.</summary>
public sealed record ProcessEvent(bool Started, int ProcessId, int ParentProcessId, string ImageName, DateTimeOffset Time);

/// <summary>
/// Live, real-time view of Security-Mitigations events (and kernel process events) through an ETW
/// session, using TraceEvent. Requires elevation. The desktop app uses it for its live event feed; the
/// event log remains the record of truth for trial evidence because it also works unelevated.
/// </summary>
public sealed class EtwMitigationMonitor : IDisposable
{
    private readonly TraceEventSession _session;
    private readonly MitigationCatalog _catalog;
    private readonly Thread _thread;

    private EtwMitigationMonitor(MitigationCatalog catalog, bool processEvents)
    {
        _catalog = catalog;
        _session = new TraceEventSession($"Serra-{Environment.ProcessId}") { StopOnDispose = true };
        if (processEvents)
        {
            _session.EnableKernelProvider(KernelTraceEventParser.Keywords.Process);
        }

        _session.EnableProvider(new Guid(MitigationEventParser.ProviderGuid));
        _session.Source.Dynamic.All += OnEvent;
        if (processEvents)
        {
            _session.Source.Kernel.ProcessStart += e => ProcessEventReceived?.Invoke(new ProcessEvent(true, e.ProcessID, e.ParentID, e.ImageFileName, new DateTimeOffset(e.TimeStamp)));
            _session.Source.Kernel.ProcessStop += e => ProcessEventReceived?.Invoke(new ProcessEvent(false, e.ProcessID, e.ParentID, e.ImageFileName, new DateTimeOffset(e.TimeStamp)));
        }

        _thread = new Thread(() => _session.Source.Process()) { IsBackground = true, Name = "serra-etw" };
        _thread.Start();
    }

    public event Action<MitigationEventRecord>? MitigationEventReceived;

    public event Action<ProcessEvent>? ProcessEventReceived;

    /// <summary>Starts a session, or returns null when this process is not elevated.</summary>
    public static EtwMitigationMonitor? TryStart(MitigationCatalog catalog, bool processEvents = true)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return TraceEventSession.IsElevated() == true ? new EtwMitigationMonitor(catalog, processEvents) : null;
    }

    private void OnEvent(TraceEvent e)
    {
        if (e.ProviderGuid != new Guid(MitigationEventParser.ProviderGuid))
        {
            return;
        }

        var data = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < e.PayloadNames.Length; i++)
        {
            data[e.PayloadNames[i]] = e.PayloadString(i);
        }

        var raw = new RawEvent(e.ProviderName, (int)e.ID, new DateTimeOffset(e.TimeStamp), data, []);
        MitigationEventReceived?.Invoke(MitigationEventParser.ToRecord(raw, _catalog));
    }

    public void Dispose()
    {
        _session.Dispose();
        _thread.Join(TimeSpan.FromSeconds(2));
    }
}
