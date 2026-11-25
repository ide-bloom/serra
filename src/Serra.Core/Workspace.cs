using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Serra.Core.Json;
using Serra.Core.Results;
using Serra.Core.Workloads;

namespace Serra.Core;

/// <summary>
/// A Serra workspace: workload definitions under <c>workloads/</c> (meant to be committed) and run data
/// under <c>runs/</c> (baselines, search results and reports; never committed).
/// </summary>
public sealed class Workspace
{
    public Workspace(string root)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }

    public string WorkloadsDirectory => Path.Combine(Root, "workloads");

    public string RunsDirectory => Path.Combine(Root, "runs");

    /// <summary>Uses <c>--workspace</c>, then <c>SERRA_WORKSPACE</c>, then the current directory.</summary>
    public static Workspace Resolve(string? explicitRoot) =>
        new(explicitRoot ?? Environment.GetEnvironmentVariable("SERRA_WORKSPACE") ?? Environment.CurrentDirectory);

    public static string ValidateAppName(string app)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(app);
        if (app.Length > 64 || app.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')) || app.StartsWith('.'))
        {
            throw new ArgumentException($"'{app}' is not a valid application name. Use letters, digits, '-', '_' and '.'.", nameof(app));
        }

        return app;
    }

    public string WorkloadPath(string app) => Path.Combine(WorkloadsDirectory, ValidateAppName(app) + ".yaml");

    public string AppRunDirectory(string app) => Path.Combine(RunsDirectory, ValidateAppName(app));

    public string BaselinePath(string app) => Path.Combine(AppRunDirectory(app), "baseline.json");

    public string SearchPath(string app) => Path.Combine(AppRunDirectory(app), "search.json");

    public string ReportHtmlPath(string app) => Path.Combine(AppRunDirectory(app), "report.html");

    public string ReportJsonPath(string app) => Path.Combine(AppRunDirectory(app), "report.json");

    public IReadOnlyList<string> ListApps() =>
        Directory.Exists(WorkloadsDirectory)
            ? [.. Directory.EnumerateFiles(WorkloadsDirectory, "*.yaml").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.OrdinalIgnoreCase)]
            : [];

    public Workload LoadWorkload(string app)
    {
        var path = WorkloadPath(app);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"No workload named '{app}'. Record one with 'serra record'.", path);
        }

        return WorkloadYaml.Load(path);
    }

    public BaselineResult? LoadBaseline(string app) => ReadJson(BaselinePath(app), SerraJsonContext.Default.BaselineResult);

    public SearchResult? LoadSearch(string app) => ReadJson(SearchPath(app), SerraJsonContext.Default.SearchResult);

    public void SaveBaseline(BaselineResult baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        WriteJson(BaselinePath(baseline.App), baseline, SerraJsonContext.Default.BaselineResult);
    }

    public void SaveSearch(SearchResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        WriteJson(SearchPath(result.App), result, SerraJsonContext.Default.SearchResult);
    }

    public static T? ReadJson<T>(string path, JsonTypeInfo<T> typeInfo)
    {
        if (!File.Exists(path))
        {
            return default;
        }

        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize(stream, typeInfo);
    }

    /// <summary>Writes JSON through a temporary file so a crash never leaves a truncated result behind.</summary>
    public static void WriteJson<T>(string path, T value, JsonTypeInfo<T> typeInfo)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, value, typeInfo);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, full, overwrite: true);
    }
}
