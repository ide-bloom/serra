using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using Serra.Observe.Etw;
using Serra.Search;
using Serra.Workload;

namespace Serra.App.ViewModels;

/// <summary>Runs a search with live progress: configurations tried, current subset, elapsed and remaining budget.</summary>
public sealed class SearchViewModel : ObservableObject, IRefreshable, IDisposable
{
    private readonly AppServices _services;
    private readonly ResultsViewModel _results;
    private CancellationTokenSource? _cts;
    private string? _app;
    private double _budget;
    private int _runsPerConfig;
    private string _include = string.Empty;
    private string _exclude = string.Empty;
    private bool _perImage;
    private bool _running;
    private string _phase = "Idle";
    private string _currentConfig = string.Empty;
    private int _configurations;
    private int _runs;
    private string _elapsed = "00:00";
    private string _remaining = "—";

    public SearchViewModel(AppServices services, ResultsViewModel results)
    {
        _services = services;
        _results = results;
        _budget = services.Settings.DefaultBudgetMinutes;
        _runsPerConfig = services.Settings.DefaultRunsPerConfig;
        StartCommand = new AsyncCommand(RunAsync, () => !Running && App is not null);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => Running);
        services.WorkspaceChanged += Refresh;
        Refresh();
    }

    public ObservableCollection<string> Apps { get; } = [];

    public ObservableCollection<string> Log { get; } = [];

    public ObservableCollection<string> LiveEvents { get; } = [];

    public string? App
    {
        get => _app;
        set => Set(ref _app, value);
    }

    public double Budget
    {
        get => _budget;
        set => Set(ref _budget, value);
    }

    public int RunsPerConfig
    {
        get => _runsPerConfig;
        set => Set(ref _runsPerConfig, value);
    }

    public string Include
    {
        get => _include;
        set => Set(ref _include, value);
    }

    public string Exclude
    {
        get => _exclude;
        set => Set(ref _exclude, value);
    }

    public bool PerImage
    {
        get => _perImage;
        set => Set(ref _perImage, value);
    }

    public bool Running
    {
        get => _running;
        private set => Set(ref _running, value);
    }

    public string Phase
    {
        get => _phase;
        private set => Set(ref _phase, value);
    }

    public string CurrentConfig
    {
        get => _currentConfig;
        private set => Set(ref _currentConfig, value);
    }

    public int Configurations
    {
        get => _configurations;
        private set => Set(ref _configurations, value);
    }

    public int Runs
    {
        get => _runs;
        private set => Set(ref _runs, value);
    }

    public string Elapsed
    {
        get => _elapsed;
        private set => Set(ref _elapsed, value);
    }

    public string Remaining
    {
        get => _remaining;
        private set => Set(ref _remaining, value);
    }

    public ICommand StartCommand { get; }

    public ICommand CancelCommand { get; }

    public void Dispose() => _cts?.Dispose();

    public void Refresh()
    {
        var current = App;
        Apps.Clear();
        foreach (var app in _services.Session.Workspace.ListApps())
        {
            Apps.Add(app);
        }

        App = current is not null && Apps.Contains(current) ? current : Apps.FirstOrDefault();
    }

    private HashSet<string> Ids(string text) =>
        text.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries).Select(id => _services.Catalog[id].Id).ToHashSet(StringComparer.Ordinal);

    private async Task RunAsync()
    {
        var include = Ids(Include);
        var request = new SearchRequest
        {
            App = App!,
            Budget = TimeSpan.FromMinutes(Budget),
            RunsPerConfig = RunsPerConfig,
            Include = include.Count == 0 ? null : include,
            Exclude = Ids(Exclude),
            PerImageOnly = PerImage,
        };
        Log.Clear();
        LiveEvents.Clear();
        Running = true;
        _cts = new CancellationTokenSource();
        var dispatcher = System.Windows.Application.Current.Dispatcher;
        using var monitor = EtwMitigationMonitor.TryStart(_services.Catalog, processEvents: false);
        if (monitor is not null)
        {
            monitor.MitigationEventReceived += e => dispatcher.BeginInvoke(() => LiveEvents.Insert(0, $"{e.Time.ToLocalTime():T}  event {e.EventId}  {e.Detail}"));
        }

        var progress = new Progress<SearchProgress>(p =>
        {
            Phase = p.Phase;
            Configurations = p.ConfigurationsTried;
            Runs = p.RunsCompleted;
            CurrentConfig = string.Join(", ", p.CurrentConfig);
            Elapsed = p.Elapsed.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
            Remaining = p.Remaining.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
            if (p.LastRun is { } run)
            {
                var what = run.Audited.Count > 0 ? "audit " + string.Join(", ", run.Audited) : string.Join(", ", run.Enforced);
                var why = run.Passed || run.Violations.Count == 0 ? string.Empty : $" — {run.Violations[0].Oracle}: {run.Violations[0].Actual}";
                Log.Insert(0, $"{run.Id}  {(run.Passed ? "pass" : "FAIL")}  {{{what}}}{why}");
            }
        });

        try
        {
            var result = await Task.Run(() => _services.Session.SearchAsync(request, progress, _cts.Token));
            Phase = string.Create(CultureInfo.CurrentCulture, $"Done: score {result.Score.Percent:0.#}% ({result.FinalConfig.Count} mitigations enabled)");
            _results.App = result.App;
            _results.Refresh();
        }
        finally
        {
            Running = false;
            _cts.Dispose();
            _cts = null;
        }
    }
}
