using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using Microsoft.Win32;
using Serra.Policy;

namespace Serra.App.ViewModels;

/// <summary>An application that can be included in an exported policy.</summary>
public sealed class PolicyApp(string app, string executable, IReadOnlyList<string> enabled) : ObservableObject
{
    private bool _include = enabled.Count > 0;

    public string App { get; } = app;

    public string Executable { get; } = executable;

    public IReadOnlyList<string> Enabled { get; } = enabled;

    public string EnabledText => Enabled.Count == 0 ? "nothing proven" : string.Join(", ", Enabled);

    public bool Include
    {
        get => _include;
        set => Set(ref _include, value);
    }
}

/// <summary>Export, apply and rollback.</summary>
public sealed class PolicyViewModel : ObservableObject, IRefreshable
{
    private readonly AppServices _services;
    private string _status = string.Empty;

    public PolicyViewModel(AppServices services)
    {
        _services = services;
        ExportCommand = new RelayCommand(Export, () => Apps.Any(a => a.Include));
        ApplyCommand = new AsyncCommand(ApplyAsync, () => Elevated);
        RollbackCommand = new RelayCommand(Rollback, () => Elevated);
        services.WorkspaceChanged += Refresh;
        Refresh();
    }

    public ObservableCollection<PolicyApp> Apps { get; } = [];

    public ObservableCollection<string> History { get; } = [];

    public bool Elevated { get; } = Elevation.IsElevated;

    public string ElevationNote => Elevated
        ? "Apply and rollback change Image File Execution Options for the images in the policy. Every change is journaled and backed up."
        : "Apply and rollback need Serra to run elevated (Run as administrator). Export works without elevation.";

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public ICommand ExportCommand { get; }

    public ICommand ApplyCommand { get; }

    public ICommand RollbackCommand { get; }

    public void Refresh()
    {
        Apps.Clear();
        foreach (var (app, exe, enabled) in _services.Session.ProvenConfigurations(null))
        {
            Apps.Add(new PolicyApp(app, exe, [.. enabled]));
        }

        History.Clear();
        foreach (var entry in _services.Session.Journal.List().Where(e => e.Operation != JournalOperation.ImageTrial).Reverse())
        {
            History.Add($"{entry.Created.ToLocalTime():g}  {entry.Operation}  {entry.State}  {entry.Note ?? entry.RollsBack}");
        }
    }

    private void Export()
    {
        var dialog = new SaveFileDialog { Filter = "Exploit Protection XML (*.xml)|*.xml", FileName = "serra-policy.xml" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var doc = ExploitProtectionXml.BuildDocument(Apps.Where(a => a.Include).Select(a => (a.Executable, (IEnumerable<string>)a.Enabled)), _services.Catalog);
        File.WriteAllText(dialog.FileName, ExploitProtectionXml.Write(doc));
        Status = $"Exported {doc.Apps.Count} application(s) to {dialog.FileName}.";
    }

    private async Task ApplyAsync()
    {
        var dialog = new OpenFileDialog { Filter = "Exploit Protection XML (*.xml)|*.xml" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var entry = await Task.Run(() => PolicyService.CreateDefault().ApplyAsync(dialog.FileName, CancellationToken.None));
        Status = $"Applied to {entry.Note}. Backup: {entry.BackupDirectory}";
        Refresh();
    }

    private void Rollback()
    {
        var entry = PolicyService.CreateDefault().Rollback();
        Status = $"Rolled back: restored {string.Join(", ", entry.Restore.Select(s => s.Image))}.";
        Refresh();
    }
}
