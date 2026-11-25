using System.Windows;
using Serra.App.ViewModels;
using Serra.Policy;

namespace Serra.App;

/// <summary>The Serra desktop app.</summary>
public partial class App : Application
{
    public static void ApplyTheme(string theme) =>
        Current.ThemeMode = theme switch
        {
            "Light" => ThemeMode.Light,
            "Dark" => ThemeMode.Dark,
            _ => ThemeMode.System,
        };

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var services = new AppServices();
        ApplyTheme(services.Settings.Theme);
        RecoverJournal(services);
        var window = new MainWindow { DataContext = new MainViewModel(services) };
        MainWindow = window;
        window.Show();
    }

    // Like the CLI, the app replays unfinished journal entries at every start.
    private static void RecoverJournal(AppServices services)
    {
        var pending = services.Session.Journal.Pending();
        if (pending.Count == 0)
        {
            return;
        }

        if (!Elevation.IsElevated)
        {
            MessageBox.Show(
                $"{pending.Count} interrupted operation(s) left per-image settings to restore. Start Serra as administrator once to restore them.",
                "Serra", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var report = services.Session.RecoverJournal();
        if (report is { Recovered.Count: > 0 })
        {
            MessageBox.Show($"Restored settings left by {report.Recovered.Count} interrupted operation(s).", "Serra", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
