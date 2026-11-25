using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using Serra.Core.Results;

namespace Serra.App.ViewModels;

/// <summary>A row in the Applications view.</summary>
public sealed record ApplicationRow(string App, string Executable, string Score, string Status, string LastSearch);

/// <summary>Applications in the workspace with their score, status and last search.</summary>
public sealed class ApplicationsViewModel : ObservableObject, IRefreshable
{
    private readonly AppServices _services;
    private readonly SearchViewModel _search;
    private readonly ResultsViewModel _results;
    private ApplicationRow? _selected;
    private string _status = string.Empty;

    public ApplicationsViewModel(AppServices services, SearchViewModel search, ResultsViewModel results)
    {
        _services = services;
        _search = search;
        _results = results;
        services.WorkspaceChanged += Refresh;
        BaselineCommand = new AsyncCommand(BaselineAsync, () => Selected is not null);
        SearchCommand = new RelayCommand(() =>
        {
            _search.App = Selected!.App;
            Navigate?.Invoke(_search);
        }, () => Selected is not null);
        ResultsCommand = new RelayCommand(() =>
        {
            _results.App = Selected!.App;
            Navigate?.Invoke(_results);
        }, () => Selected is not null);
        ReportCommand = new RelayCommand(OpenReport, () => Selected is not null);
        RefreshCommand = new RelayCommand(Refresh);
        Refresh();
    }

    public ObservableCollection<ApplicationRow> Rows { get; } = [];

    public ApplicationRow? Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public string WorkspacePath => _services.Session.Workspace.Root;

    public Action<ObservableObject>? Navigate { get; set; }

    public ICommand BaselineCommand { get; }

    public ICommand SearchCommand { get; }

    public ICommand ResultsCommand { get; }

    public ICommand ReportCommand { get; }

    public ICommand RefreshCommand { get; }

    public void Refresh()
    {
        Rows.Clear();
        var ws = _services.Session.Workspace;
        foreach (var app in ws.ListApps())
        {
            var search = SafeLoad(() => ws.LoadSearch(app));
            var baseline = SafeLoad(() => ws.LoadBaseline(app));
            var exe = search?.Executable ?? SafeLoad(() => ws.LoadWorkload(app))?.ImageName ?? "?";
            var status = search is not null
                ? search.BudgetExhausted ? "Searched (budget ran out)" : "Searched"
                : baseline is not null ? "Baseline ready" : "Recorded";
            Rows.Add(new ApplicationRow(app, exe,
                search is null ? "—" : string.Create(CultureInfo.CurrentCulture, $"{search.Score.Percent:0.#}%"),
                status,
                search is null ? "never" : search.Finished.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)));
        }

        OnPropertyChanged(nameof(WorkspacePath));
        Status = Rows.Count == 0 ? "No workloads yet. Record one on the Record page." : $"{Rows.Count} application(s)";
    }

    private async Task BaselineAsync()
    {
        var app = Selected!.App;
        Status = $"Running baseline for {app}…";
        var baseline = await Task.Run(() => _services.Session.BaselineAsync(app, _services.Settings.DefaultBaselineRuns, null, CancellationToken.None));
        Status = string.Create(CultureInfo.CurrentCulture, $"Baseline for {app}: flake rate {baseline.FlakeRate:P0} ({baseline.Failures}/{baseline.Runs}).");
        Refresh();
    }

    private void OpenReport()
    {
        var path = _services.Session.Workspace.ReportHtmlPath(Selected!.App);
        if (File.Exists(path))
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        else
        {
            Status = "No report yet; run a search first.";
        }
    }

    private static T? SafeLoad<T>(Func<T?> load)
        where T : class
    {
        try
        {
            return load();
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or Core.Workloads.WorkloadFormatException)
        {
            return null;
        }
    }
}

/// <summary>Formatting helpers shared by view models.</summary>
internal static class Format
{
    public static string Status(MitigationStatus status) => status switch
    {
        MitigationStatus.NotApplicable => "Not applicable",
        _ => status.ToString(),
    };
}
