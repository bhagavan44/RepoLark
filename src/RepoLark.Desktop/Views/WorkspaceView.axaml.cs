using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// Everything for one repository. Owns its reads, so each open repository can load and cancel on its own.
public partial class WorkspaceView : UserControl
{
    // The order of the switcher.
    private enum View { Changes, History, Branches, Stashes, PullRequests, Remotes }

    private readonly CancellationTokenSource _lifetime = new();
    private readonly RefsViewModel _refs = new();
    private CancellationTokenSource? _operation;
    private bool _writing;
    private long _revision;
    internal AppState? State { get; set; }
    internal Action? WriteFinished { get; set; }

    private async Task<IDisposable?> EnterWriteAsync(CancellationToken token)
    {
        if (State == null || Item == null) return null;
        var state = State;
        var item = Item;
        return await state.Operations.WriteAsync(item, () => state.IsTrusted(item), _lifetime.Token, token);
    }

    private async Task<IDisposable?> EnterReadAsync(CancellationToken token) =>
        State == null ? null : await State.Operations.ReadAsync(Item, token);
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
        RemoteList.DataContext = Branches.DataContext = Stashes.DataContext = _refs;
        // The header note takes its height from the view below, so it shows three to eight lines of Git's message.
        SizeChanged += (_, _) => Problem.DetailHeight = Math.Clamp(Bounds.Height - 520, 51, 136);
        SizeChanged += (_, _) => Refused.Fit(Bounds.Height);
        Branches.SwitchRequested += async name => await SwitchAsync(name);
        Branches.CleanupRequested += async () => await DeleteMergedAsync();
        WireConflicts();
        WireRefusal();
        WireRefs();
        WireRecover();
        WireNewBranch();
        WireMerge();
        WireAmend();
        WireReset();
        WireEdit();
        WirePullReview();
        WirePushReview();
        WireRemoteForm();
        WireStashes();
        WireWorktrees();
        WireSubmodules();
        WirePullRequests();
        WireContents();
        LocalView.SuggestBranch = SuggestBranch;
        LocalView.NewBranchRequested += async name => await MoveChangesAsync(name);
        LocalView.StageRequested += async (files, unstage) => await MoveAsync(files, unstage);
        LocalView.HunkRequested += async (file, hunk, unstage) => await MoveHunkAsync(file, hunk, unstage);
        LocalView.DiscardRequested += async (file, hunk, staged) => await DiscardAsync(file, hunk, staged);
        LocalView.DiscardUnstagedRequested += async file => await DiscardAsync(file, null, false, unstagedOnly: true);
        LocalView.CommitRequested += async push => await CommitAsync(push);
        LocalView.FileSelected += async entry =>
        {
            if (Repository != null) await LoadAsync(Repository, change: entry);
        };
        HistoryView.CommitSelected += async commit =>
        {
            if (Repository != null) await LoadAsync(Repository, selected: commit);
        };
        WireSearch();
        HistoryView.MoreRequested += async () => await LoadAsync(Repository!, historyOnly: true);
        LocalView.TreeChanged += tree => FilesAsTreeChanged?.Invoke(tree);
        HistoryView.Details.TreeChanged += tree => FilesAsTreeChanged?.Invoke(tree);
        LocalView.WorkingDiff.WrapToggled += wrap => WrapChanged?.Invoke(wrap);
        LocalView.WorkingDiff.SplitToggled += split => SplitChanged?.Invoke(split);
        HistoryView.Details.CommitDiff.SplitToggled += split => SplitChanged?.Invoke(split);
        HistoryView.Details.CommitDiff.WrapToggled += wrap => WrapChanged?.Invoke(wrap);
        HistoryView.Details.CopyRequested += async commit => await CopyHashAsync(commit);
        HistoryView.Details.CherryPickRequested += async (commit, branch, mainline) => await CherryPickAsync(commit, branch, mainline);
        HistoryView.Details.RevertRequested += async (commit, mainline) => await RevertAsync(commit, mainline);
        HistoryView.Details.FileSelected += async file =>
        {
            if (Repository != null) await LoadAsync(Repository, file: file);
        };
        WireOpen();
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

