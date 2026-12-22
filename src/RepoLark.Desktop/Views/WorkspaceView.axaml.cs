using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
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
    // Completes when the latest read does.
    private Task _reading = Task.CompletedTask;
    private HistoryViewModel? _history;
    private string? _lastRefresh;
    private Repository? _requested;
    private IRepositoryWriter? _writer;
    // What the lists show, which a commit is checked against.
    private RepositoryStatus? _status;
    private string? _currentBranch;
    private bool _syncingNav;

    public WorkspaceView()
    {
        InitializeComponent();
        Branches.DataContext = Stashes.DataContext = _refs;
        // The header note takes its height from the view below, so it shows three to eight lines of Git's message.
        SizeChanged += (_, _) => Problem.DetailHeight = Math.Clamp(Bounds.Height - 520, 51, 136);
        LocalView.StageRequested += async (files, unstage) => await MoveAsync(files, unstage);
        LocalView.HunkRequested += async (file, hunk, unstage) => await MoveHunkAsync(file, hunk, unstage);
        LocalView.DiscardRequested += async (file, hunk, staged) => await DiscardAsync(file, hunk, staged);
        LocalView.CommitRequested += async () => await CommitAsync();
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
        LocalView.WorkingDiff.WrapToggled += wrap => WrapChanged?.Invoke(wrap);
        HistoryView.Details.CommitDiff.WrapToggled += wrap => WrapChanged?.Invoke(wrap);
        HistoryView.Details.FileSelected += async file =>
        {
            if (Repository != null) await LoadAsync(Repository, file: file);
        };
    }

    internal IRepositoryReader? Reader { get; set; }

    // Without one, the lists are read only.
    internal IRepositoryWriter? Writer
    {
        get => _writer;
        set
        {
            _writer = value;
            LocalView.Model.CanWrite = value != null;
        }
    }
    internal Repository? Repository { get; private set; }
    internal bool IsBusy { get; private set; }
    internal string? Message { get; private set; }

    // Raised when Message or IsBusy changes.
    internal event Action? StatusChanged;
    internal event Action<RepositoryStatus>? RepositoryOpened;
    // Raised when the user switches a file list between flat and tree.
    internal event Action<bool>? FilesAsTreeChanged;
    // Raised when the user turns line wrapping on or off above a diff.
    internal event Action<bool>? WrapChanged;

    private bool _ignoreSpacing;

    // Whether diffs leave out changes that only affect spacing. An open diff is read again.
    internal bool IgnoreSpacing
    {
        get => _ignoreSpacing;
        set
        {
            if (_ignoreSpacing == value) return;
            _ignoreSpacing = value;
            var open = LocalView.Open;
            LocalView.ClearSelection();
            HistoryView.Details.ClearDiff();
            Reopen(open);
        }
    }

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

    internal void Close()
    {
        _watcher?.Dispose();
        _lifetime.Cancel();
    }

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
        if (!busy) LocalView.Model.Busy = false;
        HistoryView.SetBusy(busy);
        Nav.IsEnabled = BranchPicker.IsEnabled = Refresh.IsEnabled = !busy;
        Fetch.IsEnabled = !busy && Sync() != null;
        SyncButton.IsEnabled = !busy && Sync() != null && _step?.Enabled == true;
        IsBusy = busy;
        StatusChanged?.Invoke();
    }

    internal async Task LoadAsync(Repository repository, bool historyOnly = false, Commit? selected = null,
        FileChange? file = null, ChangeEntry? change = null)
    {
        if (_operation != null || Reader == null) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = operation;
        var finished = new TaskCompletionSource();
        _reading = finished.Task;
        _requested = repository;
        PendingName.Text = repository.Name;
        Retry.IsVisible = false;
        SetBusy(true);
        // Reading one file or page leaves the write buttons alone, so they do not blink on every click.
        LocalView.Model.Busy = change == null && file == null && selected == null && !historyOnly;
        var readingHistory = historyOnly;
        var details = HistoryView.Details;
        // Where an error from this read shows. A full reload has no single area, so it clears them all.
        var area = change != null ? LocalView.Problem : file != null ? details.Problem
            : selected != null || historyOnly ? HistoryView.Problem : null;
        if (area != null) area.Text = null;
        else
        {
            Problem.Text = PendingProblem.Text = LocalView.Problem.Text = LocalView.CommitProblem.Text = null;
            HistoryView.Problem.Text = details.Problem.Text = null;
        }
        Report(historyOnly ? "Reading history…" : $"Reading {repository.Name}…");
        try
        {
            if (change != null)
            {
                LocalView.BeginDiff(change);
                Report("Reading diff…");
                // One file, both sides: what is staged, then what is not.
                var changed = change.File;
                var spacing = IgnoreSpacing;
                var staged = changed.Staged
                    ? await Reader.WorkingDiffAsync(repository, changed, true, operation.Token, spacing) : null;
                var unstaged = changed.Unstaged || changed.Untracked || changed.Conflict
                    ? await Reader.WorkingDiffAsync(repository, changed, false, operation.Token, spacing) : null;
                var parsed = await Task.Run(() => ParsedDiff.Working(staged, unstaged, spacing, operation.Token), operation.Token);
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
                var patch = await Reader.CommitDiffAsync(repository, target, file, operation.Token, details.BaseId,
                    IgnoreSpacing);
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

            var began = DateTime.UtcNow;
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
            _readAt = began;
            HistoryView.SetModel(history);
            Show(Repository == repository ? (View)Nav.SelectedIndex : View.Changes);
            _refs.Update(repository.RootPath, refs);
            var reset = Repository != repository;
            Repository = repository;
            if (reset)
            {
                Watch(repository);
                HideBar();
            }
            _currentBranch = refs.CurrentBranch;
            Project.Text = repository.Name;
            RepositoryPath.Text = Item?.ShortPath ?? repository.RootPath;
            ShowFiles(status, reset);
            Pending.IsVisible = false;
            Body.IsVisible = true;
            ShowFetched();
            _lastRefresh = $"Last refresh {DateTime.Now:T}";
            Report(_lastRefresh);
        }
        catch (OperationCanceledException)
        {
            Report(_lastRefresh == null ? "Opening canceled." : $"Canceled. {_lastRefresh}");
        }
        catch (Exception ex) when (IsFailure(ex))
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
            // A file too large to preview can still be staged, so its diff pane stays.
            if (change != null && ex is InvalidDataException && LocalView.IsSelected(change))
            {
                LocalView.WorkingDiff.ShowNotice(error);
                return;
            }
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
            finished.SetResult();
            if (_stale) Dispatcher.UIThread.Post(CatchUp, DispatcherPriority.Background);
        }
    }

    private static bool IsFailure(Exception ex) =>
        ex is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException;

    // Everything that follows from the status. The open diff can be out of date by now, so it closes.
    private void ShowFiles(RepositoryStatus status, bool reset = false)
    {
        _status = status;
        LocalView.ClearSelection();
        LocalView.Model.Update(status.Files, _currentBranch, reset, detached: _currentBranch == null && status.Head != null);
        Branch.Text = status.Branch;
        Tracking.Text = status.Tracking;
        LocalCount.Text = status.Files.Count.ToString("N0");
        LocalBadge.IsVisible = status.Files.Count > 0;
        ToolTip.SetTip(LocalNav, status.Summary);
        LocalView.WorkingHint.Text = status.Files.Count == 0
            ? "No local changes. Your working tree matches the last commit." : "Select a file to review its changes.";
        ShowSync(status);
        RepositoryOpened?.Invoke(status);
    }

    // Waits for a diff that is still being read, so that a click on Stage or Commit is not lost.
    private async Task<bool> ReadyToWriteAsync()
    {
        if (LocalView.Model.Busy || Writer == null || Repository == null) return false;
        LocalView.Model.Busy = true;
        await _reading;
        if (_operation == null && !_lifetime.IsCancellationRequested) return true;
        LocalView.Model.Busy = false;
        return false;
    }

    // A write is not tied to the tab's lifetime. Closing the tab must not stop Git halfway; only Cancel does.
    private CancellationTokenSource BeginWrite(string progress)
    {
        var operation = new CancellationTokenSource();
        _operation = operation;
        SetBusy(true);
        LocalView.Model.Busy = true;
        Problem.Text = LocalView.Problem.Text = LocalView.CommitProblem.Text = null;
        Report(progress);
        return operation;
    }

    private void EndWrite()
    {
        _operation = null;
        SetBusy(false);
        if (_stale) Dispatcher.UIThread.Post(CatchUp, DispatcherPriority.Background);
    }

    // Stages or unstages whole files.
    private async Task MoveAsync(IReadOnlyList<FileChange> files, bool unstage)
    {
        if (files.Count == 0) return;
        await ChangeAsync(unstage ? "Unstaging…" : "Staging…",
            token => unstage ? Writer!.UnstageAsync(Repository!, files, token) : Writer!.StageAsync(Repository!, files, token),
            unstage ? "Cannot unstage. Check the files, then try again." : "Cannot stage. Check the files, then try again.",
            unstage ? "Nothing was unstaged." : "Nothing was staged.");
    }

    // Stages or unstages one hunk, and stays where the reader was in the diff.
    private async Task MoveHunkAsync(FileChange file, DiffHunk hunk, bool unstage)
    {
        var offset = LocalView.WorkingDiff.Offset;
        await ChangeAsync(unstage ? "Unstaging…" : "Staging…",
            token => unstage ? Writer!.UnstageHunkAsync(Repository!, file, hunk, token)
                : Writer!.StageHunkAsync(Repository!, file, hunk, token),
            unstage ? "Cannot unstage. Check the files, then try again." : "Cannot stage. Check the files, then try again.",
            unstage ? "Nothing was unstaged." : "Nothing was staged.");
        await KeepPlaceAsync(file, offset);
    }

    private async Task KeepPlaceAsync(FileChange file, Vector offset)
    {
        await _reading;
        if (LocalView.Open?.File.Path == file.Path) LocalView.WorkingDiff.Offset = offset;
    }

    // Changes the working tree or the index once, then reads the status, since a failed or canceled command can still
    // have changed them. Returns whether it worked.
    private async Task<bool> ChangeAsync(string progress, Func<CancellationToken, Task> write, string failed,
        string nothing)
    {
        var open = LocalView.Open;
        if (!await ReadyToWriteAsync()) return false;
        using var operation = BeginWrite(progress);
        var repository = Repository!;
        Exception? failure = null;
        var done = false;
        RepositoryStatus? status = null;
        try
        {
            await write(operation.Token);
            done = true;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            failure = ex;
        }

        try
        {
            status = await Reader!.ReadAsync(repository, _lifetime.Token);
            Report(_lastRefresh);
        }
        catch (OperationCanceledException)
        {
            Report(_lastRefresh);
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            Report(_lastRefresh);
            Problem.Text = "Cannot read status. Refresh to try again.";
            Problem.Detail = (ex as GitException)?.Detail;
        }

        // Something else moved the repository, so the branches and history are out of date too.
        var moved = status != null && (status.Head != _status!.Head || status.Branch != _status.Branch);
        if (status != null && !moved) ShowFiles(status);
        EndWrite();
        if (moved) await LoadAsync(repository);
        if (failure != null)
            ShowCommitProblem(failure is StaleDiffException
                ? $"The file changed since its diff was read. {nothing}" : failed, failure);
        Reopen(open);
        return done;
    }

    private async Task CommitAsync()
    {
        if (!LocalView.Model.CanCommit) return;
        var open = LocalView.Open;
        var message = LocalView.Model.Message;
        var shown = _status;
        if (!await ReadyToWriteAsync()) return;
        using var operation = BeginWrite("Committing…");
        var repository = Repository!;
        Exception? failure = null;
        var stale = false;
        var committed = false;
        string? before = null;
        try
        {
            // Commit only what is on screen. Another program can change the index at any time.
            var current = await Reader!.ReadAsync(repository, operation.Token);
            stale = !shown!.SameStagedAs(current);
            if (!stale)
            {
                before = current.Head ?? "";
                await Writer!.CommitAsync(repository, message, operation.Token);
                committed = true;
                LocalView.Model.ClearDraft();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            failure = ex;
        }

        EndWrite();
        await LoadAsync(repository);
        // A commit canceled or failed late can still have been made.
        var after = _status?.Head;
        var moved = before != null && after != null && after != before;
        if (moved && !committed)
        {
            committed = true;
            LocalView.Model.ClearDraft();
        }

        if (committed)
        {
            if (moved) Report($"Committed {after![..7]}. {_lastRefresh}");
        }
        else if (stale)
            LocalView.CommitProblem.Text = "The staged files changed outside RepoLark. Review them, then commit again.";
        else if (failure != null) ShowCommitProblem("Cannot commit. Your message is kept.", failure);
        else Report($"Commit canceled. {_lastRefresh}");
        if (!committed) Reopen(open);
    }

    private void ShowCommitProblem(string text, Exception failure)
    {
        LocalView.CommitProblem.Text = text;
        LocalView.CommitProblem.Detail = (failure as GitException)?.Detail;
    }

    // Opens the file that was being read.
    private void Reopen(ChangeEntry? open)
    {
        if (open == null) return;
        if (LocalView.Find(open.File) is { } entry) LocalView.Select(entry);
    }
}
