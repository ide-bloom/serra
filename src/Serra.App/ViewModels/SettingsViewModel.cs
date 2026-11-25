using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using Serra.Core.Platform;
using Serra.Workload;

namespace Serra.App.ViewModels;

/// <summary>Workspace, theme and defaults.</summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly AppServices _services;

    public SettingsViewModel(AppServices services)
    {
        _services = services;
        BrowseWorkspaceCommand = new RelayCommand(BrowseWorkspace);
        var machine = SerraSession.DescribeMachine();
        MachineSummary = $"{machine.Name} · Windows build {machine.Build}.{machine.Revision} ({machine.DisplayVersion}, {machine.Architecture}) · " +
            $"{(machine.Elevated ? "elevated" : "not elevated")} · shadow stacks {(machine.ShadowStackHardware ? "available" : "unavailable")}";
    }

    public IReadOnlyList<string> Themes { get; } = ["System", "Light", "Dark"];

    public string Workspace => _services.Settings.Workspace;

    public string DataDirectory { get; } = SerraPaths.DataRoot;

    public string MachineSummary { get; }

    public string Theme
    {
        get => _services.Settings.Theme;
        set
        {
            if (_services.Settings.Theme != value)
            {
                _services.Settings.Theme = value;
                _services.SaveSettings();
                App.ApplyTheme(value);
                OnPropertyChanged();
            }
        }
    }

    public double DefaultBudgetMinutes
    {
        get => _services.Settings.DefaultBudgetMinutes;
        set
        {
            _services.Settings.DefaultBudgetMinutes = value;
            _services.SaveSettings();
            OnPropertyChanged();
        }
    }

    public int DefaultRunsPerConfig
    {
        get => _services.Settings.DefaultRunsPerConfig;
        set
        {
            _services.Settings.DefaultRunsPerConfig = value;
            _services.SaveSettings();
            OnPropertyChanged();
        }
    }

    public int DefaultBaselineRuns
    {
        get => _services.Settings.DefaultBaselineRuns;
        set
        {
            _services.Settings.DefaultBaselineRuns = value;
            _services.SaveSettings();
            OnPropertyChanged();
        }
    }

    public ICommand BrowseWorkspaceCommand { get; }

    private void BrowseWorkspace()
    {
        var dialog = new OpenFolderDialog { Title = "Serra workspace", InitialDirectory = Workspace };
        if (dialog.ShowDialog(Application.Current.MainWindow) == true)
        {
            _services.ChangeWorkspace(dialog.FolderName);
            OnPropertyChanged(nameof(Workspace));
        }
    }
}
