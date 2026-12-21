using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Everything for one repository. Owns its reads, so each open repository can load and cancel on its own.
public partial class WorkspaceView : UserControl
{
    // The order of the switcher.
    private enum View { Changes, History, Branches, Stashes }

    private readonly CancellationTokenSource _lifetime = new();
    private readonly RefsViewModel _refs = new();
    private CancellationTokenSource? _operation;
    private HistoryViewModel? _history;
    private string? _lastRefresh;
    private Repository? _requested;
    private bool _syncingNav;

    public WorkspaceView()
    {
        InitializeComponent();
        Branches.DataContext = Stashes.DataContext = _refs;
        // The header note takes its height from the view below, so it shows three to eight lines of Git's message.
        SizeChanged += (_, _) => Problem.DetailHeight = Math.Clamp(Bounds.Height - 520, 51, 136);
        LocalView.FileSelected += async entry =>
        {
            if (Repository != null) await LoadAsync(Repository, change: entry);
        };
        HistoryView.CommitSelected += async commit =>
        {
            if (Repository != null) await LoadAsync(Repository, selected: commit);
        };
        HistoryView.MoreRequested += async () => await LoadAsync(Repository!, historyOnly: true);
        LocalView.TreeChanged += tree => FilesAsTreeChanged?.Invoke(tree);
        HistoryView.Details.TreeChanged += tree => FilesAsTreeChanged?.Invoke(tree);
        HistoryView.Details.FileSelected += async file =>
        {
            if (Repository != null) await LoadAsync(Repository, file: file);
        };
    }

    internal IRepositoryReader? Reader { get; set; }
    internal Repository? Repository { get; private set; }
    internal bool IsBusy { get; private set; }
    internal string? Message { get; private set; }

    // Raised when Message or IsBusy changes.
    internal event Action? StatusChanged;
    internal event Action<RepositoryStatus>? RepositoryOpened;
    // Raised when the user switches a file list between flat and tree.
    internal event Action<bool>? FilesAsTreeChanged;

    // Applies to the working changes and to commit details alike.
    internal void ListFilesAsTree(bool tree) => LocalView.Model.AsTree = HistoryView.Details.AsTree = tree;

    internal void Cancel() => _operation?.Cancel();

    // What quick jump can search without reading anything.
    internal RepositoryRefs? Refs => Repository == null ? null : _refs.All;
    internal IReadOnlyList<HistoryRow> LoadedCommits => IsBusy || _history == null ? [] : _history.Rows;

    internal void ShowBranch(string name)
    {
        _refs.Query = name;
        Show(View.Branches);
    }

    // Selecting the row opens the commit, the same as a click in the table.
    internal void ShowCommit(HistoryRow row)
    {
        if (IsBusy || _history == null) return;
        _history.ClearCommand.Execute(null); // A search or filter could hide the row.
        Show(View.History);
        HistoryView.History.ScrollIntoView(row);
        HistoryView.History.SelectedItem = row;
    }

    internal void Close() => _lifetime.Cancel();

    private void Report(string? message)
    {
        Message = message;
        PendingText.Text = message;
        StatusChanged?.Invoke();
    }

    internal async void Reload()
    {
        if (Repository != null) await LoadAsync(Repository);
    }

    private void Reload(object? sender, RoutedEventArgs e) => Reload();

    private async void TryAgain(object? sender, RoutedEventArgs e) => await LoadAsync(_requested!);

    private void ShowBranches(object? sender, RoutedEventArgs e) => Nav.SelectedIndex = (int)View.Branches;

    private void Show(View view)
    {
        HistoryView.ShowList(view == View.History);
        LocalView.IsVisible = view == View.Changes;
        Branches.IsVisible = view == View.Branches;
        Stashes.IsVisible = view == View.Stashes;
        _syncingNav = true;
        Nav.SelectedIndex = (int)view;
        _syncingNav = false;
    }

