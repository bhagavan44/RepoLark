using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RepoLark.Desktop;

internal sealed partial class RepositoryFilter(string label, string empty, Func<RepositoryItem, bool> matches) : ObservableObject
{
    public string Label { get; } = label;
    public string Empty { get; } = empty;
    public Func<RepositoryItem, bool> Matches { get; } = matches;

    // Repositories the filter covers, whatever the search says.
    [ObservableProperty]
    public partial int Count { get; set; }

    // Read aloud for the chip.
    public override string ToString() => $"{Label}, {Count}";
}

// One entry of the home table's group box. All covers every repository; otherwise Name is the group, or null for none.
internal sealed record GroupChoice(string Label, string? Name, bool All = false)
{
    public static readonly GroupChoice Every = new("All groups", null, true);
    public static readonly GroupChoice Ungrouped = new("No group", null);

    public bool Matches(RepositoryItem item) => All || string.Equals(item.Group, Name, StringComparison.OrdinalIgnoreCase);
    public override string ToString() => Label;
}

// The known repositories, narrowed by a search and one filter. Pinned ones always come first.
// The home table can also tick them, to act on several at once.
internal sealed partial class RepositoryListViewModel : ObservableObject
{
    private readonly AppState _state;
    private readonly bool _home;

    // The home table also searches remotes, and has its own filters and sort orders.
    public RepositoryListViewModel(AppState state, bool home = false)
    {
        _state = state;
        _home = home;
        Sort = home ? Sorts[0] : "Name";
        RepositoryFilter all = new("All", "No repositories yet.", _ => true);
        RepositoryFilter pinned = new("Pinned", "No pinned repositories.", r => r.IsPinned);
        Filters = home
            ?
            [
                all, pinned,
                new("Uncommitted", "No repositories with uncommitted changes.", r => r.IsDirty),
                new("To push", "No repositories have commits to push.", r => r.Status?.Ahead > 0),
                new("To pull", "No repositories have commits to pull.", r => r.Status?.Behind > 0),
                new("Problems", "No repositories have problems.", r => r.HasProblem),
                new("Conflicts", "No repositories have conflicts.", r => r.HasConflicts),
                new("Missing", "No repositories are missing.", r => r.IsUnavailable),
                new("Stale", "Every repository is up to date with its folder.", r => r.IsStale)
            ]
            : [all, pinned, new("Changed", "No repositories with changes.", r => r.IsDirty)];
        Filter = Filters[0];
        foreach (var item in state.Repositories) item.PropertyChanged += ItemChanged;
        state.Repositories.CollectionChanged += RepositoriesChanged;
        Rebuild();
    }

    public IReadOnlyList<RepositoryFilter> Filters { get; }
    public IReadOnlyList<string> Sorts { get; } = ["Needs attention first", "Name", "Last commit", "Recently used", "Most changes"];

    [ObservableProperty]
    public partial string Sort { get; set; }

    [ObservableProperty]
    public partial bool HasRepositories { get; private set; }

    [ObservableProperty]
    public partial int SelectedCount { get; private set; }

    public string SelectionText => $"{SelectedCount:N0} selected";

    // The header check box: every repository shown is ticked, none is, or some are.
    [ObservableProperty]
    public partial bool? AllShownSelected { get; private set; } = false;

    // Ticked repositories stay ticked while a filter or the search hides them.
    public IReadOnlyList<RepositoryItem> Selected => _state.Repositories.Where(r => r.IsSelected).ToArray();

    // The groups in use, between "All groups" and "No group".
    [ObservableProperty]
    public partial IReadOnlyList<GroupChoice> Groups { get; private set; } = [GroupChoice.Every];

    [ObservableProperty]
    public partial bool HasGroups { get; private set; }

    // Null only while the box swaps its entries.
    [ObservableProperty]
    public partial GroupChoice? Group { get; set; } = GroupChoice.Every;

    partial void OnGroupChanged(GroupChoice? value)
    {
        if (value != null && !_listingGroups) Rebuild();
    }

    private bool _listingGroups;

    private void ListGroups()
    {
        var names = _state.Repositories.Select(r => r.Group).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        HasGroups = names.Length > 0;
        GroupChoice[] choices = names.Length == 0 ? [GroupChoice.Every]
            : [GroupChoice.Every, .. names.Select(name => new GroupChoice(name, name)), GroupChoice.Ungrouped];
        if (Groups.SequenceEqual(choices)) return;
        var chosen = Group;
        _listingGroups = true;
        Groups = choices;
        // A group that lost its last member leaves the box, and the filter with it.
        Group = choices.FirstOrDefault(choice => choice == chosen) ?? GroupChoice.Every;
        OnPropertyChanged(nameof(Group));
        _listingGroups = false;
    }

