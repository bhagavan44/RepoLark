using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Looking at what is on the other side first, then pulling exactly that.
public partial class WorkspaceView
{
    // What is on screen. A pull brings in this and nothing newer.
    private sealed record Review(PullState State, BranchComparison Comparison, string Ours, string Theirs);

    private Review? _review;

    private void WirePullReview()
    {
        PullReview.PullRequested += async () => await PullReviewedAsync();
        PullReview.IntegrateRequested += async rebase =>
        {
            if (_review is not { State: var state }) return;
            ClosePullReview();
            await IntegrateAsync(rebase, state);
        };
        PullReview.ReviewRequested += async () => await PullAsync();
        PullReview.CloseRequested += ClosePullReview;
        PullReview.Compare.CommitOpened += async commit => await OpenComparedAsync(commit);
        SizeChanged += (_, _) => PullReview.Fit(Bounds.Height);
    }

    private void ClosePullReview()
    {
        if (_review == null) return;
        var focused = PullReview.IsKeyboardFocusWithin;
        _review = null;
        PullReview.IsVisible = false;
        ShowRefusal();
        if (focused) (SyncButton.IsEnabled ? SyncButton : Fetch).Focus();
    }

    // Only a fast-forward can proceed without a choice after fetching.
    private async Task<bool> PullAsync(bool direct = false)
    {
        Review? review = null;
        var fetched = await NetworkAsync(direct ? OperationKind.Pull : OperationKind.Fetch, direct ? "Pulling…" : "Fetching…",
            "Cannot pull. Nothing was changed.",
            async (sync, repository, progress, token) =>
            {
                await FetchAsync(sync, repository, progress, token);
                var state = await sync.ReadPullStateAsync(repository, token);
                switch (BulkPull.Check(state with { Dirty = false }))
                {
                    case null or PullSkip.Diverged:
                        break;
                    case PullSkip.InProgress:
                        throw new InterruptedException("Finish the merge or rebase first.");
                    case PullSkip.UpstreamGone:
                        throw new RefusedException("The branch this one follows no longer exists.");
                    default:
                        throw new RefusedException("This branch has nothing it can pull from.");
                }
                if (state.Relation is BranchRelation.Equal) return "Already up to date";
                if (state.Relation is not (BranchRelation.Behind or BranchRelation.Diverged or BranchRelation.Unrelated))
                    return "Nothing to pull";
                var comparison = await CompareAsync(repository, state, token);
                if (direct && state.Relation == BranchRelation.Behind)
                    return await FastForwardAsync(sync, repository, comparison, token);
                review = comparison;
                return "Fetched";
            });
        if (review != null) OpenPullReview(review);
        else ClosePullReview();
        return fetched;
    }

    // Offer an optional preview. Diverged branches can also be compared offline.
    private async void CompareNow(object? sender, RoutedEventArgs e)
    {
        if (_step?.Kind == SyncKind.Push)
        {
            await StartPushAsync();
            return;
        }
        if (_step?.Kind == SyncKind.Pull)
        {
            await PullAsync();
            return;
        }
        if (Sync() is not { } sync || Repository is not { } repository || _status is not { } status || IsBusy) return;
        Problem.Text = null;
        try
        {
            var state = await sync.ReadPullStateAsync(repository, _lifetime.Token);
            if (state.Head != status.Head || state.UpstreamHead == null || (state.Ahead, state.Behind) != (status.Ahead, status.Behind))
            {
                // What is on screen is out of date.
                Changed(null);
                return;
            }
            var review = await CompareAsync(repository, state, _lifetime.Token);
            if (Repository == repository && !_writing) OpenPullReview(review);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            ShowProblem(Problem, "Cannot compare the branches.", ex);
        }
    }

    private async Task<Review> CompareAsync(Repository repository, PullState state, CancellationToken token)
    {
        if (Reader is not IBranchComparer comparer || _status is not { } status) throw new IOException("Nothing can be compared here.");
        using var slot = await EnterReadAsync(token);
        var comparison = await comparer.CompareAsync(repository, state.Head!, state.UpstreamHead!, token);
        return new(state, comparison, status.Branch, status.Upstream ?? "the upstream branch");
    }

