using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serra.Core.Platform;
using Serra.Core.Results;
using Serra.Launch;

namespace Serra.Workload;

/// <summary>Drives a console workload: feeds stdin, captures output and checks the console expectations.</summary>
internal static class ConsoleDriver
{
    private const int MaxCapture = 1024 * 1024;

    public static async Task<RawRun> DriveAsync(Core.Workloads.Workload workload, TrialProcess process, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var stdoutTask = ReadAllAsync(process.StandardOutput!, cancellationToken);
        var stderrTask = ReadAllAsync(process.StandardError!, cancellationToken);
        try
        {
            if (workload.Console.Stdin is { } input)
            {
                var bytes = Encoding.UTF8.GetBytes(input);
                await process.StandardInput!.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            // The process exited (or closed stdin) before reading its input; the expectations decide.
        }
        finally
        {
            process.StandardInput!.Dispose();
        }

        var exited = await process.WaitForExitAsync(timeout, cancellationToken).ConfigureAwait(false);
        if (!exited)
        {
            process.TerminateTree();
        }

        // Patterns are written against LF line endings; Windows programs emit CRLF.
        var stdout = (await stdoutTask.ConfigureAwait(false)).ReplaceLineEndings("\n");
        var stderr = (await stderrTask.ConfigureAwait(false)).ReplaceLineEndings("\n");
        var exitCode = process.ExitCode;
        var steps = new List<StepResult>();
        var checkpoints = new Dictionary<string, string>(StringComparer.Ordinal);
        var index = 0;

        steps.Add(new StepResult(index++, "exit", exited, exited ? $"exited with {(exitCode is { } c ? ExitCodes.Describe(c) : "unknown")}" : "timed out"));
        if (workload.Console.ExpectedExitCode is { } expected)
        {
            var ok = exitCode is { } code && unchecked((int)code) == expected;
            steps.Add(new StepResult(index++, "expect exitCode", ok, ok ? null : $"expected {expected}, got {(exitCode is { } x ? ExitCodes.Describe(x) : "none")}"));
        }

        foreach (var pattern in workload.Console.StdoutPatterns)
        {
            var ok = Regex.IsMatch(stdout, pattern, RegexOptions.Multiline, TimeSpan.FromSeconds(2));
            steps.Add(new StepResult(index++, $"expect stdout /{pattern}/", ok, ok ? null : $"not found in stdout: {Excerpt(stdout)}"));
        }

        foreach (var pattern in workload.Console.StderrPatterns)
        {
            var ok = Regex.IsMatch(stderr, pattern, RegexOptions.Multiline, TimeSpan.FromSeconds(2));
            steps.Add(new StepResult(index++, $"expect stderr /{pattern}/", ok, ok ? null : $"not found in stderr: {Excerpt(stderr)}"));
        }

        foreach (var file in workload.Console.Files)
        {
            var path = Path.IsPathFullyQualified(file.Path) ? file.Path : Path.Combine(workload.ResolvedWorkingDirectory, file.Path);
            if (!File.Exists(path))
            {
                steps.Add(new StepResult(index++, $"expect file {file.Path}", false, "file was not produced"));
                continue;
            }

            var hash = HashFile(path);
            if (file.Sha256 is { } expectedHash)
            {
                var ok = string.Equals(hash, expectedHash, StringComparison.OrdinalIgnoreCase);
                steps.Add(new StepResult(index++, $"expect file {file.Path}", ok, ok ? null : $"sha256 {hash}"));
            }
            else
            {
                checkpoints[$"file:{file.Path}"] = hash;
                steps.Add(new StepResult(index++, $"expect file {file.Path}", true, $"sha256 {hash}"));
            }
        }

        return new RawRun
        {
            TimedOut = !exited,
            Completed = exited && steps.TrueForAll(s => s.Passed),
            Steps = steps,
            Checkpoints = checkpoints,
        };
    }

    public static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static async Task<string> ReadAllAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length < MaxCapture)
            {
                buffer.Write(chunk, 0, read);
            }
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static string Excerpt(string text)
    {
        var trimmed = text.Trim().ReplaceLineEndings(" | ");
        return trimmed.Length <= 160 ? $"'{trimmed}'" : string.Create(CultureInfo.InvariantCulture, $"'{trimmed[..160]}…'");
    }
}
