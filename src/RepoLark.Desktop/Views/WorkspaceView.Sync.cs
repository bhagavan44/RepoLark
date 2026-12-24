using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// Fetch, the sync button, and keeping up with changes made outside RepoLark.
public partial class WorkspaceView
{
    private RepositoryWatcher? _watcher;
    private SyncStep? _step;
    // Changes seen while the view could not take them. All is set when it is not known which.
    private readonly HashSet<string> _changed = new(StringComparer.Ordinal);
    private bool _stale, _allChanged, _refreshing, _recheck;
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
        var fetched = Item?.FetchedAt;
        if (fetched == null && Repository != null)
        {
            var head = new FileInfo(Path.Combine(Repository.RootPath, ".git", "FETCH_HEAD"));
            // A fetch that failed leaves the file empty.
            if (head.Exists && head.Length > 0) fetched = head.LastWriteTimeUtc;
        }
        FetchedText.Text = fetched is not { } time ? "" : RelativeTime.Format(time, DateTimeOffset.Now) ?? time.LocalDateTime.ToString("d");
        FetchedText.IsVisible = fetched != null;
    }

    private void ShowSync(RepositoryStatus status)
    {
        var detached = _currentBranch == null && status.Head != null;
        _step = LocalView.Conflicts.State is { Operation: not GitOperation.None } stopped
            ? new("Finish first", SyncKind.None, OperationRules.Blocked(stopped.Operation, stopped.Unresolved > 0)!)
            : SyncStep.For(status, detached);
        LocalView.Model.Push = Sync() == null ? default : SyncStep.AfterCommit(status, detached);
        SyncText.Text = _step.Label;
        SyncButton.IsEnabled = _step.Enabled && !IsBusy && Sync() != null;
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

    private async void SyncNow(object? sender, RoutedEventArgs e) => await SyncAsync();

    // Does what the sync button says. Returns whether it worked. The menu of ways to pull opens at the anchor.
    // A push the user was asked about sends only the branch and commit they were shown.
    private async Task<bool> SyncAsync(Control? anchor = null, RepositoryStatus? reviewed = null)
    {
        async Task StillReviewedAsync(Repository repository, CancellationToken token)
        {
            if (reviewed == null) return;
            var now = await Reader!.ReadAsync(repository, token);
            if (now.Branch != reviewed.Branch || now.Head != reviewed.Head || now.Upstream != reviewed.Upstream)
                throw new RefusedException("The branch changed since the commit. Nothing was pushed.");
        }

        switch (_step?.Kind)
        {
            case SyncKind.Pull:
                return await NetworkAsync(OperationKind.Pull, "Pulling…", "Cannot pull. Nothing was changed.", PullAsync);
            case SyncKind.Push:
                return await NetworkAsync(OperationKind.Push, "Pushing…", "Cannot push.", async (sync, repository, progress, token) =>
                {
                    await StillReviewedAsync(repository, token);
                    await sync.PushAsync(repository, interactive: true, progress, token);
                    return "Pushed";
                });
            case SyncKind.Publish:
                return await NetworkAsync(OperationKind.Publish, "Publishing the branch…", "Cannot publish the branch.", async (sync, repository, progress, token) =>
                {
                    await StillReviewedAsync(repository, token);
                    await sync.PublishAsync(repository, interactive: true, progress, token);
                    return "Published the branch";
                });
            case SyncKind.Integrate:
                if (WhenDiverged() is var choice && choice != PullChoice.Ask) return await IntegrateAsync(choice == PullChoice.Rebase);
                AskHowToPull(anchor ?? SyncButton);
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

    // Fetches, merges or rebases, and pushes the result. Conflicts stop it before the push.
    private async Task<bool> IntegrateAsync(bool rebase)
    {
        var stopped = false;
        var pulled = await NetworkAsync(OperationKind.Pull, "Pulling…", "Cannot pull. Nothing was changed.", async (sync, repository, progress, token) =>
        {
            await FetchAsync(sync, repository, progress, token);
            var state = await sync.ReadPullStateAsync(repository, token);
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
        return pulled && !stopped && _step?.Kind == SyncKind.Push ? await SyncAsync() : pulled;
    }

    private async Task FetchAsync(IRemoteSync sync, Repository repository, IProgress<string> progress, CancellationToken token)
    {
        await sync.FetchAsync(repository, Prune(), interactive: true, progress, token);
        if (Item != null) (Item.FetchedAt, Item.SignInNeeded) = (DateTimeOffset.Now, false);
    }

    // Fast-forward only. Local changes stay: Git refuses, changing nothing, if the pull would touch them.
    private async Task<string> PullAsync(IRemoteSync sync, Repository repository, IProgress<string> progress, CancellationToken token)
    {
        await FetchAsync(sync, repository, progress, token);
        var state = await sync.ReadPullStateAsync(repository, token);
        if (BulkPull.Check(state with { Dirty = false }) is { } reason)
            throw new IOException(reason switch
            {
                PullSkip.Diverged => "Both sides have new commits.",
                PullSkip.InProgress => "Finish the merge or rebase first.",
                PullSkip.UpstreamGone => "The branch this one follows no longer exists.",
                _ => "This branch has nothing it can pull from."
            });
        if (state.Behind == 0) return "Already up to date";
        return await sync.FastForwardAsync(repository, state, allowUncommitted: true, token) is { } count
            ? $"Pulled {(count == 1 ? "1 commit" : $"{count:N0} commits")}"
            : throw new IOException("The repository changed while pulling.");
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

    private bool ReadSince(string path) => Path.Exists(path) && File.GetLastWriteTimeUtc(path) < _readAt;

    private void Watch(Repository repository)
    {
        _watcher?.Dispose();
        _watcher = null;
        try
        {
            _watcher = new(repository.RootPath, paths => Dispatcher.UIThread.Post(() => Changed(paths)));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // Without a watcher, F5 and Refresh still read the repository.
        }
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
        if (paths == null)
        {
            _revision++;
            _allChanged = true;
        }
        else _changed.UnionWith(paths);
        CatchUp();
    }

    // Takes in what changed, once the view is showing and not busy. It must not disturb what the user is
    // doing, so only the parts that differ are redrawn.
    internal async void CatchUp()
    {
        if (!_stale || _refreshing || _operation != null || Repository == null || Reader == null || !IsEffectivelyVisible
            || _lifetime.IsCancellationRequested) return;
        _refreshing = true;
        var paths = _changed.ToHashSet();
        var all = _allChanged;
        var recheck = _recheck;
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
                (_stale, _recheck) = (true, _recheck || recheck);
                return;
            }
            var open = LocalView.Open;
            // The watcher reports late, so RepoLark's own fetch or push arrives after the read that followed it.
            // Reading again for that would disable the buttons just as the user reaches for one.
            var refs = paths.Any(path => (path.StartsWith(".git/refs/", StringComparison.Ordinal) || path == ".git/packed-refs")
                && !ReadSince(Path.Combine(repository.RootPath, path)));
            // Something stopped or finished outside RepoLark changes what has to be shown.
            var operation = (recheck || paths.Any(path => path.StartsWith(".git/MERGE_HEAD", StringComparison.Ordinal)
                || path.StartsWith(".git/rebase-", StringComparison.Ordinal) || path.StartsWith(".git/CHERRY_PICK_HEAD", StringComparison.Ordinal)
                || path.StartsWith(".git/REVERT_HEAD", StringComparison.Ordinal) || path.StartsWith(".git/sequencer", StringComparison.Ordinal)))
                && !(await Reader.ConflictsAsync(repository, _lifetime.Token) is var now && Equals(now, LocalView.Conflicts.State));
            var conflicted = (LocalView.Conflicts.State != null || status.Files.Any(f => f.Conflict))
                && !Equals(await Reader.ConflictsAsync(repository, _lifetime.Token), LocalView.Conflicts.State);
            if (revision != _revision || _operation != null)
            {
                (_stale, _recheck) = (true, _recheck || recheck);
                return;
            }
            if (all || refs || operation || conflicted || status.Head != shown.Head || status.Branch != shown.Branch || status.Upstream != shown.Upstream
                || status.Ahead != shown.Ahead || status.Behind != shown.Behind)
            {
                slot?.Dispose();
                await LoadAsync(repository);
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
        }
        finally
        {
            _refreshing = false;
        }
        if (_stale) Dispatcher.UIThread.Post(CatchUp, DispatcherPriority.Background);
    }
}
