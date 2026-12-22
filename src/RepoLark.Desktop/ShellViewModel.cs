using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using RepoLark.Core;

namespace RepoLark.Desktop;

internal abstract class ShellTab : ObservableObject;

// The grid icon. Always first, and it cannot be closed.
internal sealed class HomeTab : ShellTab;

// One at most. It is not restored on the next launch.
internal sealed class SettingsTab : ShellTab;

internal sealed class RepositoryTab(RepositoryItem item) : ShellTab
{
    public RepositoryItem Item { get; } = item;
    public string CloseText => $"Close {Item.Name}";
}

internal sealed partial class ShellViewModel : ObservableObject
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
    public SettingsTab Settings { get; } = new();
    public ObservableCollection<ShellTab> Tabs { get; }

    // The Workflows screen takes the home tab's place while it is open.
    [ObservableProperty]
    public partial bool ShowsWorkflows { get; private set; }

    // The home tab's second page.
    [ObservableProperty]
    public partial bool ShowsReleaseFlow { get; set; }

    private ShellTab? _cameFrom;

    public void OpenWorkflows()
    {
        if (ShowsWorkflows && ActiveTab == Home) return;
        _cameFrom = ActiveTab;
        ActiveTab = Home;
        ShowsWorkflows = true;
    }

    // Back to where it was opened from.
    public void CloseWorkflows()
    {
        ShowsWorkflows = false;
        if (_cameFrom != null && Tabs.Contains(_cameFrom)) ActiveTab = _cameFrom;
        _cameFrom = null;
    }

    public void ShowHome()
    {
        ShowsWorkflows = false;
        ActiveTab = Home;
    }

    public ShellTab ActiveTab
    {
        get => _activeTab;
        set
        {
            var previous = _activeTab;
            // The strip clears its selection for a moment while tabs change.
            if (value == null || !SetProperty(ref _activeTab, value)) return;
            if (value != Home) ShowsWorkflows = false;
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

    public void OpenSettings()
    {
        if (!Tabs.Contains(Settings)) Tabs.Add(Settings);
        ActiveTab = Settings;
    }

    // Puts a repository's tab back where it was, without leaving the current one.
    public void Reopen(RepositoryItem item, int index)
    {
        if (Tabs.OfType<RepositoryTab>().Any(t => t.Item == item)) return;
        Tabs.Insert(Math.Clamp(index, 1, Tabs.Count), new RepositoryTab(item));
        Save();
    }

    public void Close(ShellTab tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index <= 0) return; // The home tab stays.
        if (ActiveTab == tab) ActiveTab = Tabs[index - 1]; // The home tab is always further left.
        Tabs.RemoveAt(index);
        Save();
    }

    // Wraps around at both ends.
    public void Step(int offset) => ActiveTab = Tabs[(Tabs.IndexOf(ActiveTab) + offset + Tabs.Count) % Tabs.Count];

    public void Forget(RepositoryItem item)
    {
        CloseTabOf(item);
        State.Forget(item);
    }

    // Returns what stopped being trusted, for an undo.
    public IReadOnlyList<RepositoryItem> RemoveFolder(string folder)
    {
        var gone = State.RemoveFolder(folder);
        foreach (var item in gone) CloseTabOf(item);
        return gone;
    }

    private void CloseTabOf(RepositoryItem item)
    {
        if (Tabs.OfType<RepositoryTab>().FirstOrDefault(t => t.Item == item) is { } tab) Close(tab);
    }

    // Brings back the tabs from the last run. Only trusted repositories are ever saved.
    public void Restore()
    {
        if (State.Settings.Startup == StartupView.AllRepositories) return;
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
