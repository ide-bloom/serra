using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serra.Core;
using Serra.Core.Catalog;
using Serra.Policy;
using Serra.Workload;
using Xunit;

namespace Serra.IntegrationTests;

/// <summary>
/// Locates (and if needed builds) the C++ test applications, and prepares isolated workspaces and
/// journal folders for each test.
/// </summary>
internal static class TestEnvironment
{
    private static readonly Lazy<string?> AppsDirectory = new(FindOrBuildTestApps);

    public static MitigationCatalog Catalog { get; } = MitigationCatalog.LoadEmbedded();

    public static string RepoRoot { get; } = FindRepoRoot();

    public static string WorkloadsDirectory => Path.Combine(RepoRoot, "testapps", "workloads");

    /// <summary>The test application folder, or a skip if the applications cannot be built here.</summary>
    public static string RequireTestApps()
    {
        var dir = AppsDirectory.Value;
        Assert.SkipWhen(dir is null, "The C++ test applications are not built and could not be built (needs CMake and MSVC). Build them with: cmake -S testapps -B build/testapps -A x64 && cmake --build build/testapps --config Release");
        Environment.SetEnvironmentVariable("SERRA_TESTAPPS", dir);
        return dir!;
    }

    /// <summary>A UNC path to ann-plugin.dll through the loopback administrative share, or null if unreachable.</summary>
    public static string? RemotePluginPath(string appsDirectory)
    {
        if (Environment.GetEnvironmentVariable("SERRA_ANN_REMOTE_PLUGIN") is { Length: > 0 } configured)
        {
            return File.Exists(configured) ? configured : null;
        }

        var local = Path.Combine(appsDirectory, "ann-plugin.dll");
        var root = Path.GetPathRoot(local)!;
        var unc = $@"\\localhost\{root[0]}$\{local[root.Length..]}";
        try
        {
            return File.Exists(unc) ? unc : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public static IReadOnlyDictionary<string, (string[] Incompatible, string[] AuditPredicted)> Expected()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot, "testapps", "expected.json")));
        return doc.RootElement.GetProperty("apps").EnumerateObject().ToDictionary(
            p => p.Name,
            p => (p.Value.GetProperty("incompatible").EnumerateArray().Select(e => e.GetString()!).ToArray(),
                  p.Value.GetProperty("auditPredicted").EnumerateArray().Select(e => e.GetString()!).ToArray()));
    }

    /// <summary>A temporary workspace with the named test workloads and its own journal folder.</summary>
    public static TempWorkspace CreateWorkspace(params string[] apps)
    {
        var root = Path.Combine(Path.GetTempPath(), "serra-it-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(Path.Combine(root, "workloads"));
        foreach (var app in apps)
        {
            File.Copy(Path.Combine(WorkloadsDirectory, app + ".yaml"), Path.Combine(root, "workloads", app + ".yaml"));
        }

        var data = Path.Combine(root, "data");
        Environment.SetEnvironmentVariable("SERRA_DATA_DIR", data);
        return new TempWorkspace(root, new SerraSession(new Workspace(root), Catalog, NullLoggerFactory.Instance));
    }

    public static string SerraExe()
    {
        foreach (var config in new[] { "Debug", "Release" })
        {
            var path = Path.Combine(RepoRoot, "src", "Serra.Cli", "bin", config, "net10.0-windows", "serra.exe");
            if (File.Exists(path))
            {
                return path;
            }
        }

        Assert.Skip("serra.exe has not been built.");
        return string.Empty;
    }

    public static bool Elevated => Elevation.IsElevated;

    public const string NeedsElevation = "Needs an elevated terminal: this test changes per-image settings in Image File Execution Options (restored afterwards).";

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Serra.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Cannot find the repository root (Serra.slnx).");
    }

    private static string? FindOrBuildTestApps()
    {
        if (Environment.GetEnvironmentVariable("SERRA_TESTAPPS") is { Length: > 0 } configured && File.Exists(Path.Combine(configured, "ann-clean.exe")))
        {
            return configured;
        }

        var arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "ARM64" : "x64";
        var build = Path.Combine(RepoRoot, "build", "testapps");
        var output = Path.Combine(build, "Release");
        if (File.Exists(Path.Combine(output, "ann-clean.exe")) && File.Exists(Path.Combine(output, "ann-gui.exe")))
        {
            return output;
        }

        return Run("cmake", ["-S", Path.Combine(RepoRoot, "testapps"), "-B", build, "-A", arch])
            && Run("cmake", ["--build", build, "--config", "Release"])
            && File.Exists(Path.Combine(output, "ann-clean.exe"))
            ? output
            : null;
    }

    private static bool Run(string exe, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args)
            {
                psi.ArgumentList.Add(a);
            }

            using var p = Process.Start(psi)!;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}

/// <summary>A workspace folder deleted when the test ends.</summary>
internal sealed class TempWorkspace(string root, SerraSession session) : IDisposable
{
    public string Root { get; } = root;

    public SerraSession Session { get; } = session;

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A trial's output file can still be locked for a moment; the temp folder is cleaned up eventually.
        }
        catch (UnauthorizedAccessException)
        {
            // Same as above.
        }
    }
}
