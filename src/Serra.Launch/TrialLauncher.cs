using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Serra.Core.Catalog;
using Serra.Core.Platform;
using Serra.Core.Results;

namespace Serra.Launch;

/// <summary>What to launch and with which mitigation attributes.</summary>
public sealed record LaunchSpec
{
    public required string Executable { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = [];

    public required string WorkingDirectory { get; init; }

    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    public CreationAttributes Attributes { get; init; }

    /// <summary>Redirect stdin/stdout/stderr through pipes (console workloads).</summary>
    public bool RedirectStdio { get; init; }

    /// <summary>
    /// Start console programs without a console. A console program given a hidden console would spawn its
    /// own conhost.exe child, which child-process and Win32k policies then block, so a mitigation would
    /// look incompatible because of the harness rather than the program.
    /// </summary>
    public bool NoWindow { get; init; }
}

/// <summary>Raised when Windows refuses to create the process, for example because a mitigation attribute is not supported.</summary>
public sealed class LaunchRejectedException : Exception
{
    public LaunchRejectedException()
    {
    }

    public LaunchRejectedException(string message)
        : base(message)
    {
    }

    public LaunchRejectedException(string message, Exception inner)
        : base(message, inner)
    {
    }

    public int Win32Error { get; init; }
}

/// <summary>
/// Launches a workload process with mitigations applied through process-creation attributes, inside a
/// job object. Nothing on the machine changes: the attributes affect only the process being created.
/// </summary>
public static unsafe class TrialLauncher
{
    static TrialLauncher()
    {
        // Inherited by children: crashes must surface as exit codes and WER reports, never as modal dialogs.
        _ = Native.SetErrorMode(Native.SEM_FAILCRITICALERRORS | Native.SEM_NOGPFAULTERRORBOX);
    }

    public static TrialProcess Start(LaunchSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var job = new TrialJob();
        try
        {
            var created = Create(spec, suspended: true);
            try
            {
                job.Assign(created.Info.hProcess);
            }
            catch
            {
                Native.TerminateProcess(created.Info.hProcess, ExitCodes.TerminatedBySerra);
                created.Dispose();
                throw;
            }

            var process = new TrialProcess(job, created);
            Native.ResumeThread(created.Info.hThread);
            return process;
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Checks whether this build accepts the given attributes by creating the process suspended and
    /// terminating it before any of its code runs. Returns null when accepted, else the error.
    /// </summary>
    public static string? Probe(string executable, CreationAttributes attributes)
    {
        try
        {
            using var created = Create(new LaunchSpec
            {
                Executable = executable,
                WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executable))!,
                Attributes = attributes,
                NoWindow = true,
            }, suspended: true);
            Native.TerminateProcess(created.Info.hProcess, ExitCodes.TerminatedBySerra);
            Native.WaitForSingleObject(created.Info.hProcess, 5000);
            return null;
        }
        catch (LaunchRejectedException ex)
        {
            return ex.Message;
        }
    }

    internal static CreatedProcess Create(LaunchSpec spec, bool suspended)
    {
        var exe = Path.GetFullPath(spec.Executable);
        if (!File.Exists(exe))
        {
            throw new FileNotFoundException("Workload executable not found.", exe);
        }

        SafeFileHandle? stdinRead = null, stdinWrite = null, stdoutRead = null, stdoutWrite = null, stderrRead = null, stderrWrite = null;
        if (spec.RedirectStdio)
        {
            CreateInheritablePipe(out stdinRead, out stdinWrite, childReads: true);
            CreateInheritablePipe(out stdoutRead, out stdoutWrite, childReads: false);
            CreateInheritablePipe(out stderrRead, out stderrWrite, childReads: false);
        }

        var attributeCount = 0;
        var attrs = spec.Attributes;
        if (attrs.HasMitigationPolicy)
        {
            attributeCount++;
        }

        if (attrs.HasAuditPolicy)
        {
            attributeCount++;
        }

        if (attrs.ChildProcess != 0)
        {
            attributeCount++;
        }

        if (spec.RedirectStdio)
        {
            attributeCount++;
        }

        nint size = 0;
        Native.InitializeProcThreadAttributeList(0, Math.Max(attributeCount, 1), 0, ref size);
        var list = Marshal.AllocHGlobal(size);
        var policy = stackalloc ulong[2] { attrs.Policy0, attrs.Policy1 };
        var audit = stackalloc ulong[2] { attrs.Audit0, attrs.Audit1 };
        var child = stackalloc uint[1] { attrs.ChildProcess };
        var handles = stackalloc nint[3];
        try
        {
            if (!Native.InitializeProcThreadAttributeList(list, Math.Max(attributeCount, 1), 0, ref size))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "InitializeProcThreadAttributeList failed");
            }

