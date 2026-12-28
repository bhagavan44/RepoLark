using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using RepoLark.Core;
using RepoLark.Git;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

public partial class MainWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<RepositoryTab, RepositoryTabView> _views = [];
    private readonly AppState _state;
    private readonly SqliteWorkspaceStore? _database;
    private readonly ShellViewModel _shell;
    private IRepositoryReader? _reader;
    private IRepositoryWriter? _writer;
    private readonly RemoteWorkViewModel _work;
    private readonly CloneViewModel _clone = new();
    private string _notice = "Checking Git version…";
    // The sidebar's width while it is folded away.
    private double _sidebarWidth = 264;

    public MainWindow() : this(null)
    {
    }

    private readonly IDiscardStore? _discards;

    internal MainWindow(IRepositoryReader? reader = null, IWorkspaceStore? store = null, ISettingsStore? settings = null,
        IDiscardStore? discards = null, IWorkflowStore? workflows = null)
    {
        InitializeComponent();
        _discards = discards;
        _database = store as SqliteWorkspaceStore;
        Closing += FlushWorkspace;
        _state = new(store, settings, workflows);
        _shell = new(_state);
        TabStrip.DataContext = Sidebar.DataContext = _shell;
        Home.DataContext = _shell.AllRepositories;
        WireTitleBar();
        _work = new(_state)
        {
            Sync = () => RemoteSync,
            Finished = AfterRemoteWork,
            Report = line =>
            {
                _notice = line;
                ShowStatus();
            }
        };
        WireRemote();
        WireRefresh();
        WireNewRepository();
        WireFolders();
        WireSettings();
        WireWorkflows();
        WireReleases();
        WireLocate();
        WireActivity();
        WireNotices();
        var program = _state.Settings.GitPath;
        _state.SettingsChanged += () =>
        {
            ApplySettings();
            var before = program;
            program = _state.Settings.GitPath;
            FollowGitSetting(before);
        };
        ApplySettings();
        _state.SaveFailed += () => StatusBar.Warn("Cannot save your settings. Changes apply until you close RepoLark.");
        _state.Repositories.CollectionChanged += (_, _) => ShowStatus();
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ShellViewModel.ActiveTab) or nameof(ShellViewModel.ShowsWorkflows)
                or nameof(ShellViewModel.ShowsReleaseFlow)) ShowActiveTab();
        };
        _shell.Tabs.CollectionChanged += (_, _) =>
        {
            CloseViews();
            ShowStatus();
        };
        Home.Add.Click += Pick;
        Home.FirstOpen.Click += Pick;
        StatusBar.Cancel.Click += Stop;
        Home.OpenRequested += item => _shell.Open(item.Path);
        Home.ForgetRequested += _shell.Forget;
        Home.PinRequested += _state.TogglePin;
        Home.RenameRequested += _state.Rename;
        // Tunnel, so Ctrl+Tab arrives before focus navigation uses it.
        AddHandler(KeyDownEvent, HandleShortcut, RoutingStrategies.Tunnel);
        _ = new FocusKeeper(this);
        Opened += DetectGit;
        Activated += (_, _) =>
        {
            foreach (var view in _views.Values) view.Workspace.Refocused();
            RefreshVisible();
        };
        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            foreach (var view in _views.Values) view.Workspace.Close();
        };
        // A test's reader can write too. The real one is paired with a writer once Git is found.
        if (reader != null) UseGit(reader, reader as IRepositoryWriter);
    }

    private bool _flushing;
    private async void FlushWorkspace(object? sender, WindowClosingEventArgs e)
    {
        if (e.Cancel || _database == null) return;
        var pending = _database.FlushAsync();
        if (pending.IsCompleted) return;
        e.Cancel = true;
        if (_flushing) return;
        _flushing = true;
        try { await pending; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusBar.Warn("Could not save changes. Check the workspace before closing again.");
            return;
        }
        finally { _flushing = false; }
        Close();
    }

    // The view of the active repository tab, or null on the home tab.
    internal RepositoryTabView? ActiveView => _shell.ActiveTab is RepositoryTab tab ? _views.GetValueOrDefault(tab) : null;

    internal ShellViewModel Shell => _shell;

    private void UseGit(IRepositoryReader reader, IRepositoryWriter? writer)
    {
        _reader = reader;
        _writer = writer;
        _notice = "Ready";
        Home.Add.IsEnabled = Home.AddFolder.IsEnabled = true;
        ShowRemoteActions();
        _shell.Restore();
        ShowActiveTab();
        RefreshRepositories(_state.Repositories);
        ScanFolders();
        StartRotation();
    }

    private async void RefreshRepositories(IEnumerable<RepositoryItem> items)
    {
        if (_reader == null) return;
        try
        {
            var batch = items.ToArray();
            var started = DateTimeOffset.UtcNow;
            await _state.RefreshAsync(batch, _reader, _lifetime.Token);
            // Only what this pass read: an entry it skipped keeps its older time.
            RecordChecks(batch.Where(i => i.Problem == null && i.CheckedAt >= started).ToArray());
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async void RecordChecks(IReadOnlyList<RepositoryItem> items)
    {
        if (_database == null || items.Count == 0) return;
        try
        {
            await _database.RecordChecksAsync(items.Select(i => i.Path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusBar.Warn("Cannot save the last refresh time. Check workspace access.");
        }
    }

    // Opens the folder in a tab. The tab asks for trust unless the user gave it before.
    internal void OpenFolder(string path) => _shell.Open(path);

    private async void ShowActiveTab()
    {
        if (_shell.ActiveTab is RepositoryTab tab && _reader != null && !_views.ContainsKey(tab)) AddView(tab);
        var active = ActiveView;
        Settings.IsVisible = _shell.ActiveTab is SettingsTab;
        ShowWorkflows(_shell.ShowsWorkflows && _shell.ActiveTab == _shell.Home);
        var onHome = active == null && !Settings.IsVisible && !Workflows.IsVisible;
        ShowReleaseFlow(onHome && _shell.ShowsReleaseFlow);
        Home.IsVisible = onHome && !ReleaseFlow.IsVisible;
        Workspaces.IsVisible = active != null;
        if (active != null) Sidebar.RevealActive();
        foreach (var view in _views.Values) view.IsVisible = view == active;
        ShowStatus();
        if (active != null) KeepWatching(active.Workspace);
        if (active != null) await active.ShowAsync();
        else
        {
            foreach (var item in _state.Repositories) item.UpdateAge();
            // Coming back to the list picks up repositories added to the folders since.
            if (Home.IsVisible) ScanFolders();
        }
    }

    private void AddView(RepositoryTab tab)
    {
        var trusted = _state.IsTrusted(tab.Item);
        if (trusted) _state.Note(tab.Item);
        var view = new RepositoryTabView(tab.Item, _reader!, _writer, trusted);
        view.Trust.Dismissed += (_, _) => _shell.Close(tab);
        view.Workspace.StatusChanged += () =>
        {
            if (view == ActiveView) ShowStatus();
        };
        view.Workspace.RepositoryOpened += status =>
        {
            // Or approved just now, after its folder came to lead somewhere else.
            var added = !trusted || !_state.IsTrusted(tab.Item);
            trusted = true;
            // Without a status, the read from launch is still on its way.
            var moved = tab.Item.Status is { } last && last.Head != status.Head;
            _state.Remember(tab.Item, status);
            RecordChecks([tab.Item]);
            if (added) _shell.Save(); // A tab is saved once its repository is trusted.
            if (added || moved) RefreshRepositories([tab.Item]); // Reads the remote and last commit, which the status lacks.
        };
        view.Workspace.Item = tab.Item;
        view.Workspace.Project.DataContext = view.Workspace.PendingName.DataContext = tab.Item;
        view.Workspace.State = _state;
        view.Workspace.WriteFinished = () =>
        {
            var item = tab.Item;
            var affected = _state.Repositories.Where(other => other == item || item.Target != null &&
                other.Target?.CommonDirectory == item.Target.CommonDirectory).ToArray();
            foreach (var (other, open) in _views.ToArray())
                if (open != view && affected.Contains(other.Item)) open.Workspace.Changed(null);
            RefreshRepositories(affected);
            OutdateParents(item);
        };
        WireWorktrees(tab, view.Workspace);
        WireSubmodules(view.Workspace);
        view.Workspace.DraftStore = _database;
        view.Workspace.DraftWarning = () => StatusBar.Warn("Cannot load or save the commit draft. Keep a copy before closing.");
        view.Workspace.Sync = () => RemoteSync;
        view.Workspace.Accounts = Accounts;
        view.Workspace.HostsRequested = OpenHosts;
        view.Workspace.Prune = () => _state.Settings.PruneOnFetch;
        view.Workspace.AssignedTo = () => _state.WorkflowOf(tab.Item);
        view.Workspace.DefaultTitles = () => _state.Settings.CommitTitles;
        view.Workspace.WhenDiverged = () => _state.Settings.WhenDiverged;
        view.Workspace.MayReplace = () => _state.Settings.AskToReplaceCommits;
        view.Workspace.IgnoreSpacing = _state.Settings.HideSpacingChanges;
        view.Workspace.ApplyWorkflow();
        view.Workspace.Discards = _discards;
        view.Workspace.DiscardRules = () => (_state.Settings.AskBeforeDiscarding, _state.Settings.KeepDiscardedDays);
        view.Workspace.WrapChanged += wrap => _state.Settings = _state.Settings with { WrapLines = wrap };
        view.Workspace.SplitChanged += split => _state.Settings = _state.Settings with { SplitDiffs = split };
        view.Workspace.ListFilesAsTree(_state.FilesAsTree);
        view.Workspace.FilesAsTreeChanged += tree =>
        {
            // One choice for every tab.
            _state.FilesAsTree = tree;
            foreach (var other in _views.Values) other.Workspace.ListFilesAsTree(tree);
        };
        _views.Add(tab, view);
        Views.Children.Add(view);
    }

    private void CloseViews()
    {
        foreach (var (tab, view) in _views.Where(pair => !_shell.Tabs.Contains(pair.Key)).ToArray())
        {
            view.Workspace.Close();
            _watched.Remove(view.Workspace);
            Views.Children.Remove(view);
            _views.Remove(tab);
        }
    }

    private void ShowStatus()
    {
        UpdateMenu();
        var workspace = ActiveView?.Workspace;
        StatusBar.ShowRepository((_shell.ActiveTab as RepositoryTab)?.Item);
        StatusBar.ShowActivity(_shell.ActiveTab is SettingsTab ? "Changes are saved as you make them"
            : Workflows.IsVisible ? _setup.Status
            : ReleaseFlow.IsVisible ? _releases.Status
            : workspace == null ? _notice
            : workspace.Activity is { } activity ? OperationText.Progress(activity) : workspace.Message,
            workspace?.Activity?.CanCancel ?? workspace?.IsBusy == true);
        StatusBar.ShowOpenCount(_state.Repositories.Count(r => r.IsOpen), _state.Repositories.Count);
    }

    internal ThemePreference ThemeChoice
    {
        get => _state.Theme;
        set => ApplyTheme(value);
    }

    private void ApplyTheme(ThemePreference theme) => _state.Theme = theme;

    private void ApplySettings()
    {
        var settings = _state.Settings;
        RequestedThemeVariant = settings.Theme switch
        {
            ThemePreference.Light => ThemeVariant.Light,
            ThemePreference.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
        var scale = settings.InterfaceSize / 100.0;
        Scaled.LayoutTransform = scale == 1 ? null : new ScaleTransform(scale, scale);
        // Diffs read these. The defaults in Tokens.axaml are for a text size of 12.
        Resources["CodeFontSize"] = (double)settings.CodeTextSize;
        Resources["CodeLineHeight"] = Math.Round(settings.CodeTextSize * 22 / 12.0);
        Resources["CodeNumberWidth"] = Math.Round(settings.CodeTextSize * 3.0);
        Resources["CodeTabWidth"] = settings.TabWidth;
        Resources["CodeWrap"] = settings.WrapLines;
        Resources["CodeShowSpaces"] = settings.ShowSpaces;
        Resources["CodeSplit"] = settings.SplitDiffs;
        foreach (var view in _views.Values)
        {
            view.Workspace.IgnoreSpacing = settings.HideSpacingChanges;
            view.Workspace.ApplyWorkflow();
        }
        ShowSidebar(settings.SidebarCollapsed);
        UpdateMenu();
    }

    private void ShowSidebar(bool collapsed)
    {
        var column = Workspaces.ColumnDefinitions[0];
        var was = column.MaxWidth == 48;
        Sidebar.ShowCollapsed(collapsed);
        SidebarSplitter.IsVisible = !collapsed;
        if (collapsed == was) return;
        if (collapsed)
        {
            _sidebarWidth = column.Width.Value;
            (column.MinWidth, column.MaxWidth, column.Width) = (48, 48, new(48));
        }
        else (column.MaxWidth, column.MinWidth, column.Width) = (320, 220, new(_sidebarWidth));
    }

    private async void DetectGit(object? sender, EventArgs e)
    {
        if (_reader != null) return;
        try
        {
            await StartGitAsync();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async void Pick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "Choose the folder containing .git" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) OpenFolder(path);
    }

    // Stops what the status bar is showing.
    private void Stop(object? sender, RoutedEventArgs e)
    {
        if (ActiveView?.Workspace is not { } workspace) return;
        if (workspace.Activity is { } activity) _state.Activity.Cancel(activity.Id);
        else workspace.Cancel();
    }

    private void Refresh()
    {
        if (ActiveView is { } view) view.Workspace.Reload();
        else if (Workflows.IsVisible) OpenWorkflowScreen();
        else if (ReleaseFlow.IsVisible) LoadReleases();
        else
        {
            RefreshRepositories(_state.Repositories);
            ScanFolders();
        }
    }

    private void CloseActiveTab()
    {
        _shell.Close(_shell.ActiveTab);
        TabStrip.FocusActiveTab();
    }

    private static KeyModifiers CommandModifiers =>
        Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;

    private void HandleShortcut(object? sender, KeyEventArgs e)
    {
        if (ScanPanel.IsVisible || ReviewPanel.IsVisible || LocatePanel.IsVisible)
        {
            if (e.Key == Key.Escape)
            {
                if (LocatePanel.IsVisible) CancelLocate();
                else CancelReview();
                e.Handled = true;
            }
            return;
        }
        var command = CommandModifiers;
        // Tab switching uses Ctrl on macOS as well, where Cmd+Tab belongs to the system.
        if (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift))
        {
            _shell.Step(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            TabStrip.FocusActiveTab();
        }
        else if (e.Key == Key.W && e.KeyModifiers == command) CloseActiveTab();
        else if (e.Key == Key.OemComma && e.KeyModifiers == command) _shell.OpenSettings();
        else if (e.Key == Key.K && e.KeyModifiers == command) TitleBar.OpenJump();
        else if (e.Key == Key.F5 && e.KeyModifiers == KeyModifiers.None) Refresh();
        else return;
        e.Handled = true;
    }
}
