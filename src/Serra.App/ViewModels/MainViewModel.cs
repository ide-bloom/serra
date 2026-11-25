namespace Serra.App.ViewModels;

/// <summary>One entry in the navigation pane.</summary>
public sealed record NavigationItem(string Title, string Glyph, ObservableObject Page);

/// <summary>The shell: navigation between the views.</summary>
public sealed class MainViewModel : ObservableObject
{
    private NavigationItem _selected;

    public MainViewModel(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var results = new ResultsViewModel(services);
        var search = new SearchViewModel(services, results);
        Items =
        [
            new NavigationItem("Applications", "", new ApplicationsViewModel(services, search, results)),
            new NavigationItem("Record", "", new RecorderViewModel(services)),
            new NavigationItem("Search", "", search),
            new NavigationItem("Results", "", results),
            new NavigationItem("Policy", "", new PolicyViewModel(services)),
            new NavigationItem("Fleet merge", "", new FleetViewModel(services)),
            new NavigationItem("Settings", "", new SettingsViewModel(services)),
        ];
        _selected = Items[0];
        foreach (var item in Items)
        {
            if (item.Page is ApplicationsViewModel apps)
            {
                apps.Navigate = page => Selected = Items.First(i => i.Page == page);
            }
        }
    }

    public IReadOnlyList<NavigationItem> Items { get; }

    public NavigationItem Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value) && value.Page is IRefreshable refreshable)
            {
                refreshable.Refresh();
            }
        }
    }
}

/// <summary>A view that reloads its data when shown.</summary>
public interface IRefreshable
{
    void Refresh();
}