            if (attrs.HasMitigationPolicy)
            {
                Update(list, Native.PROC_THREAD_ATTRIBUTE_MITIGATION_POLICY, policy, 16, "mitigation policy");
            }

            if (attrs.HasAuditPolicy)
            {
                Update(list, Native.PROC_THREAD_ATTRIBUTE_MITIGATION_AUDIT_POLICY, audit, 16, "mitigation audit policy");
            }

            if (attrs.ChildProcess != 0)
            {
                Update(list, Native.PROC_THREAD_ATTRIBUTE_CHILD_PROCESS_POLICY, child, sizeof(uint), "child process policy");
            }

            var si = new Native.STARTUPINFOEXW();
            si.StartupInfo.cb = sizeof(Native.STARTUPINFOEXW);
            si.lpAttributeList = list;
            if (spec.RedirectStdio)
            {
                handles[0] = stdinRead!.DangerousGetHandle();
                handles[1] = stdoutWrite!.DangerousGetHandle();
                handles[2] = stderrWrite!.DangerousGetHandle();
                // Only these three handles are inherited, never anything else Serra has open.
                Update(list, Native.PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles, 3 * sizeof(nint), "handle list");
                si.StartupInfo.dwFlags = Native.STARTF_USESTDHANDLES;
                si.StartupInfo.hStdInput = handles[0];
                si.StartupInfo.hStdOutput = handles[1];
                si.StartupInfo.hStdError = handles[2];
            }

            var flags = Native.EXTENDED_STARTUPINFO_PRESENT | Native.CREATE_UNICODE_ENVIRONMENT;
            if (suspended)
            {
                flags |= Native.CREATE_SUSPENDED;
            }

            if (spec.NoWindow)
            {
                flags |= Native.DETACHED_PROCESS;
            }

            var commandLine = CommandLine.Build(exe, spec.Arguments) + "\0";
            var environment = BuildEnvironment(spec.Environment);
            Native.PROCESS_INFORMATION pi;
            fixed (char* cmd = commandLine)
            fixed (char* env = environment)
            {
                if (!Native.CreateProcess(exe, cmd, 0, 0, spec.RedirectStdio, flags, env, spec.WorkingDirectory, &si, &pi))
                {
                    var error = Marshal.GetLastPInvokeError();
                    throw new LaunchRejectedException($"CreateProcess failed: {new Win32Exception(error).Message} (error {error})") { Win32Error = error };
                }
            }

            return new CreatedProcess(pi, stdinWrite, stdoutRead, stderrRead);
        }
        catch
        {
            stdinWrite?.Dispose();
            stdoutRead?.Dispose();
            stderrRead?.Dispose();
            throw;
        }
        finally
        {
            Native.DeleteProcThreadAttributeList(list);
            Marshal.FreeHGlobal(list);
            // The child holds its own copies; the parent's ends must close or reads never see EOF.
            stdinRead?.Dispose();
            stdoutWrite?.Dispose();
            stderrWrite?.Dispose();
        }
    }

    private static void Update(nint list, nint attribute, void* value, int size, string what)
    {
        if (!Native.UpdateProcThreadAttribute(list, 0, attribute, value, size, 0, 0))
        {
            var error = Marshal.GetLastPInvokeError();
            throw new LaunchRejectedException($"UpdateProcThreadAttribute({what}) failed: {new Win32Exception(error).Message}") { Win32Error = error };
        }
    }

    private static void CreateInheritablePipe(out SafeFileHandle read, out SafeFileHandle write, bool childReads)
    {
        var sa = new Native.SECURITY_ATTRIBUTES { nLength = sizeof(Native.SECURITY_ATTRIBUTES), bInheritHandle = 1 };
        if (!Native.CreatePipe(out read, out write, &sa, 0))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreatePipe failed");
        }

        // Serra's own end must not be inheritable.
        Native.SetHandleInformation(childReads ? write : read, Native.HANDLE_FLAG_INHERIT, 0);
    }

    private static string BuildEnvironment(IReadOnlyDictionary<string, string> overrides)
    {
        var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
        {
            env[(string)entry.Key] = (string?)entry.Value ?? string.Empty;
        }

        foreach (var (k, v) in overrides)
        {
            env[k] = System.Environment.ExpandEnvironmentVariables(v);
        }

        var sb = new StringBuilder();
        foreach (var (k, v) in env)
        {
            sb.Append(k).Append('=').Append(v).Append('\0');
        }

        return sb.Append('\0').ToString();
    }
}