    private async void ChangeView(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingNav || Repository == null) return; // Also skips the initial selection during startup.
        var view = (View)Nav.SelectedIndex;
        Show(view);
        if (view == View.History && _history is { Rows.Count: 0, HasMore: true })
            await LoadAsync(Repository, historyOnly: true);
    }

    private void SetBusy(bool busy)
    {
        HistoryView.SetBusy(busy);
        Nav.IsEnabled = BranchPicker.IsEnabled = Refresh.IsEnabled = !busy;
        IsBusy = busy;
        StatusChanged?.Invoke();
    }

    internal async Task LoadAsync(Repository repository, bool historyOnly = false, Commit? selected = null,
        FileChange? file = null, ChangeEntry? change = null)
    {
        if (_operation != null || Reader == null) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = operation;
        _requested = repository;
        PendingName.Text = repository.Name;
        Retry.IsVisible = false;
        SetBusy(true);
        var readingHistory = historyOnly;
        var details = HistoryView.Details;
        // Where an error from this read shows. A full reload has no single area, so it clears them all.
        var area = change != null ? LocalView.Problem : file != null ? details.Problem
            : selected != null || historyOnly ? HistoryView.Problem : null;
        if (area != null) area.Text = null;
        else Problem.Text = PendingProblem.Text = LocalView.Problem.Text = HistoryView.Problem.Text = details.Problem.Text = null;
        Report(historyOnly ? "Reading history…" : $"Reading {repository.Name}…");
        try
        {
            if (change != null)
            {
                LocalView.WorkingDiff.Begin(change.File.DisplayPath, change.Staged);
                LocalView.ShowDiff(true);
                Report("Reading diff…");
                var patch = await Reader.WorkingDiffAsync(repository, change.File, change.Staged, operation.Token);
                var parsed = await Task.Run(() => ParsedDiff.Parse(patch, operation.Token), operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                // The selection can move or clear while Git runs.
                if (!LocalView.IsSelected(change)) return;
                LocalView.WorkingDiff.Show(parsed);
                Report(_lastRefresh);
                return;
            }
            if (file != null && details.DataContext is Commit target)
            {
                details.CommitDiff.Begin(file.DisplayPath);
                Report("Reading diff…");
                var patch = await Reader.CommitDiffAsync(repository, target, file, operation.Token, details.BaseId);
                var parsed = await Task.Run(() => ParsedDiff.Parse(patch, operation.Token), operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                details.ShowDiff(parsed);
                Report(_lastRefresh);
                return;
            }
            if (selected != null)
            {
                Report("Reading changed files…");
                var files = await Reader.CommitFilesAsync(repository, selected, operation.Token, HistoryView.ComparisonBase?.Id);
                operation.Token.ThrowIfCancellationRequested();
                HistoryView.ShowCommit(selected, files);
                Report(_lastRefresh);
                return;
            }
            if (historyOnly)
            {
                await _history!.LoadAsync(Reader, repository, operation.Token);
                Report(_lastRefresh);
                return;
            }

            var status = await Reader.ReadAsync(repository, operation.Token);
            var refs = await Reader.RefsAsync(repository, operation.Token);
            var history = new HistoryViewModel(status.Head, refs.CurrentBranch);
            if (Repository == repository && status.Head != null && _history != null)
            {
                history.Query = _history.Query;
                history.Kind = _history.Kind;
            }
            var keepHistory = Repository == repository && HistoryView.IsVisible;
            if (keepHistory)
            {
                readingHistory = true;
                await history.LoadAsync(Reader, repository, operation.Token);
            }
            operation.Token.ThrowIfCancellationRequested();
            _history = history;
            HistoryView.SetModel(history);
            Show(Repository == repository ? (View)Nav.SelectedIndex : View.Changes);
            // The open diff can be out of date after a refresh, so start again from the lists.
            LocalView.ClearSelection();
            LocalView.Model.Update(status.Files, refs.CurrentBranch, reset: Repository != repository);
            _refs.Update(repository.RootPath, refs);
            Repository = repository;
            Project.Text = repository.Name;
            RepositoryPath.Text = repository.RootPath;
            Branch.Text = status.Branch;
            Tracking.Text = status.Tracking;
            LocalCount.Text = status.Files.Count.ToString("N0");
            LocalBadge.IsVisible = status.Files.Count > 0;
            ToolTip.SetTip(LocalNav, status.Summary);
            LocalView.WorkingHint.Text = status.Files.Count == 0
                ? "No local changes. Your working tree matches the last commit." : "Select a file to review its changes.";
            PullText.Text = status.Behind > 0 ? $"Pull ↓{status.Behind}" : "Pull";
            PushText.Text = status.Ahead > 0 ? $"Push ↑{status.Ahead}" : "Push";
            Push.Classes.Set("primary", status.Ahead > 0);
            Pending.IsVisible = false;
            Body.IsVisible = true;
            RepositoryOpened?.Invoke(status);
            _lastRefresh = $"Last refresh {DateTime.Now:T}";
            Report(_lastRefresh);
        }
        catch (OperationCanceledException)
        {
            Report(_lastRefresh == null ? "Opening canceled." : $"Canceled. {_lastRefresh}");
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
            // The status bar keeps saying how old the data on screen is. The error goes where the read failed.
            Report(_lastRefresh);
            var note = Repository == null ? PendingProblem : area ?? (readingHistory ? HistoryView.Problem : Problem);
            note.Text = error;
            note.Detail = (ex as GitException)?.Detail;
        }
        finally
        {
            _operation = null;
            Retry.IsVisible = Repository == null;
            if (file != null && details.CommitDiff.DiffLines.ItemsSource == null) details.ClearDiff();
            if (change != null && !LocalView.WorkingDiff.HasContent)
            {
                LocalView.ClearSelection();
                LocalView.CloseDiff();
            }
            if (selected != null && !details.IsVisible) HistoryView.History.SelectedIndex = -1;
            SetBusy(false);
        }
    }
}
