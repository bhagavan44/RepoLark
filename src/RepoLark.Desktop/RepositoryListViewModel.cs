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
}

// The known repositories, narrowed by a search and one filter. Pinned ones come first, then by name.
internal sealed partial class RepositoryListViewModel : ObservableObject
{
    private readonly AppState _state;

    public RepositoryListViewModel(AppState state)
    {
        _state = state;
        Filters =
        [
            new("All", "No repositories yet.", _ => true),
            new("Pinned", "No pinned repositories.", r => r.IsPinned),
            new("Changed", "No repositories with changes.", r => r.IsDirty)
        ];
        Filter = Filters[0];
        foreach (var item in state.Repositories) item.PropertyChanged += ItemChanged;
        state.Repositories.CollectionChanged += RepositoriesChanged;
        Rebuild();
    }

    public IReadOnlyList<RepositoryFilter> Filters { get; }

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

    private void RepositoriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (RepositoryItem item in e.OldItems ?? Array.Empty<RepositoryItem>()) item.PropertyChanged -= ItemChanged;
        foreach (RepositoryItem item in e.NewItems ?? Array.Empty<RepositoryItem>()) item.PropertyChanged += ItemChanged;
        Rebuild();
    }

    private void ItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RepositoryItem.Status) or nameof(RepositoryItem.IsPinned)) Rebuild();
    }

    private void Rebuild()
    {
        foreach (var filter in Filters) filter.Count = _state.Repositories.Count(filter.Matches);
        var query = Query?.Trim() ?? "";
        bool Has(string? text) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        var items = _state.Repositories.Where(Filter.Matches)
            .Where(r => Has(r.Name) || Has(r.Path) || Has(r.Status?.Branch))
            .OrderByDescending(r => r.IsPinned).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Path, StringComparer.Ordinal).ToArray();
        // Startup reads change one repository at a time. Keep the rows, and the focus, when the list stays the same.
        if (!Items.SequenceEqual(items)) Items = items;
        EmptyText = items.Length > 0 ? "" : query.Length > 0 ? $"No repositories match \"{query}\"." : Filter.Empty;
    }
}
