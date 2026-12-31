using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Fetch, the sync button, and keeping up with changes made outside RepoLark.
public partial class WorkspaceView
{
    private SyncStep? _step;
    private string? _syncProgress;
    // Changes seen while the view could not take them. All is set when it is not known which.
    private readonly HashSet<string> _changed = new(StringComparer.Ordinal);
    private bool _stale, _allChanged, _refreshing, _recheck;
    // Something that changed has not been taken in yet.
    internal bool IsBehind => _stale || _refreshing;
    // When the last full read began.
    private DateTime _readAt;

    // Null until Git is found.
    internal Func<IRemoteSync?> Sync { get; set; } = () => null;
    internal Func<bool> Prune { get; set; } = () => true;
    // What to do when both sides have new commits.
    internal Func<PullChoice> WhenDiverged { get; set; } = () => PullChoice.Ask;
    internal RepositoryItem? Item { get; set; }

    // When this repository was last fetched: by RepoLark, or by whatever last wrote FETCH_HEAD.
    internal void ShowFetched()
    {
        var fetched = LastFetched();
        FetchedText.Text = fetched is not { } time ? "" : RelativeTime.Format(time, DateTimeOffset.Now) ?? time.LocalDateTime.ToString("d");
        FetchedText.IsVisible = fetched != null;
    }

    private void ShowSync(RepositoryStatus status)
    {
        var detached = _currentBranch == null && status.Head != null;
        _step = LocalView.Conflicts.State is { Operation: not GitOperation.None } stopped
            ? new("Finish first", SyncKind.None, OperationRules.Blocked(stopped.Operation, stopped.Unresolved > 0)!)
            : SyncStep.For(status, detached);
        CompareButton.IsVisible = _step.Kind is SyncKind.Pull or SyncKind.Push ||
            (_currentBranch != null && status is { Ahead: > 0, Behind: > 0 }
                && LocalView.Conflicts.State is not { Operation: not GitOperation.None });
        LocalView.Model.Push = Sync() == null ? default : SyncStep.AfterCommit(status, detached);
        UpdateSyncButton();
        SyncButton.Classes.Set("primary", _step.Enabled);
        ToolTip.SetTip(SyncButton, _step.Why);
        ShowProtection(status);
        ShowRefusal(status);
    }

    private async void FetchNow(object? sender, RoutedEventArgs e) =>
        await NetworkAsync(OperationKind.Fetch, "Fetching…", "Cannot fetch.", async (sync, repository, progress, token) =>
        {
            await FetchAsync(sync, repository, progress, token);
            return "Fetched";
        });

    private void UpdateSyncButton()
    {
        SyncText.Text = _syncProgress ?? _step?.Label ?? "Up to date";
        SyncButton.IsEnabled = _syncProgress == null && !IsBusy && _step?.Enabled == true && Sync() != null;
    }

    private async void SyncNow(object? sender, RoutedEventArgs e)
    {
        if (!SyncButton.IsEnabled) return;
        _syncProgress = _step?.Kind switch
        {
            SyncKind.Pull or SyncKind.Integrate => "Pulling…",
            SyncKind.Push => "Pushing…",
            _ => null
        };
        UpdateSyncButton();
        try
        {
            await SyncAsync();
        }
        finally
        {
            _syncProgress = null;
            UpdateSyncButton();
        }
    }

    // Does what the sync button says. Returns whether it worked. The menu of ways to pull opens at the anchor.
    private async Task<bool> SyncAsync(Control? anchor = null)
    {
        switch (_step?.Kind)
        {
            case SyncKind.Pull:
                return await PullAsync(direct: true);
            case SyncKind.Push:
                await StartPushAsync(direct: true);
                return false;
            case SyncKind.Publish:
                await StartPushAsync();
                return false;
            case SyncKind.Integrate:
                if (WhenDiverged() is var choice && choice != PullChoice.Ask) return await IntegrateAsync(choice == PullChoice.Rebase);
                // The notice of a refused push lists the commits itself.
                if (anchor == null) return await PullAsync();
                AskHowToPull(anchor);
                return false;
            default:
                return false;
        }
    }

    // The two ways to bring the branches together, for a user who has not picked one in Settings.
    internal MenuFlyout? PullMenu { get; private set; }