    private void OpenPullReview(Review review)
    {
        if (_lifetime.IsCancellationRequested) return;
        ClosePushReview();
        _review = review;
        PullReview.Open(review.Comparison, review.Ours, review.Theirs);
        UpdatePullReview();
        ShowRefusal();
        if (_review == null) return;
        UpdateLayout(); // The first time, the button is not on screen to take the focus until then.
        // The safe answer has the focus.
        PullReview.Cancel.Focus(NavigationMethod.Tab);
    }

    // Called when the status or refs were read again while the review is open.
    private void UpdatePullReview()
    {
        if (_review is not { } review || _status is not { } status) return;
        // A commit or a switch made it a review of something else.
        if (status.Head != review.State.Head || status.Branch != review.Ours
            || LocalView.Conflicts.State is { Operation: not GitOperation.None })
        {
            ClosePullReview();
            return;
        }
        var moved = status.Behind != review.State.Behind || status.Upstream != review.Theirs
            || _refs.All.Commits.GetValueOrDefault($"refs/remotes/{review.Theirs}") is { } tip && tip != review.State.UpstreamHead;
        var overlap = BranchComparison.Overlap(review.Comparison.Files ?? [], status.Files);
        var blocked = moved ? $"{review.Theirs} has moved since. Review it again before pulling."
            : review.Comparison.Relation switch
            {
                BranchRelation.Behind when overlap.Count > 0 => InTheWay(overlap),
                BranchRelation.Diverged when _step is not { Kind: SyncKind.Integrate } => _step?.Why,
                _ => null
            };
        PullReview.ShowState(blocked, moved, overlap);
    }

    private static string InTheWay(IReadOnlyList<FileChange> files)
    {
        const int most = 3;
        var names = string.Join(", ", files.Take(most).Select(file => file.Path))
            + (files.Count > most ? $" and {files.Count - most:N0} more" : "");
        return $"This pull would write over your changes in {names}. Commit or discard them first.";
    }

    // Moves the branch to the commit that was reviewed. A newer one on the remote waits for the next pull.
    private async Task PullReviewedAsync()
    {
        if (_review is not { Comparison.Relation: BranchRelation.Behind } review) return;
        var pulled = await NetworkAsync(OperationKind.Pull, "Pulling…", "Cannot pull. Nothing was changed.",
            (sync, repository, _, token) => FastForwardAsync(sync, repository, review, token));
        if (pulled) ClosePullReview();
    }

    private async Task<string> FastForwardAsync(IRemoteSync sync, Repository repository, Review review, CancellationToken token)
    {
        var state = await AsReviewedAsync(sync, repository, review.State, token);
        using (await EnterReadAsync(token))
        {
            var status = await Reader!.ReadAsync(repository, token);
            if (status.Branch != review.Ours || status.Head != review.State.Head || status.Upstream != review.Theirs
                || state.Head != _status?.Head)
                throw new RefusedException("The branch or its upstream changed while pulling.");
            if (BranchComparison.Overlap(review.Comparison.Files ?? [], status.Files) is { Count: > 0 } overlap)
                throw new RefusedException(InTheWay(overlap));
        }
        token.ThrowIfCancellationRequested();
        return await sync.FastForwardAsync(repository, state, allowUncommitted: true, token) is { } count
            ? $"Pulled {Count(count)}" : throw new RefusedException("The repository changed while pulling.");
    }

    // The state as it is now, which differs from the reviewed one in local changes at most.
    private static async Task<PullState> AsReviewedAsync(IRemoteSync sync, Repository repository, PullState reviewed,
        CancellationToken token)
    {
        var now = await sync.ReadPullStateAsync(repository, token);
        if (now.InProgress) throw new InterruptedException("Finish the merge or rebase first.");
        return now with { Dirty = reviewed.Dirty } == reviewed ? now
            : throw new RefusedException("The branch or its upstream moved since you reviewed it. Review it again.");
    }

    // The commit may be in no list of the history, as one that was not pulled yet.
    private async Task OpenComparedAsync(Commit commit)
    {
        HistoryView.CloseRecover();
        await _reading;
        if (_operation != null || _history == null || Repository is not { } repository) return;
        Show(View.History);
        if (_history is { Rows.Count: 0, HasMore: true }) await LoadAsync(repository, historyOnly: true);
        await LoadAsync(repository, selected: commit);
    }
}
