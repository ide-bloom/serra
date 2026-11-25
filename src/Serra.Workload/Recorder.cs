using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using Serra.Core.Platform;
using Serra.Core.Workloads;
using Serra.Launch;

namespace Serra.Workload;

/// <summary>Input for recording a workload.</summary>
public sealed record RecordRequest
{
    public required string Name { get; init; }

    public required string Executable { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = [];

    public string? WorkingDirectory { get; init; }

    /// <summary>File whose contents are fed to a console program's stdin.</summary>
    public string? StdinFile { get; init; }

    /// <summary>Output files a console program writes, to be checked against the baseline.</summary>
    public IReadOnlyList<string> OutputFiles { get; init; } = [];

    public int TimeoutSeconds { get; init; } = 60;
}

/// <summary>
/// Records workloads. Console programs are run once and their exit code and output become the
/// expectations; windowed programs are recorded through serra-uia from UI Automation events.
/// </summary>
[SupportedOSPlatform("windows")]
public static partial class Recorder
{
    public static bool IsGui(string executable) => PeImage.Read(executable).IsGui;

    public static async Task<Core.Workloads.Workload> RecordConsoleAsync(RecordRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var exe = Path.GetFullPath(request.Executable);
        var workload = new Core.Workloads.Workload
        {
            Name = request.Name,
            Kind = WorkloadKind.Console,
            Target = new TargetSpec { Executable = exe, WorkingDirectory = request.WorkingDirectory },
            TimeoutSeconds = request.TimeoutSeconds,
        };
        workload.Target.Arguments.AddRange(request.Arguments);
        if (request.StdinFile is not null)
        {
            workload.Console.Stdin = await File.ReadAllTextAsync(request.StdinFile, cancellationToken).ConfigureAwait(false);
        }

        using var process = TrialLauncher.Start(new LaunchSpec
        {
            Executable = exe,
            Arguments = request.Arguments,
            WorkingDirectory = workload.ResolvedWorkingDirectory,
            RedirectStdio = true,
            NoWindow = true,
        });
        var stdoutTask = new StreamReader(process.StandardOutput!, Encoding.UTF8).ReadToEndAsync(cancellationToken);
        var stderrTask = new StreamReader(process.StandardError!, Encoding.UTF8).ReadToEndAsync(cancellationToken);
        if (workload.Console.Stdin is { } stdin)
        {
            await process.StandardInput!.WriteAsync(Encoding.UTF8.GetBytes(stdin), cancellationToken).ConfigureAwait(false);
        }

        process.StandardInput!.Dispose();
        if (!await process.WaitForExitAsync(TimeSpan.FromSeconds(request.TimeoutSeconds), cancellationToken).ConfigureAwait(false))
        {
            process.TerminateTree();
            throw new TimeoutException($"{Path.GetFileName(exe)} did not exit within {request.TimeoutSeconds} seconds while recording.");
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        await stderrTask.ConfigureAwait(false);
        workload.Console.ExpectedExitCode = unchecked((int)(process.ExitCode ?? 0));
        foreach (var line in stdout.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !VolatilePattern().IsMatch(l)).Take(5))
        {
            workload.Console.StdoutPatterns.Add("^" + Regex.Escape(line) + "$");
        }

        foreach (var file in request.OutputFiles)
        {
            workload.Console.Files.Add(new FileExpectation { Path = file });
        }

        return workload;
    }

    /// <summary>
    /// Launches a windowed program and records it through serra-uia. Each recorded step is passed to
    /// <paramref name="onStep"/> as it arrives; <paramref name="commands"/> sends checkpoint requests
    /// ("checkpoint", "title", "screenshot") or "stop" to the host.
    /// </summary>
    public static async Task<Core.Workloads.Workload> RecordGuiAsync(RecordRequest request, string outputPath, Action<string> onStep,
        Func<CancellationToken, Task<string?>> commands, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(onStep);
        ArgumentNullException.ThrowIfNull(commands);
        var host = GuiDriverClient.Locate() ?? throw new FileNotFoundException("serra-uia.exe was not found next to Serra; recording a GUI workload needs it.");
        var exe = Path.GetFullPath(request.Executable);
        using var app = TrialLauncher.Start(new LaunchSpec
        {
            Executable = exe,
            Arguments = request.Arguments,
            WorkingDirectory = request.WorkingDirectory ?? Path.GetDirectoryName(exe)!,
        });

        var psi = new ProcessStartInfo(host) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var arg in new[] { "record", "--pid", app.ProcessId.ToString(CultureInfo.InvariantCulture), "--name", request.Name, "--executable", exe, "--out", outputPath })
        {
            psi.ArgumentList.Add(arg);
        }

        foreach (var arg in request.Arguments)
        {
            psi.ArgumentList.Add("--arg");
            psi.ArgumentList.Add(arg);
        }

        using var recorder = Process.Start(psi) ?? throw new InvalidOperationException("Could not start serra-uia.exe.");
        var stderr = recorder.StandardError.ReadToEndAsync(CancellationToken.None);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pump = Task.Run(async () =>
        {
            while (await recorder.StandardOutput.ReadLineAsync(stop.Token).ConfigureAwait(false) is { } line)
            {
                if (line.StartsWith("STEP ", StringComparison.Ordinal))
                {
                    onStep(line[5..]);
                }
            }
        }, stop.Token);

        var input = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested && !recorder.HasExited)
            {
                var command = await commands(stop.Token).ConfigureAwait(false);
                if (command is null)
                {
                    continue;
                }

                await recorder.StandardInput.WriteLineAsync(command).ConfigureAwait(false);
                await recorder.StandardInput.FlushAsync(stop.Token).ConfigureAwait(false);
                if (command == "stop")
                {
                    break;
                }
            }
        }, stop.Token);

        await recorder.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(pump, input).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected: both loops stop when the recorder exits.
        }

        if (!app.HasExited)
        {
            app.TerminateTree();
        }

        if (recorder.ExitCode != 0 || !File.Exists(outputPath))
        {
            throw new InvalidOperationException($"serra-uia failed to record: {(await stderr.ConfigureAwait(false)).Trim()}");
        }

        return WorkloadYaml.Load(outputPath);
    }

    // Lines with timestamps, durations, GUIDs or addresses change between runs and make poor expectations.
    [GeneratedRegex(@"\d{1,2}:\d{2}(:\d{2})?|\b[0-9a-f]{8}-[0-9a-f]{4}-|\b0x[0-9a-f]{6,}\b|\d+(\.\d+)?\s?(ms|s|sec|seconds)\b", RegexOptions.IgnoreCase)]
    private static partial Regex VolatilePattern();
}
