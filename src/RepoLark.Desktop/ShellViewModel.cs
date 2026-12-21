using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace RepoLark.Desktop;

internal abstract class ShellTab : ObservableObject;

// The grid icon. Always first, and it cannot be closed.
internal sealed class HomeTab : ShellTab;

internal sealed class RepositoryTab(RepositoryItem item) : ShellTab
{
    public RepositoryItem Item { get; } = item;
    public string CloseText => $"Close {Item.Name}";
}

internal sealed class ShellViewModel : ObservableObject
{
    private ShellTab _activeTab;
    private bool _restoring;

    public ShellViewModel(AppState state)
    {
        State = state;
        Repositories = new(state);
        AllRepositories = new(state, home: true);
        Home = new();
        Tabs = [Home];
        _activeTab = Home;
        Tabs.CollectionChanged += (_, e) =>
        {
            foreach (var tab in e.OldItems?.OfType<RepositoryTab>() ?? []) tab.Item.IsOpen = false;
            foreach (var tab in e.NewItems?.OfType<RepositoryTab>() ?? []) tab.Item.IsOpen = true;
        };
    }

    public AppState State { get; }
    // The sidebar and the home tab search and filter on their own.
    public RepositoryListViewModel Repositories { get; }
    public RepositoryListViewModel AllRepositories { get; }
    public HomeTab Home { get; }
    public ObservableCollection<ShellTab> Tabs { get; }

    public ShellTab ActiveTab
    {
        get => _activeTab;
        set
        {
            var previous = _activeTab;
            // The strip clears its selection for a moment while tabs change.
            if (value == null || !SetProperty(ref _activeTab, value)) return;
            if (previous is RepositoryTab left) left.Item.IsActive = false;
            if (value is RepositoryTab entered) entered.Item.IsActive = true;
            Save();
        }
    }

    // Focuses the repository's tab, or opens one.
    public RepositoryTab Open(string path)
    {
        var item = State.Get(path);
        var tab = Tabs.OfType<RepositoryTab>().FirstOrDefault(t => AppState.SamePath(t.Item.Path, item.Path));
        if (tab == null) Tabs.Add(tab = new(item));
        ActiveTab = tab;
        return tab;
    }

    public void Close(RepositoryTab tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        if (ActiveTab == tab) ActiveTab = Tabs[index - 1]; // The home tab is always further left.
        Tabs.RemoveAt(index);
        Save();
    }

    // Wraps around at both ends.
    public void Step(int offset) => ActiveTab = Tabs[(Tabs.IndexOf(ActiveTab) + offset + Tabs.Count) % Tabs.Count];

    public void Forget(RepositoryItem item)
    {
        if (Tabs.OfType<RepositoryTab>().FirstOrDefault(t => t.Item == item) is { } tab) Close(tab);
        State.Forget(item);
    }

    // Brings back the tabs from the last run. Only trusted repositories are ever saved.
    public void Restore()
    {
        _restoring = true;
        foreach (var path in State.OpenTabs)
        {
            var item = State.Get(path);
            if (State.IsTrusted(item)) Tabs.Add(new RepositoryTab(item));
        }
        var active = State.ActiveTab == null ? null : State.Get(State.ActiveTab);
        ActiveTab = Tabs.OfType<RepositoryTab>().FirstOrDefault(t => t.Item == active) ?? ActiveTab;
        _restoring = false;
    }

    public void Save()
    {
        if (_restoring) return;
        var open = Tabs.OfType<RepositoryTab>().Select(t => t.Item).Where(State.IsTrusted).Select(i => i.Path).ToArray();
        var active = (ActiveTab as RepositoryTab)?.Item.Path;
        State.SaveTabs(open, open.Contains(active) ? active : null);
    }
}