    private void AskHowToPull(Control anchor)
    {
        MenuItem Item(string header, bool rebase)
        {
            var item = new MenuItem { Header = header };
            item.Click += async (_, _) => await IntegrateAsync(rebase);
            return item;
        }

        PullMenu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        PullMenu.Items.Add(Item("Merge their commits into mine, then push", rebase: false));
        PullMenu.Items.Add(Item("Rebase my commits on top of theirs, then push", rebase: true));
        PullMenu.ShowAt(anchor);
    }

    // Fetches, merges or rebases, and pushes the result. Conflicts stop it before the push. What the user reviewed is
    // brought in as it was, without fetching more.
    private async Task<bool> IntegrateAsync(bool rebase, PullState? reviewed = null)
    {
        var stopped = false;
        var pulled = await NetworkAsync(OperationKind.Pull, "Pulling…", "Cannot pull. Nothing was changed.", async (sync, repository, progress, token) =>
        {
            if (reviewed == null) await FetchAsync(sync, repository, progress, token);
            var state = reviewed == null ? await sync.ReadPullStateAsync(repository, token)
                : await AsReviewedAsync(sync, repository, reviewed, token);
            // The fetch can show that only one side has anything new after all.
            if (state is not { Ahead: > 0, Behind: > 0 }) return "Fetched";
            switch (await sync.IntegrateAsync(repository, state, rebase, token))
            {
                case null:
                    throw new IOException("The repository changed while pulling.");
                case false:
                    stopped = true;
                    Run?.Fail(OperationCause.Conflicts);
                    return "Both sides changed the same lines. Resolve the conflicts";
                default:
                    return rebase ? "Rebased" : "Merged";
            }
        });
        // The push is a step of its own, so that its failure says it was the push.
        if (!pulled || stopped || _step?.Kind != SyncKind.Push) return pulled;
        if (_syncProgress != null)
        {
            _syncProgress = "Pushing…";
            UpdateSyncButton();
        }
        return await PushCombinedAsync();
    }

    private async Task FetchAsync(IRemoteSync sync, Repository repository, IProgress<string> progress, CancellationToken token)
    {
        NoteFetched((await sync.FetchAsync(repository, Prune(), interactive: true, progress, token)).Remote);
        if (Item != null) Item.SignInNeeded = false;
    }

    private async Task<bool> NetworkAsync(OperationKind kind, string starting, string failed,
        Func<IRemoteSync, Repository, IProgress<string>, CancellationToken, Task<string>> work)
    {
        if (Sync() is not { } sync || Repository is not { } repository || _operation != null) return false;
        var open = LocalView.Open;
        string? done = null;
        Exception? failure = null;
        using (var operation = BeginWrite(kind, starting))
        {
            var progress = new Progress<string>(line =>
            {
                if (_operation == operation) operation.Run?.Report(line);
            });
            try
            {
                using var lease = await EnterWriteAsync(operation.Token);
                operation.Run?.Begin();
                done = await work(sync, repository, progress, operation.Token);
                operation.Run?.Succeed();
            }
            catch (OperationCanceledException)
            {
                operation.Run?.Stop();
            }
            catch (Exception ex) when (IsFailure(ex))
            {
                operation.Run?.Fail(ex);
                failure = ex;
                if (ex is SyncException { Kind: SyncFailure.SignIn } && Item != null) Item.SignInNeeded = true;
            }
            if (failure is SyncException { Kind: SyncFailure.Refused } refused)
            {
                operation.Follow(OperationKind.Fetch);
                await NoteRefusalAsync(sync, repository, refused.Detail ?? "", progress, operation.Token);
            }
            EndWrite();
        }

        // Even a canceled or refused command can have moved something.
        await LoadAsync(repository);
        Reopen(open);
        if (failure == null)
        {
            Report(done == null ? $"Canceled. {_lastRefresh}" : $"{done}. {_lastRefresh}");
            return done != null;
        }
        // A refused push has its own notice.
        if (failure is SyncException { Kind: SyncFailure.Refused }) return false;
        Problem.Text = failure is SyncException sorted && sorted.Kind != SyncFailure.Other ? $"{failed} {sorted.Message}"
            : failure is GitException ? failed : $"{failed} {failure.Message}";
        Problem.Detail = (failure as GitException)?.Detail;
        return false;
    }

