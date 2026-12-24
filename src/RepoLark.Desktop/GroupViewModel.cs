using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RepoLark.Desktop;

// The panel that puts one or several repositories in a group.
internal sealed partial class GroupViewModel(AppState state) : ObservableObject
{
    private IReadOnlyList<RepositoryItem> _items = [];

    [ObservableProperty] public partial bool IsOpen { get; private set; }
    [ObservableProperty] public partial string Title { get; private set; } = "";
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string? Name { get; set; }
    [ObservableProperty] public partial IReadOnlyList<string> Existing { get; private set; } = [];
    [ObservableProperty] public partial bool IsGrouped { get; private set; }

    public void Open(IReadOnlyList<RepositoryItem> items)
    {
        _items = items;
        Title = items.Count == 1 ? $"Group {items[0].Name}" : $"Group {items.Count:N0} repositories";
        var groups = items.Select(i => i.Group).Distinct().ToArray();
        Name = groups.Length == 1 ? groups[0] : null;
        IsGrouped = groups.Any(g => g != null);
        Existing = state.Repositories.Select(r => r.Group).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        IsOpen = true;
    }

    private bool HasName => !string.IsNullOrWhiteSpace(Name);

    [RelayCommand(CanExecute = nameof(HasName))]
    private void Save() => Finish(Name);

    [RelayCommand]
    private void Pick(string name) => Finish(name);

    [RelayCommand]
    private void Remove() => Finish(null);

    [RelayCommand]
    private void Cancel() => IsOpen = false;

    private void Finish(string? name)
    {
        state.SetGroup(_items, name);
        IsOpen = false;
    }
}
