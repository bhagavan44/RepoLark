using Avalonia.Controls;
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
    private bool _stale, _allChanged, _refreshing;
    // When the last full read began.
    private DateTime _readAt;

    // Null until Git is found.
    internal Func<IRemoteSync?> Sync { get; set; } = () => null;
    internal Func<bool> Prune { get; set; } = () => true;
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
        _step = SyncStep.For(status, detached);
        LocalView.Model.Push = Sync() == null ? default : SyncStep.AfterCommit(status, detached);
        SyncText.Text = _step.Label;
        SyncButton.IsEnabled = _step.Enabled && !IsBusy && Sync() != null;
        SyncButton.Classes.Set("primary", _step.Enabled);
        ToolTip.SetTip(SyncButton, _step.Why);
    }

    private async void FetchNow(object? sender, RoutedEventArgs e) =>
        await NetworkAsync("Fetching…", "Cannot fetch.", async (sync, repository, progress, token) =>
        {
            await FetchAsync(sync, repository, progress, token);
            return "Fetched";
        });

    private async void SyncNow(object? sender, RoutedEventArgs e) => await SyncAsync();

    // Does what the sync button says. Returns whether it worked.
    private async Task<bool> SyncAsync()
    {
        switch (_step?.Kind)
        {
            case SyncKind.Pull:
                return await NetworkAsync("Pulling…", "Cannot pull. Nothing was changed.", PullAsync);
            case SyncKind.Push:
                return await NetworkAsync("Pushing…", "Cannot push.", async (sync, repository, progress, token) =>
                {
                    await sync.PushAsync(repository, interactive: true, progress, token);
                    return "Pushed";
                });
            case SyncKind.Publish:
                return await NetworkAsync("Publishing the branch…", "Cannot publish the branch.", async (sync, repository, progress, token) =>
                {
                    await sync.PublishAsync(repository, interactive: true, progress, token);
                    return "Published the branch";
                });
            default:
                return false;
        }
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

    private async Task<bool> NetworkAsync(string starting, string failed,
        Func<IRemoteSync, Repository, IProgress<string>, CancellationToken, Task<string>> work)
    {
        if (Sync() is not { } sync || Repository is not { } repository || _operation != null) return false;
        var open = LocalView.Open;
        string? done = null;
        Exception? failure = null;
        using (var operation = BeginWrite(starting))
        {
            var progress = new Progress<string>(line =>
            {
                if (_operation == operation) Report(line);
            });
            try
            {
                done = await work(sync, repository, progress, operation.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (IsFailure(ex))
            {
                failure = ex;
                if (ex is SyncException { Kind: SyncFailure.SignIn } && Item != null) Item.SignInNeeded = true;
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
        Problem.Text = failure is SyncException { Kind: SyncFailure.Refused } ? "The push was refused. Nothing was lost."
            : failure is SyncException sorted && sorted.Kind != SyncFailure.Other ? $"{failed} {sorted.Message}"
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

    internal void Changed(IReadOnlyCollection<string>? paths)
    {
        if (_lifetime.IsCancellationRequested) return;
        _stale = true;
        if (paths == null) _allChanged = true;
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
        _changed.Clear();
        _stale = _allChanged = false;
        try
        {
            var repository = Repository;
            var status = await Reader.ReadAsync(repository, _lifetime.Token);
            // Something the user started meanwhile reads the repository itself.
            if (_operation != null || _status is not { } shown)
            {
                _stale = true;
                return;
            }
            var open = LocalView.Open;
            // The watcher reports late, so RepoLark's own fetch or push arrives after the read that followed it.
            // Reading again for that would disable the buttons just as the user reaches for one.
            var refs = paths.Any(path => (path.StartsWith(".git/refs/", StringComparison.Ordinal) || path == ".git/packed-refs")
                && !ReadSince(Path.Combine(repository.RootPath, path)));
            if (all || refs || status.Head != shown.Head || status.Branch != shown.Branch || status.Upstream != shown.Upstream
                || status.Ahead != shown.Ahead || status.Behind != shown.Behind)
            {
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