    [RelayCommand]
    private void SelectShown()
    {
        var select = !Items.All(item => item.IsSelected);
        foreach (var item in Items) item.IsSelected = select;
        CountSelected();
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var item in _state.Repositories) item.IsSelected = false;
    }

    private void CountSelected()
    {
        SelectedCount = _state.Repositories.Count(r => r.IsSelected);
        OnPropertyChanged(nameof(SelectionText));
        var shown = Items.Count(r => r.IsSelected);
        AllShownSelected = shown == 0 ? false : shown == Items.Count ? true : null;
    }

    [ObservableProperty]
    public partial string? Query { get; set; }

    [ObservableProperty]
    public partial RepositoryFilter Filter { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<RepositoryItem> Items { get; private set; } = [];

    // Empty text means there are repositories to list.
    [ObservableProperty]
    public partial string EmptyText { get; private set; } = "";

    [RelayCommand]
    private void ClearQuery() => Query = "";

    partial void OnQueryChanged(string? value) => Rebuild();
    partial void OnFilterChanged(RepositoryFilter value) => Rebuild();
    partial void OnSortChanged(string value) => Rebuild();

    private void RepositoriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (RepositoryItem item in e.OldItems ?? Array.Empty<RepositoryItem>()) item.PropertyChanged -= ItemChanged;
        foreach (RepositoryItem item in e.NewItems ?? Array.Empty<RepositoryItem>()) item.PropertyChanged += ItemChanged;
        Rebuild();
    }

    private void ItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_home && e.PropertyName == nameof(RepositoryItem.IsSelected)) CountSelected();
        else if (e.PropertyName is nameof(RepositoryItem.Status) or nameof(RepositoryItem.IsPinned) or nameof(RepositoryItem.LastUsed)
            or nameof(RepositoryItem.LastCommit) or nameof(RepositoryItem.Remote) or nameof(RepositoryItem.Problem)
            or nameof(RepositoryItem.SignInNeeded) or nameof(RepositoryItem.Group) or nameof(RepositoryItem.IsMissing)
            or nameof(RepositoryItem.Name) or nameof(RepositoryItem.IsReplaced)) Rebuild();
    }

    // Larger comes first. Names settle the rest.
    private long Rank(RepositoryItem item) => Sort switch
    {
        // Problems, then what there is to pull, to commit, and to push.
        "Needs attention first" => item.HasProblem ? 4 : item.Status?.Behind > 0 ? 3 : item.IsDirty ? 2 : item.Status?.Ahead > 0 ? 1 : 0,
        "Recently used" => item.LastUsed.UtcTicks,
        "Most changes" => item.Status?.Files.Count ?? 0,
        "Last commit" => item.LastCommit?.UtcTicks ?? 0,
        _ => 0
    };

    private void Rebuild()
    {
        if (Filter == null) return; // The constructor sets the sort order first.
        HasRepositories = _state.Repositories.Count > 0;
        foreach (var filter in Filters) filter.Count = _state.Repositories.Count(filter.Matches);
        var query = Query?.Trim() ?? "";
        bool Has(string? text) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        if (_home) ListGroups();
        var group = Group ?? GroupChoice.Every;
        var items = _state.Repositories.Where(Filter.Matches).Where(group.Matches)
            .Where(r => Has(r.Name) || Has(r.Path) || Has(r.Status?.Branch) || _home && Has(r.Remote))
            // The sidebar lists by folder, with pinned repositories first in each.
            .OrderBy(r => _home ? "" : System.IO.Path.GetDirectoryName(r.Path), StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(r => r.IsPinned).ThenByDescending(Rank).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Path, StringComparer.Ordinal).ToArray();
        // Startup reads change one repository at a time. Keep the rows, and the focus, when the list stays the same.
        if (!Items.SequenceEqual(items)) Items = items;
        if (!_home)
        {
            string? heading = null;
            foreach (var item in items)
            {
                var parent = System.IO.Path.GetDirectoryName(item.Path) ?? item.Path;
                item.GroupHeader = string.Equals(parent, heading, StringComparison.OrdinalIgnoreCase) ? null
                    : System.IO.Path.GetFileName(parent) is { Length: > 0 } name ? name : parent;
                heading = parent;
            }
        }
        EmptyText = items.Length > 0 ? "" : query.Length > 0 ? $"No repositories match \"{query}\"."
            : !group.All ? "No repositories in this group match." : Filter.Empty;
        if (_home) CountSelected();
    }
}
