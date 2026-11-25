using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using Serra.Core.Results;

namespace Serra.App.ViewModels;

/// <summary>One mitigation in the Results view, with its evidence chain.</summary>
public sealed record MitigationRow(string Id, string Name, string Status, MitigationStatus Kind, int Weight, string Method, IReadOnlyList<string> Evidence)
{
    public string Summary => Evidence.Count == 0 ? string.Empty : Evidence[0];
}

/// <summary>Per-mitigation status and evidence for the last search of an application.</summary>
public sealed class ResultsViewModel : ObservableObject, IRefreshable
{
    private readonly AppServices _services;
    private string? _app;
    private string _headline = "Select an application with a search result.";
    private MitigationRow? _selected;

    public ResultsViewModel(AppServices services)
    {
        _services = services;
        services.WorkspaceChanged += Refresh;
    }

    public ObservableCollection<string> Apps { get; } = [];

    public ObservableCollection<MitigationRow> Rows { get; } = [];

    public string? App
    {
        get => _app;
        set
        {
            if (Set(ref _app, value))
            {
                Load();
            }
        }
    }

    public string Headline
    {
        get => _headline;
        private set => Set(ref _headline, value);
    }

    public MitigationRow? Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    public void Refresh()
    {
        var current = App;
        Apps.Clear();
        foreach (var app in _services.Session.Workspace.ListApps().Where(a => File.Exists(_services.Session.Workspace.SearchPath(a))))
        {
            Apps.Add(app);
        }

        if (current is not null && Apps.Contains(current))
        {
            Load();
        }
        else
        {
            App = Apps.FirstOrDefault();
        }
    }

    private void Load()
    {
        Rows.Clear();
        var result = App is null ? null : _services.Session.Workspace.LoadSearch(App);
        if (result is null)
        {
            Headline = "Select an application with a search result.";
            return;
        }

        Headline = string.Create(CultureInfo.CurrentCulture,
            $"{result.Executable}: score {result.Score.Percent:0.#}% ({result.Score.Achieved}/{result.Score.Maximum}), {result.Runs.Count} trials over {result.Verdicts.Count} configurations, {result.Machine.Name} build {result.Machine.Build}");
        foreach (var m in result.Mitigations.OrderBy(m => m.Status).ThenByDescending(m => m.Weight))
        {
            var evidence = m.Evidence.Select(e => e.TrialId is null ? $"{e.Kind}: {e.Detail}" : $"{e.Kind} ({e.TrialId}): {e.Detail}").ToList();
            Rows.Add(new MitigationRow(m.Id, m.Name, Format.Status(m.Status), m.Status, m.Weight, m.Method, evidence));
        }

        Selected = Rows.FirstOrDefault(r => r.Kind == MitigationStatus.Incompatible) ?? Rows.FirstOrDefault();
    }
}
