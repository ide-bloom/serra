using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using Microsoft.Win32;
using Serra.Core;
using Serra.Core.Json;
using Serra.Policy;

namespace Serra.App.ViewModels;

/// <summary>Merges search results from several machines.</summary>
public sealed class FleetViewModel : ObservableObject
{
    private readonly AppServices _services;
    private FleetMergeResult? _merged;
    private string _status = "Add search.json files from each machine, then merge.";

    public FleetViewModel(AppServices services)
    {
        _services = services;
        AddCommand = new RelayCommand(Add);
        ClearCommand = new RelayCommand(() =>
        {
            Files.Clear();
            Lines.Clear();
            _merged = null;
        });
        MergeCommand = new RelayCommand(Merge, () => Files.Count > 0);
        SavePolicyCommand = new RelayCommand(SavePolicy, () => _merged is not null);
    }

    public ObservableCollection<string> Files { get; } = [];

    public ObservableCollection<string> Lines { get; } = [];

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public ICommand AddCommand { get; }

    public ICommand ClearCommand { get; }

    public ICommand MergeCommand { get; }

    public ICommand SavePolicyCommand { get; }

    private void Add()
    {
        var dialog = new OpenFileDialog { Filter = "Serra search results (search.json)|*.json", Multiselect = true };
        if (dialog.ShowDialog() == true)
        {
            foreach (var file in dialog.FileNames.Where(f => !Files.Contains(f)))
            {
                Files.Add(file);
            }
        }
    }

    private void Merge()
    {
        var results = Files.Select(f => Workspace.ReadJson(f, SerraJsonContext.Default.SearchResult) ?? throw new InvalidDataException($"{f} is not a search result.")).ToList();
        _merged = FleetMerger.Merge(results, _services.Catalog, DateTimeOffset.UtcNow);
        Lines.Clear();
        foreach (var app in _merged.Apps)
        {
            Lines.Add($"{app.Executable} — {app.Machines.Count} machine(s): {string.Join(", ", app.Machines)}");
            Lines.Add($"    enabled everywhere: {(app.Enabled.Count == 0 ? "none" : string.Join(", ", app.Enabled))}");
            foreach (var c in app.Constraints)
            {
                Lines.Add($"    {c.Mitigation} held back by {c.Machine} ({c.Status}): {c.Detail}");
            }
        }

        Status = $"Merged {results.Count} result(s) into {_merged.Apps.Count} application(s).";
    }

    private void SavePolicy()
    {
        var dialog = new SaveFileDialog { Filter = "Exploit Protection XML (*.xml)|*.xml", FileName = "serra-fleet-policy.xml" };
        if (dialog.ShowDialog() == true)
        {
            var doc = ExploitProtectionXml.BuildDocument(_merged!.Apps.Select(a => (a.Executable, (IEnumerable<string>)a.Enabled)), _services.Catalog);
            File.WriteAllText(dialog.FileName, ExploitProtectionXml.Write(doc));
            Status = $"Merged policy written to {dialog.FileName}.";
        }
    }
}