    internal event Action<bool>? SplitChanged;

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
            Stashes.Details.ClearDiff();
            Reopen(open);
        }
    }

    // Applies to the working changes and to commit details alike.
    internal void ListFilesAsTree(bool tree) =>
        LocalView.Model.AsTree = HistoryView.Details.AsTree = Stashes.Details.AsTree = tree;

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
        HistoryView.CloseLists();
        _history.ClearCommand.Execute(null); // A search or filter could hide the row.
        Show(View.History);
        HistoryView.CloseRecover();
        HistoryView.History.ScrollIntoView(row);
        HistoryView.History.SelectedItem = row;
    }

    internal ICommitDraftStore? DraftStore { get; set; }
    internal Action? DraftWarning { get; set; }
    private CommitDraftBinding? _draft;

    private void RestoreDraft()
    {
        if (DraftStore == null || Item?.Target is not { } target) return;
        if (!Directory.Exists(target.GitDirectory)) return;
        var key = new DraftKey(target, DirectoryAge.Of(target.GitDirectory));
        _draft?.Dispose();
        _draft = new(LocalView.Model, DraftStore, key, () => DraftWarning?.Invoke());
        _ = _draft.RestoreAsync();
    }

    internal void Close()
    {
        _draft?.Dispose();
        StopWatcher();
        Accounts = null;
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
        RemotesPanel.IsVisible = view == View.Remotes;
        PullRequests.IsVisible = view == View.PullRequests;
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
        if (view == View.PullRequests) await OpenPullRequestsAsync();
    }

    private void SetBusy(bool busy, bool listStays = false)
    {
        if (!busy) LocalView.Model.Busy = false;
        HistoryView.SetBusy(busy, listStays, _unasked);
        _refs.CanAct = !busy && Writer != null;
        Nav.IsEnabled = BranchPicker.IsEnabled = Refresh.IsEnabled = !busy;
        LocalView.Conflicts.Ready = !busy;
        LocalView.Resolver.Ready = !busy;
        Refused.Ready = !busy;
        MergeReview.Ready = !busy;
        RefForm.Ready = RefReview.Ready = !busy && Writer != null;
        NewBranch.Ready = !busy && Writer != null;
        PullReview.Ready = CompareButton.IsEnabled = !busy;
        RemoteForm.Ready = !busy && Writer != null;
        WorktreeReview.Ready = SubmoduleReview.Ready = !busy && Writer != null;
        // These turn off what is typed and chosen in them, which must not happen under the user's hands. What they ask for
        // waits for the read.
        if (!busy || !_unasked)
        {
            AmendReview.Ready = !busy;
            ResetReview.Ready = !busy;
            EditCommits.Ready = !busy;
            PushReview.Ready = !busy && Sync() != null;
            StashForm.Ready = !busy && Stasher != null;
            WorktreeForm.Ready = !busy && Writer != null;
        }
        Fetch.IsEnabled = FetchFrom.IsEnabled = !busy && Sync() != null;
        SyncButton.IsEnabled = !busy && Sync() != null && _step?.Enabled == true;
        IsBusy = busy;
        StatusChanged?.Invoke();
    }

    private void SetTargets() => HistoryView.Details.SetTargets(
        _refs.All?.Branches.Where(name => name != _currentBranch).ToArray() ?? [], Writer != null, ResetName);

    // Counts what was asked for during a refresh, as only the last of it is read.
    private int _waiting;

    // Reads a commit, file or page chosen while everything is read again without the user asking for it.
    private async Task LoadAfterRefreshAsync(Repository repository, bool historyOnly, FileChange? file)
    {
        var asked = ++_waiting;
        var details = HistoryView.Details;
        var commit = details.DataContext;
        do
        {
            await _reading;
            await Task.Yield(); // What the refresh itself opens again comes first.
        }
        while (_operation != null && !_writing);
        if (asked != _waiting || _operation != null || _lifetime.IsCancellationRequested) return;
        if (historyOnly) await LoadAsync(repository, historyOnly: true);
        else if (file == null)
        {
            if (HistoryView.Unread is { } selected) await LoadAsync(repository, selected: selected);
        }
        else if (details.IsVisible && details.DataContext == commit && Equals(details.CommitFiles.Open, file))
            await LoadAsync(repository, file: file);
    }

    internal async Task LoadAsync(Repository repository, bool historyOnly = false, Commit? selected = null,
        FileChange? file = null, ChangeEntry? change = null)
    {
        if (_operation != null && _unasked && (selected != null || file != null || historyOnly))
        {
            await LoadAfterRefreshAsync(repository, historyOnly, file);
            return;
        }
        if (_operation != null || Reader == null) return;
        // A commit asked for from elsewhere would stay hidden under the list on top.
        if (selected != null && HistoryView.Top is { } list && !Equals(list.Selected?.Commit, selected)) HistoryView.CloseLists();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = operation;
        var revision = ++_revision;
        var finished = new TaskCompletionSource();
        _reading = finished.Task;
        _requested = repository;
        if (Item == null) PendingName.Text = repository.Name;
        Retry.IsVisible = false;
        SetBusy(true, listStays: selected != null || file != null);
        // Reading one file or page leaves the write buttons alone, so they do not blink on every click.
        LocalView.Model.Busy = change == null && file == null && selected == null && !historyOnly && !_unasked;
        var readingHistory = historyOnly;
        var details = HistoryView.Details;
        // Where an error from this read shows. A full reload has no single area, so it clears them all.
        var area = change != null ? LocalView.Problem : file != null ? details.Problem
            : selected != null || historyOnly ? HistoryView.Problem : null;
        if (area != null) area.Text = null;
        else
        {
            Problem.Text = PendingProblem.Text = LocalView.Problem.Text = LocalView.CommitProblem.Text = null;
            HistoryView.Problem.Text = details.Problem.Text = Branches.Problem.Text = RemoteList.Problem.Text = Stashes.Problem.Text = null;
        }
        Report(historyOnly ? "Reading history…" : $"Reading {Item?.Name ?? repository.Name}…");
        try
        {
            using var slot = await EnterReadAsync(operation.Token);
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
                ShowWorkingContents(repository, changed, staged, unstaged);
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
                ShowCommitContents(repository, target, file, details.BaseId, patch);
                Report(_lastRefresh);
                return;
            }
            if (selected != null)
            {
                Report("Reading changed files…");
                var files = await Reader.CommitFilesAsync(repository, selected, operation.Token, HistoryView.ComparisonBase?.Id);
                operation.Token.ThrowIfCancellationRequested();
                HistoryView.ShowCommit(selected, files);
                SetTargets();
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
            var conflicts = await Reader.ConflictsAsync(repository, operation.Token);
            var refs = await Reader.RefsAsync(repository, operation.Token);
            var destination = CommitTarget(status, refs.CurrentBranch);
            if (destination == null)
            {
                LocalView.Model.CommitTarget = null;
                var note = Repository == null ? PendingProblem : Problem;
                note.Text = "The branch changed while reading the repository. Refresh to confirm where to commit.";
                Report(_lastRefresh);
                return;
            }
            var branches = await Reader.BranchesAsync(repository, operation.Token);
            var remotes = await ReadRemotesAsync(repository, operation.Token);
            var worktrees = await ReadWorktreesAsync(repository, operation.Token);
            var submodules = await ReadSubmodulesAsync(repository, operation.Token);
            var history = new HistoryViewModel(status.Head, refs.CurrentBranch);
            var keepHistory = Repository == repository && HistoryView.IsVisible;
            if (keepHistory)
            {
                readingHistory = true;
                await history.LoadAsync(Reader, repository, operation.Token);
                // What the user loaded stays loaded.
                while (_unasked && history.HasMore && history.Rows.Count < _history?.Rows.Count)
                    await history.LoadAsync(Reader, repository, operation.Token);
            }
            operation.Token.ThrowIfCancellationRequested();
            if (revision != _revision) return;
            // Not before, as typing goes on while the history is read.
            if (Repository == repository && status.Head != null && _history != null)
            {
                history.Query = _history.Query;
                history.Kind = _history.Kind;
            }
            _history = history;
            _readAt = began;
            var kept = _unasked && keepHistory && HistoryView.Renew(history);
            if (!kept)
            {
                HistoryView.SetModel(history);
                Show(Repository == repository ? (View)Nav.SelectedIndex : View.Changes);
            }
            _refs.Update(repository.RootPath, refs, branches);
            var reset = Repository != repository;
            Repository = repository;
            if (reset)
            {
                Watch(repository);
                HideBar();
                ForgetRefusal();
                CloseRefForms();
                NewBranch.Close();
                ClosePullReview();
                ForgetPushes();
                CloseRemoteForm();
                CloseStashForm();
                CloseWorktreeCards();
                SubmoduleReview.Close();
                ForgetPullRequests();
            }
            _currentBranch = refs.CurrentBranch;
            LocalView.Model.CommitTarget = destination;
            _defaultBranch = branches.Base?["refs/remotes/".Length..];
            if (Item == null) Project.Text = repository.Name;
            RepositoryPath.Text = Item?.ShortPath ?? repository.RootPath;
            ShowFiles(status, reset);
            if (reset) RestoreDraft();
            ShowConflicts(conflicts);
            if (kept && details.IsVisible) SetTargets();
            Pending.IsVisible = false;
            Body.IsVisible = true;
            TakeRemotes(remotes);
            OfferPullRequests();
            TakeWorktrees(worktrees);
            TakeSubmodules(submodules);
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
                RepositoryRefusedException => ex.Message,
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
            if (change != null && ex is GitException && await UsesLfsAsync(repository, change.File) && LocalView.IsSelected(change))
            {
                LocalView.WorkingDiff.ShowNotice("Git cannot compare this file, as the filter set for it did not run.");
                ShowWorkingContents(repository, change.File, LfsPointer.FirstLine);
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
            var failed = selected != null && !(details.IsVisible && Equals(details.DataContext, selected));
            // The list stayed usable, so the selection can have moved on while this was read.
            var next = selected != null && HistoryView.Unread is { } other && !Equals(other, selected) ? other : null;
            if (failed && next == null)
            {
                details.Hide();
                HistoryView.Deselect();
            }
            _unasked = false; // What waits for this read is asked for.
            SetBusy(false);
            finished.SetResult();
            if (next != null) Dispatcher.UIThread.Post(async () =>
            {
                // It can move on once more before this runs.
                if (Equals(HistoryView.Unread, next)) await LoadAsync(repository, selected: next);
            });
            if (_stale) Dispatcher.UIThread.Post(CatchUp, DispatcherPriority.Background);
        }
    }

    // StatusParser formats these two states for display. Neither has a checked-out local ref.
    private static string? CommitTarget(RepositoryStatus status, string? current)
    {
        const string initial = " · No commits";
        if (status.Head == null)
        {
            var name = status.Branch.EndsWith(initial, StringComparison.Ordinal) ? status.Branch[..^initial.Length] : status.Branch;
            return name.Length > 0 && (current == null || current == name) ? name : null;
        }
        if (current != null) return current == status.Branch ? current : null;
        return status.Branch == $"Detached at {status.Head[..Math.Min(8, status.Head.Length)]}" ? "detached HEAD" : null;
    }

    private static bool IsFailure(Exception ex) =>
        ex is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException;

    // Everything that follows from the status. The open diff can be out of date by now, so it closes.
    private void ShowFiles(RepositoryStatus status, bool reset = false)
    {
        _status = status;
        LocalView.ClearSelection();
        LocalView.Model.Update(status.Files, reset, detached: _currentBranch == null && status.Head != null);
        Branch.Text = status.Branch;
        Tracking.Text = status.Tracking;
        LocalCount.Text = status.Files.Count.ToString("N0");
        LocalBadge.IsVisible = status.Files.Count > 0;
        ToolTip.SetTip(LocalNav, status.Summary);
        LocalView.WorkingHint.Text = status.Files.Count == 0
            ? "No local changes. Your working tree matches the last commit." : "Select a file to review its changes.";
        ShowSync(status);
        UpdateRefForms();
        UpdateNewBranch();
        UpdateStashForm();
        UpdateRecover();
        UpdatePullReview();
        UpdatePushReview();
        UpdatePullRequestForm();
        UpdateMergeReview();
        UpdateAmend();
        UpdateReset();
        UpdateEdit();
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
    private WriteOperation BeginWrite(OperationKind kind, string progress)
    {
        var operation = new WriteOperation(State, Item, kind);
        _operation = operation;
        _revision++;
        _writing = true;
        SetBusy(true);
        LocalView.Model.Busy = true;
        Problem.Text = LocalView.Problem.Text = LocalView.CommitProblem.Text = null;
        Report(progress);
        return operation;
    }

    private void EndWrite()
    {
        _operation = null;
        _writing = false;
        WriteFinished?.Invoke();
        SetBusy(false);
        if (_stale) Dispatcher.UIThread.Post(CatchUp, DispatcherPriority.Background);
    }

    // Stages or unstages whole files.
    private async Task MoveAsync(IReadOnlyList<FileChange> files, bool unstage)
    {
        if (files.Count == 0) return;
        await ChangeAsync(unstage ? OperationKind.Unstage : OperationKind.Stage, unstage ? "Unstaging…" : "Staging…",
            token => unstage ? Writer!.UnstageAsync(Repository!, files, token) : Writer!.StageAsync(Repository!, files, token),
            unstage ? "Cannot unstage. Check the files, then try again." : "Cannot stage. Check the files, then try again.",
            unstage ? "Nothing was unstaged." : "Nothing was staged.");
    }

    // Stages or unstages one hunk, and stays where the reader was in the diff.
    private async Task MoveHunkAsync(FileChange file, DiffHunk hunk, bool unstage)
    {
        var offset = LocalView.WorkingDiff.Offset;
        await ChangeAsync(unstage ? OperationKind.Unstage : OperationKind.Stage, unstage ? "Unstaging…" : "Staging…",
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
    // have changed them. With refs, everything else is read again too, as a branch can change without the status
    // showing it. Returns whether it worked.
    private async Task<bool> ChangeAsync(OperationKind kind, string progress, Func<CancellationToken, Task> write,
        string failed, string nothing, ErrorNote? note = null, bool refs = false)
    {
        var open = LocalView.Open;
        if (!await ReadyToWriteAsync()) return false;
        using var operation = BeginWrite(kind, progress);
        var repository = Repository!;
        Exception? failure = null;
        var done = false;
        RepositoryStatus? status = null;
        try
        {
            using var lease = await EnterWriteAsync(operation.Token);
            if (lease != null && _status is { } expected)
            {
                using var slot = await EnterReadAsync(operation.Token);
                var current = await Reader!.ReadAsync(repository, operation.Token);
                if (!expected.SameStagedAs(current))
                    throw new RepositoryRefusedException("The branch or index changed. Review the refreshed files first.");
            }
            operation.Run?.Begin();
            await write(operation.Token);
            operation.Run?.Succeed();
            done = true;
        }
        catch (OperationCanceledException)
        {
            operation.Run?.Stop();
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            operation.Run?.Fail(ex);
            failure = ex;
        }

        try
        {
            using var slot = await EnterReadAsync(_lifetime.Token);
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
        // Conflicts are read along with everything else.
        var moved = status != null && (status.Head != _status!.Head || status.Branch != _status.Branch
            || LocalView.Conflicts.State != null || status.Files.Any(f => f.Conflict) || failure is ConflictsException);
        if (status != null && !moved) ShowFiles(status);
        // Something stopped part way can leave the status as it was.
        moved |= refs || failure is InterruptedException;
        EndWrite();
        if (moved) await LoadAsync(repository);
        if (failure != null)
            ShowProblem(failure is InterruptedException ? InterruptedNote(note) : note ?? LocalView.CommitProblem,
                failure is StaleDiffException
                ? $"The file changed since its diff was read. {nothing}"
                : failure is RefusedException or RepositoryRefusedException ? failure.Message : failed, failure);
        if (!done && failure == null)
            Report("Canceled. Check the repository before trying again. The operation may have taken effect.");
        Reopen(open);
        return done;
    }

    // What stopped a write takes the place of the file list, so the reason goes there when it is showing.
    private ErrorNote InterruptedNote(ErrorNote? note) =>
        LocalView.Conflicts.State != null ? LocalView.Conflicts.Problem : note ?? LocalView.CommitProblem;

    private void ShowCommitProblem(string text, Exception failure) => ShowProblem(LocalView.CommitProblem, text, failure);

    private static void ShowProblem(ErrorNote note, string text, Exception failure)
    {
        note.Text = text;
        note.Detail = (failure as GitException)?.Detail;
    }

    // Opens the file that was being read.
    private void Reopen(ChangeEntry? open)
    {
        if (open == null) return;
        if (LocalView.Find(open.File) is { } entry) LocalView.Select(entry);
    }
}
