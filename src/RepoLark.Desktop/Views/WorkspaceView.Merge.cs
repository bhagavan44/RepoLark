using Avalonia.Controls;
using Avalonia.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Looking at what a merge would do first, then merging exactly that, and what aborting it would lose.
public partial class WorkspaceView
{
    // What is on screen. A merge takes this and nothing newer.
    private sealed record MergeReviewed(Repository Repository, MergePreview Preview, MergeRequest Request, Control? Opener);

    private MergeReviewed? _merge;

    // Null takes the writer, which can do this when it is Git's.
    internal IBranchMerger? BranchMerger { get; set; }

    private IBranchMerger? Merger => Writer == null ? null : BranchMerger ?? Writer as IBranchMerger;

    private void WireMerge()
    {
        Branches.MergeTarget = () => Merger == null ? null : _currentBranch ?? "the current branch";
        Branches.MergeRequested += async (source, opener) => await ReviewMergeAsync(source, Branches.Problem, opener);
        PullReview.MergeOnlyRequested += async () =>
        {
            if (_review is not { } review) return;
            // What a branch follows can be another local branch.
            var name = new[] { "refs/remotes/", "refs/heads/" }.Select(prefix => prefix + review.Theirs)
                .FirstOrDefault(name => _refs.All.Commits.GetValueOrDefault(name) == review.State.UpstreamHead);
            if (name != null) await ReviewMergeAsync(new(review.State.UpstreamHead!, name), Problem, CompareButton);
            else Problem.Text = $"{review.Theirs} has moved since. Compare again before merging.";
        };
        MergeReview.MergeRequested += async () => await MergeReviewedAsync();
        MergeReview.ReviewRequested += async () =>
        {
            if (_merge is not { } merge) return;
            var source = merge.Request.Source;
            await ReviewMergeAsync(source with { Commit = _refs.All.Commits.GetValueOrDefault(source.Ref!, source.Commit) },
                MergeReview.Problem, merge.Opener);
        };
        MergeReview.CloseRequested += () => CloseMergeReview();
        MergeReview.Compare.CommitOpened += async commit => await OpenComparedAsync(commit);
        SizeChanged += (_, _) => MergeReview.Fit(Bounds.Height);
        // One question at a time. The notice of a refused push is none.
        foreach (var other in ((Panel)MergeReview.Parent!).Children.OfType<UserControl>())
            if (other != MergeReview && other != Refused)
                other.PropertyChanged += (_, e) =>
                {
                    if (e.Property == IsVisibleProperty && other.IsVisible) CloseMergeReview();
                };
    }

    private void CloseMergeReview()
    {
        if (_merge is not { } merge) return;
        var focused = MergeReview.IsKeyboardFocusWithin;
        _merge = null;
        MergeReview.IsVisible = false;
        MergeReview.Problem.Text = null;
        ShowRefusal();
        if (focused && merge.Opener is { IsEffectivelyVisible: true } opener) opener.Focus(NavigationMethod.Tab);
    }

