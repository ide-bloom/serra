using System.Diagnostics;
using System.Text.Json;
using Serra.Core;
using Serra.Core.Json;
using Serra.Core.Results;

namespace Serra.Workload;

/// <summary>
/// Talks to <c>serra-uia.exe</c>, the UI Automation host. UI Automation is a COM API that FlaUI wraps
/// with built-in COM interop, which Native AOT does not support, so GUI recording and replay run in
/// that separate (JIT-compiled) process. The host attaches to the trial process by PID.
/// </summary>
public static class GuiDriverClient
{
    /// <summary>Finds serra-uia.exe: <c>SERRA_UIA_PATH</c>, then next to the running executable.</summary>
    public static string? Locate()
    {
        if (Environment.GetEnvironmentVariable("SERRA_UIA_PATH") is { Length: > 0 } custom && File.Exists(custom))
        {
            return custom;
        }

        var local = Path.Combine(AppContext.BaseDirectory, "serra-uia.exe");
        return File.Exists(local) ? local : null;
    }

    public static async Task<GuiReplayResult> ReplayAsync(Core.Workloads.Workload workload, int processId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workload);
        var host = Locate() ?? throw new FileNotFoundException("serra-uia.exe was not found next to Serra; GUI workloads need it. Set SERRA_UIA_PATH to override.");
        var output = Path.Combine(Path.GetTempPath(), $"serra-uia-{Guid.NewGuid():N}.json");
        var workloadFile = workload.SourcePath ?? throw new InvalidOperationException("GUI workloads must be loaded from a file.");
        var psi = new ProcessStartInfo(host) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (var arg in new[] { "replay", "--pid", processId.ToString(System.Globalization.CultureInfo.InvariantCulture), "--workload", workloadFile, "--out", output })
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start serra-uia.exe.");
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        _ = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        try
        {
            var result = Workspace.ReadJson(output, SerraJsonContext.Default.GuiReplayResult);
            if (result is null)
            {
                var error = (await stderr.ConfigureAwait(false)).Trim();
                return new GuiReplayResult { Error = $"serra-uia exited with {process.ExitCode} without a result: {error}" };
            }

            return result;
        }
        catch (JsonException ex)
        {
            return new GuiReplayResult { Error = $"serra-uia wrote an unreadable result: {ex.Message}" };
        }
        finally
        {
            File.Delete(output);
        }
    }
}
