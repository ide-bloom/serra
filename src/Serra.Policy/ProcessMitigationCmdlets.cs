using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;

namespace Serra.Policy;

/// <summary>Raised when a ProcessMitigations cmdlet fails.</summary>
public sealed class CmdletException : Exception
{
    public CmdletException()
    {
    }

    public CmdletException(string message)
        : base(message)
    {
    }

    public CmdletException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Calls the documented ProcessMitigations cmdlets (<c>Set-ProcessMitigation</c>, <c>Get-ProcessMitigation</c>).
/// The module ships with Windows PowerShell 5.1, so Serra runs it out of process in <c>powershell.exe</c>; hosting
/// System.Management.Automation in-process is incompatible with the Native AOT CLI.
/// Every value placed in a script is validated against a strict pattern first.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class ProcessMitigationCmdlets
{
    private readonly string _powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    /// <summary>Enables cmdlet options for an image: <c>Set-ProcessMitigation -Name image -Enable a,b</c>.</summary>
    public Task SetImageAsync(string image, IReadOnlyCollection<string> enable, CancellationToken cancellationToken)
    {
        ExploitProtectionXml.ValidateExecutable(image);
        ArgumentNullException.ThrowIfNull(enable);
        if (enable.Count == 0)
        {
            return Task.CompletedTask;
        }

        foreach (var option in enable)
        {
            if (!OptionPattern().IsMatch(option))
            {
                throw new ArgumentException($"'{option}' is not a valid mitigation option name.", nameof(enable));
            }
        }

        return RunAsync($"Set-ProcessMitigation -Name {Literal(image)} -Enable {string.Join(',', enable)}", cancellationToken);
    }

    /// <summary>Imports a policy file: <c>Set-ProcessMitigation -PolicyFilePath</c>.</summary>
    public Task ImportPolicyAsync(string path, CancellationToken cancellationToken) =>
        RunAsync($"Set-ProcessMitigation -PolicyFilePath {Literal(Path.GetFullPath(path))}", cancellationToken);

    /// <summary>Exports the registry configuration: <c>Get-ProcessMitigation -RegistryConfigFilePath</c>.</summary>
    public Task ExportRegistryConfigAsync(string path, CancellationToken cancellationToken) =>
        RunAsync($"Get-ProcessMitigation -RegistryConfigFilePath {Literal(Path.GetFullPath(path))}", cancellationToken);

    /// <summary>Runs <c>Set-ProcessMitigation -PolicyFilePath ... -IsValid</c>, which checks the file is well-formed XML.</summary>
    public async Task<bool> IsValidAsync(string path, CancellationToken cancellationToken)
    {
        var output = await RunAsync($"Set-ProcessMitigation -PolicyFilePath {Literal(Path.GetFullPath(path))} -IsValid", cancellationToken).ConfigureAwait(false);
        return output.Contains("Is Valid XML: True", StringComparison.OrdinalIgnoreCase);
    }

    public static bool ModuleAvailable() =>
        File.Exists(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules\ProcessMitigations\ProcessMitigations.psd1"));

    private async Task<string> RunAsync(string script, CancellationToken cancellationToken)
    {
        var full = "$ErrorActionPreference = 'Stop'; Import-Module ProcessMitigations; " + script;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        var psi = new ProcessStartInfo(_powershell)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encoded })
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi) ?? throw new CmdletException("Could not start powershell.exe.");
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        var output = await stdout.ConfigureAwait(false);
        var errors = await stderr.ConfigureAwait(false);
        if (process.ExitCode != 0 || errors.Contains("Exception", StringComparison.Ordinal))
        {
            throw new CmdletException($"{script.Split(' ')[0]} failed (exit {process.ExitCode}): {(errors.Length > 0 ? errors : output).Trim()}");
        }

        return output;
    }

    private static string Literal(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    [GeneratedRegex("^[A-Za-z0-9]{2,64}$")]
    private static partial Regex OptionPattern();
}