/// <summary>Raw handles of a just-created process.</summary>
internal sealed class CreatedProcess(Native.PROCESS_INFORMATION info, SafeFileHandle? stdin, SafeFileHandle? stdout, SafeFileHandle? stderr) : IDisposable
{
    public Native.PROCESS_INFORMATION Info { get; } = info;

    public SafeFileHandle? Stdin { get; } = stdin;

    public SafeFileHandle? Stdout { get; } = stdout;

    public SafeFileHandle? Stderr { get; } = stderr;

    public void Dispose()
    {
        Native.CloseHandle(Info.hThread);
        Native.CloseHandle(Info.hProcess);
        Stdin?.Dispose();
        Stdout?.Dispose();
        Stderr?.Dispose();
    }
}

/// <summary>A running trial: the root process, its job and its standard streams.</summary>
public sealed class TrialProcess : IDisposable
{
    private readonly TrialJob _job;
    private readonly CreatedProcess _created;

    internal TrialProcess(TrialJob job, CreatedProcess created)
    {
        _job = job;
        _created = created;
        Started = DateTimeOffset.UtcNow;
        StandardInput = created.Stdin is null ? null : new FileStream(created.Stdin, FileAccess.Write, 4096, false);
        StandardOutput = created.Stdout is null ? null : new FileStream(created.Stdout, FileAccess.Read, 4096, false);
        StandardError = created.Stderr is null ? null : new FileStream(created.Stderr, FileAccess.Read, 4096, false);
    }

    public int ProcessId => _created.Info.dwProcessId;

    public DateTimeOffset Started { get; }

    public Stream? StandardInput { get; }

    public Stream? StandardOutput { get; }

    public Stream? StandardError { get; }

    public bool HasExited => Native.WaitForSingleObject(_created.Info.hProcess, 0) == Native.WAIT_OBJECT_0;

    public uint? ExitCode => HasExited && Native.GetExitCodeProcess(_created.Info.hProcess, out var code) ? code : null;

    /// <summary>Waits for the root process to exit. Returns false on timeout.</summary>
    public async Task<bool> WaitForExitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!HasExited)
        {
            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>Waits for every process in the tree to exit. Returns false on timeout.</summary>
    public async Task<bool> WaitForTreeAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (_job.ProcessIds.Count > 0 && _job.Snapshot().All(p => p.ExitCode is not null))
        {
            return true;
        }

        var finished = await Task.WhenAny(_job.Empty, Task.Delay(timeout, cancellationToken)).ConfigureAwait(false);
        return finished == _job.Empty;
    }

    /// <summary>Kills every process in the trial's job.</summary>
    public void TerminateTree() => _job.Terminate(ExitCodes.TerminatedBySerra);

    public IReadOnlyList<ProcessRecord> Processes => _job.Snapshot();

    public IReadOnlyCollection<int> ProcessIds => _job.ProcessIds.Append(ProcessId).Distinct().ToList();

    public void Dispose()
    {
        StandardInput?.Dispose();
        StandardOutput?.Dispose();
        StandardError?.Dispose();
        _job.Dispose();
        _created.Dispose();
    }
}
