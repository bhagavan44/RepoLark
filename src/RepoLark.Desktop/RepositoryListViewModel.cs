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

// The known repositories, narrowed by a search and one filter. Pinned ones always come first.
internal sealed partial class RepositoryListViewModel : ObservableObject
{
    private readonly AppState _state;
    private readonly bool _home;

    // The home table also searches remotes, and has one more filter and a sort order.
    public RepositoryListViewModel(AppState state, bool home = false)
    {
        _state = state;
        _home = home;
        Sort = home ? Sorts[0] : "Name";
        Filters =
        [
            new("All", "No repositories yet.", _ => true),
            new("Pinned", "No pinned repositories.", r => r.IsPinned),
            new(home ? "With changes" : "Changed", "No repositories with changes.", r => r.IsDirty),
            .. home ? [new("Behind remote", "No repositories are behind their remote.", IsBehind)] : Array.Empty<RepositoryFilter>()
        ];
        Filter = Filters[0];
        foreach (var item in state.Repositories) item.PropertyChanged += ItemChanged;
        state.Repositories.CollectionChanged += RepositoriesChanged;
        Rebuild();
    }

    private static bool IsBehind(RepositoryItem item) => item.Status?.Behind > 0;

    public IReadOnlyList<RepositoryFilter> Filters { get; }
    public IReadOnlyList<string> Sorts { get; } = ["Recently used", "Name", "Most changes", "Last commit"];

    [ObservableProperty]
    public partial string Sort { get; set; }

    [ObservableProperty]
    public partial bool HasRepositories { get; private set; }

    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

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
        if (e.PropertyName is nameof(RepositoryItem.Status) or nameof(RepositoryItem.IsPinned) or nameof(RepositoryItem.LastUsed)
            or nameof(RepositoryItem.LastCommit) or nameof(RepositoryItem.Remote)) Rebuild();
    }

    // Larger comes first. Names settle the rest.
    private long Rank(RepositoryItem item) => Sort switch
    {
        "Recently used" => item.LastUsed.UtcTicks,
        "Most changes" => item.Status?.Files.Count ?? 0,
        "Last commit" => item.LastCommit?.UtcTicks ?? 0,
        _ => 0
    };

    private void Rebuild()
    {
        if (Filter == null) return; // The constructor sets the sort order first.
        var all = _state.Repositories;
        var behind = all.Count(IsBehind);
        HasRepositories = all.Count > 0;
        Summary = $"{all.Count:N0} {(all.Count == 1 ? "repository" : "repositories")} · {all.Count(r => r.IsDirty):N0} with local changes · " +
            $"{behind:N0} behind {(behind == 1 ? "its" : "their")} remote";
        foreach (var filter in Filters) filter.Count = _state.Repositories.Count(filter.Matches);
        var query = Query?.Trim() ?? "";
        bool Has(string? text) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        var items = _state.Repositories.Where(Filter.Matches)
            .Where(r => Has(r.Name) || Has(r.Path) || Has(r.Status?.Branch) || _home && Has(r.Remote))
            .OrderByDescending(r => r.IsPinned).ThenByDescending(Rank).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Path, StringComparer.Ordinal).ToArray();
        // Startup reads change one repository at a time. Keep the rows, and the focus, when the list stays the same.
        if (!Items.SequenceEqual(items)) Items = items;
        EmptyText = items.Length > 0 ? "" : query.Length > 0 ? $"No repositories match \"{query}\"." : Filter.Empty;
    }
}
