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
    private int[] _hunks = [];
    private readonly ChangesViewModel _changes = new();
    private string? _lastRefresh;

    public MainWindow()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            Classes.Set("compact", e.NewSize.Height < 520);
            Classes.Set("narrow", e.NewSize.Width < 700);
            UpdateReviewLayout();
        };
        ChangePanel.DataContext = _changes;
        Opened += DetectGit;
        Closed += (_, _) => _lifetime.Cancel();
    }

    internal MainWindow(IRepositoryReader reader) : this()
    {
        _reader = reader;
        Open.IsEnabled = true;
        Message.Text = "Ready";
    }

    private void ThemeChanged(object? sender, SelectionChangedEventArgs e)
    {
        RequestedThemeVariant = ((ComboBox)sender!).SelectedIndex switch
        {
            1 => ThemeVariant.Light,
            2 => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
    }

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
        History.IsVisible = HistoryHeader.IsVisible = visible;
        ChangePanel.IsVisible = Summary.IsVisible = !visible;
        ToggleView.Content = visible ? "Changes" : "History";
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
        // Reserve 420 units for filters and at least 730 for the patch.
        var split = DiffPanel.IsVisible && Bounds.Width >= 1200;
        Details.ColumnDefinitions[0].Width = split ? new GridLength(420) : GridLength.Star;
        Details.ColumnDefinitions[1].Width = split ? GridLength.Star : new GridLength(0);
        Grid.SetColumn(DiffPanel, split ? 1 : 0);
        CommitFilePanel.IsVisible = split || !DiffPanel.IsVisible;
        BackToFiles.Content = split ? "Close diff" : "← Files";
    }

    private void ClearDiff()
    {
        DiffPanel.IsVisible = false;
        UpdateReviewLayout();
        _hunks = [];
        DiffLines.ItemsSource = null;
        CommitFiles.SelectedIndex = -1;
    }

    // The selected line belongs to the last hunk starting at or before it.
    private int CurrentHunk()
    {
        var index = Array.BinarySearch(_hunks, DiffLines.SelectedIndex);
        return index >= 0 ? index : ~index - 1;
    }

    private void DiffSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateHunks();

    private void UpdateHunks()
    {
        HunkNavigation.IsVisible = _hunks.Length > 0;
        var current = CurrentHunk();
        PreviousHunk.IsEnabled = current > 0;
        NextHunk.IsEnabled = current + 1 < _hunks.Length;
        HunkPosition.Text = current >= 0 ? $"Hunk {current + 1} of {_hunks.Length}"
            : _hunks.Length == 1 ? "1 hunk" : $"{_hunks.Length} hunks";
    }

    private void JumpToHunk(object? sender, RoutedEventArgs e)
    {
        var target = CurrentHunk() + (sender == NextHunk ? 1 : -1);
        if (target < 0 || target >= _hunks.Length) return;
        var row = _hunks[target];
        DiffLines.SelectedIndex = row;
        DiffLines.ScrollIntoView(Math.Min(row + 4, DiffLines.ItemCount - 1));
        DiffLines.ScrollIntoView(row);
    }

    private void CloseDiff(object? sender, RoutedEventArgs e)
    {
        ClearDiff();
        CommitFiles.Focus();
    }

    private async void SelectFile(object? sender, SelectionChangedEventArgs e)
    {
        if (CommitFiles.SelectedItem is FileChange file && _current != null)
            await LoadAsync(_current, file: file);
        else if (DiffPanel.IsVisible)
            ClearDiff();
    }

    private async void SelectCommit(object? sender, SelectionChangedEventArgs e)
    {
        if (History.SelectedItem is GraphRow row && _current != null)
            await LoadAsync(_current, selected: row.Commit);
    }

    private async void ChangeView(object? sender, RoutedEventArgs e)
    {
        ShowHistory(ChangePanel.IsVisible);
        if (History.IsVisible && _history is { Rows.Count: 0, HasMore: true })
            await LoadAsync(_current!, historyOnly: true);
    }

    private async void Older(object? sender, RoutedEventArgs e) => await LoadAsync(_current!, historyOnly: true);

    internal async Task LoadAsync(Repository repository, bool historyOnly = false, Commit? selected = null,
        FileChange? file = null)
    {
        if (_operation != null || _reader == null) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = operation;
        CommitFilePanel.IsEnabled = BackToFiles.IsEnabled = false;
        HistorySearch.IsEnabled = History.IsEnabled = Back.IsEnabled = CompareFrom.IsEnabled = false;
        ToggleView.IsEnabled = More.IsEnabled = Open.IsEnabled = Switch.IsEnabled = Refresh.IsEnabled = false;
        Cancel.IsVisible = true;
        var readingHistory = historyOnly;
        Message.Text = historyOnly ? "Reading history…" : $"Reading {repository.Name}…";
        try
        {
            if (file != null && Details.DataContext is Commit target)
            {
                DiffLines.ItemsSource = null;
                HunkNavigation.IsVisible = false;
                DiffPath.Text = file.DisplayPath;
                ToolTip.SetTip(DiffPath, file.DisplayPath);
                Message.Text = "Reading diff…";
                var patch = await _reader.CommitDiffAsync(repository, target, file, operation.Token, _detailsBaseId);
                var (lines, hunks, added, removed) = await Task.Run(() =>
                {
                    var parsed = DiffLine.Parse(patch, operation.Token);
                    var headers = new List<int>();
                    int additions = 0, deletions = 0;
                    foreach (var (index, line) in parsed.Index())
                    {
                        if (line.IsHunkHeader) headers.Add(index);
                        else if (line.Added) additions++;
                        else if (line.Removed) deletions++;
                    }
                    return (parsed, headers.ToArray(), additions, deletions);
                }, operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                _hunks = hunks;
                AddedCount.Text = $"+{added}";
                RemovedCount.Text = $"−{removed}";
                DiffLines.ItemsSource = lines;
                UpdateHunks();
                DiffPanel.IsVisible = true;
                UpdateReviewLayout();
                DiffLines.ScrollIntoView(0);
                DiffLines.Focus();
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
            _changes.Update(status.Files, reset: _current != repository);
            _current = repository;
            Project.Text = repository.Name;
            Location.Text = repository.RootPath;
            ToolTip.SetTip(Location, repository.RootPath);
            Branch.Text = status.Branch;
            Tracking.Text = status.Tracking;
            Summary.Text = status.Summary;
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
                InvalidDataException when file != null => "Cannot show this diff. Check it in Git. Preview limit is 2 MiB.",
                _ when file != null => "Cannot read diff. Select the file to retry.",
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
            CommitFilePanel.IsEnabled = BackToFiles.IsEnabled = true;
            if (file != null && DiffLines.ItemsSource == null) ClearDiff();
            HistorySearch.IsEnabled = History.IsEnabled = Back.IsEnabled = CompareFrom.IsEnabled = true;
            if (selected != null && !Details.IsVisible) History.SelectedIndex = -1;
            Cancel.IsVisible = false;
            ToggleView.IsEnabled = More.IsEnabled = Open.IsEnabled = Switch.IsEnabled = Refresh.IsEnabled = true;
        }
    }
}
