using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Serra.Core;
using Serra.Core.Catalog;
using Serra.Workload;

namespace Serra.App;

/// <summary>Per-user app settings, stored in %LOCALAPPDATA%\Serra\app-settings.json.</summary>
public sealed class AppSettings
{
    public string Workspace { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Serra");

    /// <summary>System, Light or Dark.</summary>
    public string Theme { get; set; } = "System";

    public double DefaultBudgetMinutes { get; set; } = 30;

    public int DefaultRunsPerConfig { get; set; } = 3;

    public int DefaultBaselineRuns { get; set; } = 5;
}

[JsonSerializable(typeof(AppSettings))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal sealed partial class AppSettingsContext : JsonSerializerContext;

/// <summary>Shared services for the view models: the catalog, settings and the session for the current workspace.</summary>
public sealed class AppServices
{
    private static readonly string SettingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Serra", "app-settings.json");

    public AppServices()
    {
        Catalog = MitigationCatalog.LoadEmbedded();
        Settings = LoadSettings();
        Session = CreateSession();
    }

    public MitigationCatalog Catalog { get; }

    public AppSettings Settings { get; }

    public SerraSession Session { get; private set; }

    public ILoggerFactory Logging { get; } = NullLoggerFactory.Instance;

    /// <summary>Raised when the workspace changes, so views reload their lists.</summary>
    public event Action? WorkspaceChanged;

    public void ChangeWorkspace(string path)
    {
        Settings.Workspace = path;
        SaveSettings();
        Session = CreateSession();
        WorkspaceChanged?.Invoke();
    }

    public void SaveSettings()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(Settings, AppSettingsContext.Default.AppSettings));
    }

    private SerraSession CreateSession()
    {
        Directory.CreateDirectory(Settings.Workspace);
        return new SerraSession(new Workspace(Settings.Workspace), Catalog, Logging);
    }

    private static AppSettings LoadSettings()
    {
        try
        {
            return File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize(File.ReadAllText(SettingsPath), AppSettingsContext.Default.AppSettings) ?? new AppSettings()
                : new AppSettings();
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }
}