    // The window came back to the front. A terminal can have started or finished something meanwhile, and in a
    // linked worktree the record of it is outside the folder that is watched.
    internal void Refocused()
    {
        if (Repository == null) return;
        _recheck = true;
        Changed([]);
    }

    internal void Changed(IReadOnlyCollection<string>? paths)
    {
        if (_lifetime.IsCancellationRequested) return;
        _stale = true;
        if (paths == null || _changed.Count + paths.Count > ChangeLimit)
        {
            _changed.Clear();
            _revision++;
            _allChanged = true;
        }
        else _changed.UnionWith(paths);
        CatchUp();
    }

    // Everything is being read again because something changed, and not because the user asked.
    private bool _unasked;

    // Takes in what changed, once the view is showing and not busy. It must not disturb what the user is
    // doing, so only the parts that differ are redrawn.
    internal async void CatchUp()
    {
        if (!_stale || _refreshing || _operation != null || Repository == null || Reader == null || !IsEffectivelyVisible
            || State?.Operations.Paused == true
            || _lifetime.IsCancellationRequested) return;
        _refreshing = true;
        var paths = _changed.ToHashSet();
        var all = _allChanged;
        var recheck = _recheck;
        var began = DateTime.UtcNow;
        // Puts back what was not taken in, unless a full read has covered it since.
        void Keep()
        {
            _recheck |= recheck;
            if (_readAt >= began) return;
            _allChanged |= all;
            _changed.UnionWith(paths);
        }
        _changed.Clear();
        _stale = _allChanged = _recheck = false;
        try
        {
            var repository = Repository;
            var revision = _revision;
            using var slot = await EnterReadAsync(_lifetime.Token);
            var status = await Reader.ReadAsync(repository, _lifetime.Token);
            // Something the user started meanwhile reads the repository itself.
            if (revision != _revision || _operation != null || _status is not { } shown)
            {
                _stale = true;
                Keep();
                return;
            }
            var open = LocalView.Open;
            // The watcher reports late, so RepoLark's own fetch or push arrives after the read that followed it.
            // Reading again for that would disable the buttons just as the user reaches for one.
            var refs = paths.Any(path => (path.StartsWith(".git/refs/", StringComparison.Ordinal) || path == ".git/packed-refs")
                && !ReadSince(repository, path));
            // Something stopped or finished outside RepoLark changes what has to be shown.
            var operation = (recheck || paths.Any(path => path.StartsWith(".git/MERGE_HEAD", StringComparison.Ordinal)
                || path.StartsWith(".git/rebase-", StringComparison.Ordinal) || path.StartsWith(".git/CHERRY_PICK_HEAD", StringComparison.Ordinal)
                || path.StartsWith(".git/REVERT_HEAD", StringComparison.Ordinal) || path.StartsWith(".git/sequencer", StringComparison.Ordinal)))
                && !(await Reader.ConflictsAsync(repository, _lifetime.Token) is var now && Equals(now, LocalView.Conflicts.State));
            var conflicted = (LocalView.Conflicts.State != null || status.Files.Any(f => f.Conflict))
                && !Equals(await Reader.ConflictsAsync(repository, _lifetime.Token), LocalView.Conflicts.State);
            if (revision != _revision || _operation != null)
            {
                _stale = true;
                Keep();
                return;
            }
            if (all || refs || operation || conflicted || status.Head != shown.Head || status.Branch != shown.Branch || status.Upstream != shown.Upstream
                || status.Ahead != shown.Ahead || status.Behind != shown.Behind)
            {
                slot?.Dispose();
                _unasked = true;
                try
                {
                    await LoadAsync(repository);
                }
                finally
                {
                    _unasked = false;
                }
                Reopen(open);
            }
            else if (!status.Files.SequenceEqual(shown.Files))
            {
                ShowFiles(status);
                Reopen(open);
            }
            else if (open != null && paths.Contains(open.File.Path))
            {
                LocalView.ClearSelection();
                Reopen(open);
            }
            ShowFetched();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            // The next change, or Refresh, reads again and says what is wrong.
            Keep();
        }
        finally
        {
            _refreshing = false;
        }
        if (_stale) Dispatcher.UIThread.Post(CatchUp, DispatcherPriority.Background);
    }
}