    // Reads what merging the branch into the current one would do. Nothing is merged until the user says so.
    internal async Task ReviewMergeAsync(BranchStart source, ErrorNote note, Control? opener)
    {
        if (Merger is not { } merger || Repository is not { } repository || IsBusy || _status is not { } status) return;
        note.Text = null;
        var stopped = LocalView.Conflicts.State;
        if ((stopped == null ? null : OperationRules.Blocked(stopped.Operation, stopped.Unresolved > 0))
            is { } reason || (reason = status.Head == null ? $"{status.Branch} has no commit to merge into yet."
                : _currentBranch == null ? "No branch is checked out. Switch to the branch to merge into first." : null) != null)
        {
            note.Text = $"Cannot merge {source.Name}. {reason}";
            return;
        }
        CloseRefForms();
        NewBranch.Close();
        ClosePushReview();
        var asked = _previewed;
        var request = new MergeRequest(source, _currentBranch!, status.Head!);
        MergePreview preview;
        try
        {
            Report($"Comparing {source.Name} with {request.Into}…");
            using var slot = await EnterReadAsync(_lifetime.Token);
            preview = await merger.PreviewMergeAsync(repository, request.Head, source.Commit, _lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (asked == _previewed) ShowProblem(note, $"Cannot work out what merging {source.Name} would do. Refresh, then try again.", ex);
            return;
        }
        finally
        {
            if (!IsBusy) Report(_lastRefresh);
        }
        // Something else was asked for, or changed, while this was read.
        if (asked != _previewed || Repository != repository || _writing || _status?.Head != request.Head
            || _currentBranch != request.Into) return;
        ClosePullReview();
        _merge = new(repository, preview, request, opener);
        MergeReview.Open(preview, source.Name, request.Into, ProtectedBranch(_status) is { } branch
            ? $"{branch} is protected, so the remote will refuse a push of it." : null);
        UpdateMergeReview();
        ShowRefusal();
        UpdateLayout(); // The first time, the button is not on screen to take the focus until then.
        // The safe answer has the focus.
        MergeReview.Cancel.Focus(NavigationMethod.Tab);
    }

    // Called when the status or refs were read again while the review is open.
    private void UpdateMergeReview()
    {
        if (_merge is not { } merge || _status is not { } status) return;
        if (merge.Repository != Repository)
        {
            CloseMergeReview();
            return;
        }
        var (source, into, head) = merge.Request;
        if (LocalView.Conflicts.State is { } stopped && OperationRules.Blocked(stopped.Operation, stopped.Unresolved > 0) is { } unfinished)
        {
            MergeReview.ShowState(unfinished, again: false);
            return;
        }
        var now = _refs.All.Commits.GetValueOrDefault(source.Ref!);
        if (_currentBranch != into || now == null)
            MergeReview.ShowState(now == null ? $"{source.Name} is no longer in this repository." : $"You are no longer on {into}.", again: false);
        else if (status.Head != head || now != source.Commit)
            MergeReview.ShowState($"{(status.Head != head ? into : source.Name)} has moved since. Review it again before merging.", again: true);
        else
        {
            var blocked = MergeRules.Blocked(merge.Preview, source.Name, into, status.Files.Where(file => !file.Untracked).ToArray());
            // Only looking again tells whether a file is still in the way, as Git does not list an ignored one.
            MergeReview.ShowState(blocked, again: blocked != null && blocked == MergeRules.InTheWay(merge.Preview.InTheWay));
        }
    }

    private async Task MergeReviewedAsync()
    {
        if (Merger is not { } merger || _merge is not { } merge) return;
        HideBar();
        MergeReview.Problem.Text = null;
        var (source, into, _) = merge.Request;
        MergeResult? result = null;
        var done = await ChangeAsync(OperationKind.Merge, $"Merging {source.Name}…", async token =>
            {
                result = await merger.MergeAsync(merge.Repository, merge.Request, token);
                if (result.End != MergeEnd.Done)
                    Run?.Fail(result.End == MergeEnd.Conflicts ? OperationCause.Conflicts : OperationCause.Unfinished);
                CloseMergeReview();
            }, $"Cannot merge {source.Name}. Check what Git says, then try again.", "", MergeReview.Problem, refs: true);
        if (!done) return;
        switch (result!.End)
        {
            case MergeEnd.Conflicts:
                Report("Both sides changed the same files. Resolve the conflicts, or abort.");
                return;
            case MergeEnd.Stopped:
                var note = LocalView.Conflicts.Problem;
                note.Text = "The merge is not finished: a Git hook or setting kept Git from committing it. Put right what it says, then finish the merge, or abort.";
                note.Detail = result.Detail;
                return;
        }
        var said = merge.Preview.FastForward
            ? $"Moved {into} forward to {source.Name}, {Count(merge.Preview.Comparison.Behind)}." : $"Merged {source.Name} into {into}.";
        if (result.Undo is { } undo) Offer(said, "Undo", () => UndoMergeAsync(undo, into));
        else Tell(said);
        if (string.IsNullOrEmpty(result.Detail)) return;
        Problem.Text = $"{source.Name} was merged, but Git reported a problem.";
        Problem.Detail = result.Detail;
    }

    private async Task UndoMergeAsync(MergeUndo undo, string into)
    {
        var (merger, repository) = (Merger!, Repository!);
        var done = await ChangeAsync(OperationKind.UndoMerge, "Undoing the merge…", token => merger.UndoMergeAsync(repository, undo, token),
            "Cannot undo the merge. Check the repository, then try again.", "", Problem, refs: true);
        if (done) Tell($"Merge undone. {into} is back at {undo.Before[..8]}.");
    }

    // Says what an abort throws away, and why it cannot be done when it would lose more than that.
    private async Task PreviewAbortAsync(IBranchMerger merger)
    {
        if (Repository is not { } repository) return;
        var note = LocalView.Conflicts.Problem;
        note.Text = null;
        AbortPreview preview;
        try
        {
            using var slot = await EnterReadAsync(_lifetime.Token);
            preview = await merger.PreviewAbortAsync(repository, _lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            ShowProblem(note, ex is RefusedException ? ex.Message : "Cannot work out what aborting would lose. Nothing was changed.", ex);
            return;
        }
        if (Repository != repository || _writing) return;
        if (preview.Blocked != null) note.Text = preview.Blocked;
        else if (preview.LosesNothing) await AbortAsync(preview);
        else
        {
            var lost = new List<string>();
            if (preview.Resolved.Count > 0) lost.Add($"what you resolved in {MergeRules.Names(preview.Resolved)}");
            if (preview.Edited.Count > 0) lost.Add($"your edits in {MergeRules.Names(preview.Edited)}");
            Ask($"Abort? This loses {string.Join(" and ", lost)}.", "Abort", () => AbortAsync(preview));
        }
    }

    // Right before the abort, so that nothing made since the question is lost without a word.
    private async Task RequireAsShownAsync(AbortPreview? shown, Repository repository, CancellationToken token)
    {
        if (shown != null && Merger is { } merger && await merger.PreviewAbortAsync(repository, token) is { Blocked: null } now && now != shown)
            throw new RefusedException("Your files changed since you selected Abort. Select it again to see what would be lost.");
    }
}
