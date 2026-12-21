using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.Desktop;

public partial class MainWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _operation;
    private IRepositoryReader? _reader;
    private Repository? _current;
    private HistoryViewModel? _history;
    private Commit? _comparisonBase;
    private string? _detailsBaseId;
    private readonly WorkingChangesViewModel _changes = new();
    private readonly SidebarViewModel _sidebar = new();
    private string? _lastRefresh;
    private bool _narrow;
    private bool _syncingNav;
    private IWorkspaceStore? _store;
    private WorkspaceState _saved = new();

    public MainWindow()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            Classes.Set("compact", e.NewSize.Height < 520);
            // Narrow windows give the diff more room by starting the side panes smaller.
            var narrow = e.NewSize.Width < 900;
            if (narrow != _narrow)
            {
                _narrow = narrow;
                Workspace.ColumnDefinitions[0].Width = new GridLength(narrow ? 200 : 260);
                LocalView.ColumnDefinitions[0].Width = new GridLength(narrow ? 250 : 320);
            }
        };
        HistoryView.SizeChanged += (_, _) => UpdateReviewLayout();
        ChangePanel.DataContext = _changes;
        SidebarPanel.DataContext = _sidebar;
        Opened += DetectGit;
        Closed += (_, _) => _lifetime.Cancel();
    }

    internal MainWindow(IRepositoryReader? reader = null, IWorkspaceStore? store = null) : this()
    {
        if (store != null)
        {
            _saved = store.Load();
            ThemePicker.SelectedIndex = (int)_saved.Theme;
            _store = store; // Set last, so restoring the theme does not save it again.
        }
        if (reader == null) return;
        _reader = reader;
        Open.IsEnabled = true;
        Message.Text = "Ready";
    }

    private async void ThemeChanged(object? sender, SelectionChangedEventArgs e)
    {
        var theme = (ThemePreference)((ComboBox)sender!).SelectedIndex;
        RequestedThemeVariant = theme switch
        {
            ThemePreference.Light => ThemeVariant.Light,
            ThemePreference.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
        if (_store == null || theme == _saved.Theme) return;
        _saved = _saved with { Theme = theme };
        try
        {
            await _store.SaveAsync(_saved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message.Text = "Cannot save the theme. It applies until you close RepoLark.";
        }
    }

    private void ToggleTheme(object? sender, RoutedEventArgs e) => ThemePicker.SelectedIndex =
        (int)(ActualThemeVariant == ThemeVariant.Dark ? ThemePreference.Light : ThemePreference.Dark);

    private async void DetectGit(object? sender, EventArgs e)
    {
        if (_reader != null) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var path = await Task.Run(GitReader.Discover, timeout.Token);
            if (path == null) throw new FileNotFoundException();
            var git = new GitReader(path);
            VersionLabel.Text = $"Git {await git.VersionAsync(timeout.Token)}";
            _reader = git;
            Message.Text = "Ready";
            Open.IsEnabled = true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or OperationCanceledException)
        {
            Message.Text = "Cannot run Git. Check that Git is installed and on PATH, then restart RepoLark.";
        }
    }

    private async void Pick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "Choose the folder containing .git" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
        {
            ConfirmFolder(path);
        }
    }

    internal void ConfirmFolder(string path)
    {
        Candidate.Text = path;
        Welcome.IsVisible = Workspace.IsVisible = false;
        Trust.IsVisible = true;
    }

    private void Dismiss(object? sender, RoutedEventArgs e)
    {
        Trust.IsVisible = false;
        Welcome.IsVisible = _current is null;
        Workspace.IsVisible = _current != null;
    }

    private async void Approve(object? sender, RoutedEventArgs e)
    {
        Dismiss(sender, e);
        await LoadAsync(new Repository(Candidate.Text!));
    }

    private async void Reload(object? sender, RoutedEventArgs e) => await LoadAsync(_current!);

    private void Stop(object? sender, RoutedEventArgs e) => _operation?.Cancel();

    private void ShowHistory(bool visible)
    {
        ClearDiff();
        _detailsBaseId = null;
        ResetComparison();
        Details.IsVisible = false;
        History.SelectedIndex = -1;
        History.IsVisible = HistoryHeader.IsVisible = HistoryView.IsVisible = visible;
        LocalView.IsVisible = !visible;
        _syncingNav = true;
        Nav.SelectedIndex = visible ? 1 : 0;
        _syncingNav = false;
    }

    private void BackToHistory(object? sender, RoutedEventArgs e)
    {
        var index = History.SelectedIndex;
        ShowHistory(true);
        History.ScrollIntoView(index);
        History.Focus();
    }

    private void BeginComparison(object? sender, RoutedEventArgs e)
    {
        if (Details.DataContext is not Commit commit) return;
        BackToHistory(sender, e);
        _comparisonBase = commit;
        CompareHint.Text = $"Base {commit.ShortId} · Select a second commit";
        ToolTip.SetTip(CompareHint, $"{commit.Id}\n{commit.Subject}");
        ComparePrompt.IsVisible = true;
    }

    private void CancelComparison(object? sender, RoutedEventArgs e) => ResetComparison();

    private void ResetComparison()
    {
        _comparisonBase = null;
        ComparePrompt.IsVisible = false;
    }

    private void UpdateReviewLayout()
    {
        // Reserve 380 units for filters and at least 600 for the patch.
        var split = CommitDiff.IsVisible && HistoryView.Bounds.Width >= 980;
        Details.ColumnDefinitions[0].Width = split ? new GridLength(380) : GridLength.Star;
        Details.ColumnDefinitions[1].Width = split ? GridLength.Star : new GridLength(0);
        Grid.SetColumn(CommitDiff, split ? 1 : 0);
        CommitFilePanel.IsVisible = split || !CommitDiff.IsVisible;
        CommitDiff.CloseText = split ? "Close diff" : "← Files";
    }

    private void ClearDiff()
    {
        CommitDiff.IsVisible = false;
        UpdateReviewLayout();
        CommitDiff.Clear();
        CommitFiles.SelectedIndex = -1;
    }

    private void CloseDiff(object? sender, EventArgs e)
    {
        ClearDiff();
        CommitFiles.Focus();
    }

    private void ShowWorkingDiff(bool visible)
    {
        WorkingDiff.IsVisible = visible;
        WorkingEmpty.IsVisible = !visible;
    }

    private async void SelectChange(object? sender, SelectionChangedEventArgs e)
    {
        var list = (ListBox)sender!;
        if (list.SelectedItem is not ChangeEntry entry)
        {
            if (Unstaged.SelectedItem == null && Staged.SelectedItem == null)
            {
                WorkingDiff.Clear();
                ShowWorkingDiff(false);
            }
            return;
        }
        // A file edited after staging appears in both lists. Only one side is open at a time.
        (list == Unstaged ? Staged : Unstaged).SelectedIndex = -1;
        if (_current != null) await LoadAsync(_current, change: entry);
    }

    private async void SelectFile(object? sender, SelectionChangedEventArgs e)
    {
        if (CommitFiles.SelectedItem is FileChange file && _current != null)
            await LoadAsync(_current, file: file);
        else if (CommitDiff.IsVisible)
            ClearDiff();
    }

    private async void SelectCommit(object? sender, SelectionChangedEventArgs e)
    {
        if (History.SelectedItem is GraphRow row && _current != null)
            await LoadAsync(_current, selected: row.Commit);
    }

    private async void ChangeView(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingNav || _current == null) return; // Also skips the initial selection during startup.
        var history = Nav.SelectedIndex == 1;
        if (history == HistoryView.IsVisible) return;
        ShowHistory(history);
        if (history && _history is { Rows.Count: 0, HasMore: true })
            await LoadAsync(_current, historyOnly: true);
    }

    private async void Older(object? sender, RoutedEventArgs e) => await LoadAsync(_current!, historyOnly: true);

    private void SetBusy(bool busy)
    {
        CommitFilePanel.IsEnabled = CommitDiff.IsEnabled = !busy;
        HistorySearch.IsEnabled = History.IsEnabled = Back.IsEnabled = CompareFrom.IsEnabled = !busy;
        Nav.IsEnabled = More.IsEnabled = Open.IsEnabled = Switch.IsEnabled = Refresh.IsEnabled = !busy;
        Cancel.IsVisible = busy;
    }

    internal async Task LoadAsync(Repository repository, bool historyOnly = false, Commit? selected = null,
        FileChange? file = null, ChangeEntry? change = null)
    {
        if (_operation != null || _reader == null) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = operation;
        SetBusy(true);
        var readingHistory = historyOnly;
        Message.Text = historyOnly ? "Reading history…" : $"Reading {repository.Name}…";
        try
        {
            if (change != null)
            {
                WorkingDiff.Begin(change.File.DisplayPath);
                ShowWorkingDiff(true);
                if (change.File.Untracked)
                {
                    WorkingDiff.ShowNotice("New file that Git is not tracking yet, so there is no diff to show.");
                    Message.Text = _lastRefresh;
                    return;
                }
                Message.Text = "Reading diff…";
                var patch = await _reader.WorkingDiffAsync(repository, change.File, change.Staged, operation.Token);
                var parsed = await Task.Run(() => ParsedDiff.Parse(patch, operation.Token), operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                // The selection can move or clear while Git runs.
                if (!ReferenceEquals(Unstaged.SelectedItem, change) && !ReferenceEquals(Staged.SelectedItem, change))
                    return;
                WorkingDiff.Show(parsed);
                Message.Text = _lastRefresh;
                return;
            }
            if (file != null && Details.DataContext is Commit target)
            {
                CommitDiff.Begin(file.DisplayPath);
                Message.Text = "Reading diff…";
                var patch = await _reader.CommitDiffAsync(repository, target, file, operation.Token, _detailsBaseId);
                var parsed = await Task.Run(() => ParsedDiff.Parse(patch, operation.Token), operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                CommitDiff.Show(parsed);
                CommitDiff.IsVisible = true;
                UpdateReviewLayout();
                CommitDiff.DiffLines.Focus();
                Message.Text = _lastRefresh;
                return;
            }
            if (selected != null)
            {
                Message.Text = "Reading changed files…";
                var from = _comparisonBase;
                var files = await _reader.CommitFilesAsync(repository, selected, operation.Token, from?.Id);
                operation.Token.ThrowIfCancellationRequested();
                Details.DataContext = selected;
                _detailsBaseId = from?.Id;
                CommitFilePanel.DataContext = ChangesViewModel.ForCommit(files);
                var count = files.Count switch { 0 => "No changes", 1 => "1 changed file", _ => $"{files.Count:N0} changed files" };
                ToolTip.SetTip(Comparison, from == null ? selected.ParentIds : $"From {from.Id}\n{from.Subject}\nTo {selected.Id}");
                Comparison.Text = from != null ? $"{count} · {from.ShortId} → {selected.ShortId}" : selected.Parents.Length switch
                {
                    0 => $"{count} · Root commit",
                    1 => $"{count} · Parent {selected.Parents[0][..8]}",
                    _ => $"{count} · Compared with first parent {selected.Parents[0][..8]}"
                };
                ResetComparison();
                History.IsVisible = HistoryHeader.IsVisible = false;
                Details.IsVisible = true;
                Message.Text = _lastRefresh;
                return;
            }
            if (historyOnly)
            {
                await _history!.LoadAsync(_reader, repository, operation.Token);
                Message.Text = _lastRefresh;
                return;
            }

            var status = await _reader.ReadAsync(repository, operation.Token);
            var refs = await _reader.RefsAsync(repository, operation.Token);
            var history = new HistoryViewModel(status.Head);
            if (_current == repository && status.Head != null && _history != null)
            {
                history.Query = _history.Query;
                history.Kind = _history.Kind;
            }
            var keepHistory = _current == repository && (History.IsVisible || Details.IsVisible);
            if (keepHistory)
            {
                readingHistory = true;
                await history.LoadAsync(_reader, repository, operation.Token);
            }
            operation.Token.ThrowIfCancellationRequested();
            _history = history;
            HistorySearch.DataContext = History.DataContext = HistoryHeader.DataContext = history;
            ShowHistory(keepHistory);
            // The open diff can be out of date after a refresh, so start again from the lists.
            Unstaged.SelectedIndex = Staged.SelectedIndex = -1;
            _changes.Update(status.Files, reset: _current != repository);
            _sidebar.Update(repository.RootPath, refs);
            _current = repository;
            Project.Text = repository.Name;
            Project.Tag = repository.RootPath;
            Branch.Text = status.Branch;
            Tracking.Text = status.Tracking;
            LocalCount.Text = status.Files.Count.ToString("N0");
            LocalBadge.IsVisible = status.Files.Count > 0;
            ToolTip.SetTip(LocalNav, status.Summary);
            WorkingHint.Text = status.Files.Count == 0 ? status.Summary : "Select a file to review its changes";
            Welcome.IsVisible = false;
            Workspace.IsVisible = true;
            _lastRefresh = $"Last refresh {DateTime.Now:T}";
            Message.Text = _lastRefresh;
        }
        catch (OperationCanceledException)
        {
            Message.Text = _lastRefresh == null ? "Opening canceled." : $"Canceled. {_lastRefresh}";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException)
        {
            var error = ex switch
            {
                DirectoryNotFoundException => "Cannot find .git. Choose the repository root folder.",
                FileNotFoundException => "Cannot find Git. Check PATH and restart RepoLark.",
                InvalidDataException when file != null || change != null => "Cannot show this diff. Check it in Git. Preview limit is 2 MiB.",
                _ when file != null || change != null => "Cannot read diff. Select the file to retry.",
                _ when selected != null => "Cannot read changed files. Select the commit to retry.",
                _ when readingHistory => "Cannot read history. Refresh to reload the latest commits.",
                InvalidDataException => "Cannot show the full status. Run git status in the repository.",
                _ => "Cannot read status. Check folder access and ownership."
            };
            Message.Text = _lastRefresh == null ? error : $"{error} {_lastRefresh}";
        }
        finally
        {
            _operation = null;
            if (file != null && CommitDiff.DiffLines.ItemsSource == null) ClearDiff();
            if (change != null && !WorkingDiff.HasContent)
            {
                Unstaged.SelectedIndex = Staged.SelectedIndex = -1;
                WorkingDiff.Clear();
                ShowWorkingDiff(false);
            }
            if (selected != null && !Details.IsVisible) History.SelectedIndex = -1;
            SetBusy(false);
        }
    }
}
