using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Serra.Core.Results;

namespace Serra.Launch;

/// <summary>
/// A job object holding one trial's process tree. Its completion port reports every process that
/// joins or leaves the job, which is how Serra tracks children without kernel tracing. Closing the
/// job kills anything still running in it.
/// </summary>
internal sealed unsafe class TrialJob : IDisposable
{
    private readonly SafeFileHandle _job;
    private readonly SafeFileHandle _port;
    private readonly Thread _pump;
    private readonly ConcurrentDictionary<int, TrackedProcess> _processes = new();
    private readonly TaskCompletionSource _empty = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _disposed;

    public TrialJob()
    {
        _job = Native.CreateJobObject(0, null);
        if (_job.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateJobObject failed");
        }

        var limits = new Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        limits.BasicLimitInformation.LimitFlags = Native.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        if (!Native.SetInformationJobObject(_job, Native.JobObjectExtendedLimitInformation, &limits, (uint)sizeof(Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION)))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "SetInformationJobObject(limits) failed");
        }

        _port = Native.CreateIoCompletionPort(new nint(-1), 0, 0, 1);
        if (_port.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateIoCompletionPort failed");
        }

        var assoc = new Native.JOBOBJECT_ASSOCIATE_COMPLETION_PORT { CompletionKey = 1, CompletionPort = _port.DangerousGetHandle() };
        if (!Native.SetInformationJobObject(_job, Native.JobObjectAssociateCompletionPortInformation, &assoc, (uint)sizeof(Native.JOBOBJECT_ASSOCIATE_COMPLETION_PORT)))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "SetInformationJobObject(completion port) failed");
        }

        _pump = new Thread(Pump) { IsBackground = true, Name = "serra-job-pump" };
        _pump.Start();
    }

    /// <summary>Completes when the last process in the job has exited.</summary>
    public Task Empty => _empty.Task;

    public void Assign(nint process)
    {
        if (!Native.AssignProcessToJobObject(_job, process))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "AssignProcessToJobObject failed");
        }
    }

    public void Terminate(uint exitCode) => Native.TerminateJobObject(_job, exitCode);

    public IReadOnlyList<ProcessRecord> Snapshot() =>
        [.. _processes.Values.OrderBy(p => p.Order).Select(p => p.ToRecord())];

    public IReadOnlyCollection<int> ProcessIds => [.. _processes.Keys];

    private void Pump()
    {
        var order = 0;
        while (!_disposed)
        {
            if (!Native.GetQueuedCompletionStatus(_port, out var message, out var key, out var overlapped, Native.INFINITE))
            {
                if (_disposed)
                {
                    return;
                }

                continue;
            }

            if (key != 1)
            {
                return;
            }

            var pid = (int)overlapped;
            switch (message)
            {
                case Native.JOB_OBJECT_MSG_NEW_PROCESS:
                    _processes.TryAdd(pid, TrackedProcess.Open(pid, Interlocked.Increment(ref order)));
                    break;
                case Native.JOB_OBJECT_MSG_EXIT_PROCESS:
                case Native.JOB_OBJECT_MSG_ABNORMAL_EXIT_PROCESS:
                    if (_processes.TryGetValue(pid, out var tracked))
                    {
                        tracked.MarkExited(message == Native.JOB_OBJECT_MSG_ABNORMAL_EXIT_PROCESS);
                    }

                    break;
                case Native.JOB_OBJECT_MSG_ACTIVE_PROCESS_ZERO:
                    _empty.TrySetResult();
                    break;
                default:
                    break;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Native.PostQueuedCompletionStatus(_port, 0, 2, 0);
        _pump.Join(TimeSpan.FromSeconds(2));
        _job.Dispose();
        _port.Dispose();
        foreach (var p in _processes.Values)
        {
            p.Dispose();
        }
    }

    private sealed class TrackedProcess : IDisposable
    {
        private nint _handle;
        private bool _abnormal;

        private TrackedProcess(int pid, int order)
        {
            ProcessId = pid;
            Order = order;
        }

        public int ProcessId { get; }

        public int Order { get; }

        public string Image { get; private set; } = string.Empty;

        public int? Parent { get; private set; }

        public uint? ExitCode { get; private set; }

        public static TrackedProcess Open(int pid, int order)
        {
            var t = new TrackedProcess(pid, order);
            // The handle keeps the exit code readable after the process is gone.
            t._handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.SYNCHRONIZE, false, pid);
            if (t._handle != 0)
            {
                t.Image = ProcessQueries.ImagePath(t._handle) ?? string.Empty;
                t.Parent = ProcessQueries.ParentProcessId(t._handle);
            }

            return t;
        }

        public void MarkExited(bool abnormal)
        {
            _abnormal = abnormal;
            if (_handle != 0 && Native.GetExitCodeProcess(_handle, out var code) && code != Native.STILL_ACTIVE)
            {
                ExitCode = code;
            }
        }

        public ProcessRecord ToRecord()
        {
            if (ExitCode is null && _handle != 0 && Native.GetExitCodeProcess(_handle, out var code) && code != Native.STILL_ACTIVE)
            {
                ExitCode = code;
            }

            return new ProcessRecord(ProcessId, Parent, Image, ExitCode, _abnormal);
        }

        public void Dispose()
        {
            if (_handle != 0)
            {
                Native.CloseHandle(_handle);
                _handle = 0;
            }
        }
    }
}

/// <summary>Small process queries shared by the launcher and the job tracker.</summary>
internal static unsafe class ProcessQueries
{
    public static string? ImagePath(nint process)
    {
        var buffer = stackalloc char[1024];
        uint size = 1024;
        return Native.QueryFullProcessImageName(process, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
    }

    public static int? ParentProcessId(nint process)
    {
        Native.PROCESS_BASIC_INFORMATION info;
        uint len;
        return Native.NtQueryInformationProcess(process, 0, &info, (uint)sizeof(Native.PROCESS_BASIC_INFORMATION), &len) == 0
            ? (int)info.InheritedFromUniqueProcessId
            : null;
    }
}
