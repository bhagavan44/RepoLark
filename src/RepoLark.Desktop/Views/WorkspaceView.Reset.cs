using Avalonia.Controls;
using Avalonia.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Resetting the current branch to a commit from History or Recover: first a look at what each way of it does, and then
// exactly the one that was chosen.
public partial class WorkspaceView
{
    // What is on screen. A reset takes this and nothing newer.
    private sealed record ResetReviewed(Repository Repository, ResetPreview Preview, RepositoryStatus Status, Control? Opener);

    private ResetReviewed? _reset;
    // Only the latest question is shown.
    private int _resetAsked;

    // Null takes the writer, which can do this when it is Git's.
    internal IResetter? BranchResetter { get; set; }

    private IResetter? Resetter => Writer == null ? null : BranchResetter ?? Writer as IResetter;

    // What a reset moves, or null when nothing can be reset.
    private string? ResetName => Resetter == null || _status?.Head == null ? null : _currentBranch ?? "HEAD";

    private void WireReset()
    {
        var (details, recover) = (HistoryView.Details, HistoryView.Recover);
        details.ResetRequested += async commit => await ReviewResetAsync(commit.Id, details.Problem, details.ResetButton);
        recover.ResetRequested += async row => await ReviewResetAsync(row.Id, recover.Problem, recover.ResetHere);
        ResetReview.ResetRequested += async (mode, confirmed) => await ResetReviewedAsync(mode, confirmed);
        ResetReview.ReviewRequested += async () =>
        {
            if (_reset is { } reset) await ReviewResetAsync(reset.Preview.Target.Id, ResetReview.Problem, reset.Opener, ResetReview.Mode);
        };
        ResetReview.CloseRequested += CloseResetReview;
        ResetReview.Commits.CommitOpened += async commit => await OpenComparedAsync(commit);
        SizeChanged += (_, _) => ResetReview.Fit(Bounds.Height);
        // One question at a time. The notice of a refused push is none.
        foreach (var other in ((Panel)ResetReview.Parent!).Children.OfType<UserControl>())
            if (other != ResetReview && other != Refused)
                other.PropertyChanged += (_, e) =>
                {
                    if (e.Property == IsVisibleProperty && other.IsVisible) CloseResetReview();
                };
    }

    private void CloseResetReview()
    {
        _resetAsked++;
        if (_reset is not { } reset) return;
        var focused = ResetReview.IsKeyboardFocusWithin;
        _reset = null;
        ResetReview.IsVisible = false;
        ResetReview.Problem.Text = null;
        ShowRefusal();
        if (focused && reset.Opener is { IsEffectivelyVisible: true } opener) opener.Focus(NavigationMethod.Tab);
    }

    // Shows what resetting to the commit would do. Nothing is written until the user says so.
    internal async Task ReviewResetAsync(string target, ErrorNote note, Control? opener, ResetMode? mode = null)
    {
        // An open diff can still be read.
        await _reading;
        if (Resetter is not { } resetter || Repository is not { } repository || IsBusy || _status is not { } status) return;
        note.Text = null;
        var asked = ++_resetAsked;
        ResetPreview preview;
        try
        {
            Report("Reading what a reset would do…");
            using var slot = await EnterReadAsync(_lifetime.Token);
            preview = await resetter.PreviewResetAsync(repository, target, _lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (asked == _resetAsked)
                ShowProblem(note, ex is RefusedException ? $"Cannot reset now. {ex.Message}" : "Cannot work out what a reset would do. Refresh, then try again.", ex);
            return;
        }
        finally
        {
            if (!IsBusy) Report(_lastRefresh);
        }
        if (asked != _resetAsked || Repository != repository || _writing || _status.Head != status.Head) return;
        if (preview.Head.Id != status.Head || preview.Branch != HeadRef)
        {
            // What is on screen is out of date.
            Changed(null);
            return;
        }
        CloseRefForms();
        NewBranch.Close();
        ClosePushReview();
        ClosePullReview();
        CloseMergeReview();
        CloseAmendReview();
        CloseRemoteForm();
        CloseStashForm();
        HideBar();
        _reset = new(repository, preview, _status, opener);
        ResetReview.Open(preview, _currentBranch ?? "HEAD",
            _unsettled.Values.FirstOrDefault(push => preview.Commits.OnlyOurs.Any(commit => commit.Id == push.Commit))?.Remote, mode);
        UpdateReset();
        ShowRefusal();
        UpdateLayout(); // The first time, the button is not on screen to take the focus until then.
        // The safe answer has the focus.
        ResetReview.Cancel.Focus(NavigationMethod.Tab);
    }

    // Called when the status, refs or conflicts were read again.
    private void UpdateReset()
    {
        if (_reset is not { } reset || _status is not { } status) return;
        if (reset.Repository != Repository || LocalView.Conflicts.State != null || status.Head != reset.Preview.Head.Id || HeadRef != reset.Preview.Branch)
            CloseResetReview();
        else if (!reset.Status.SameStagedAs(status) || !reset.Status.Files.SequenceEqual(status.Files))
            ResetReview.ShowState("Your files or what is staged changed. Review it again before the reset.", again: true);
        else ResetReview.ShowState(null, again: false);
    }

    private async Task ResetReviewedAsync(ResetMode mode, bool confirmed)
    {
        if (Resetter is not { } resetter || _reset is not { } review) return;
        HideBar();
        var note = ResetReview.Problem;
        note.Text = null;
        var name = _currentBranch ?? "HEAD";
        var (old, target) = (review.Preview.Head, review.Preview.Target);
        ResetResult? result = null;
        Exception? failure = null;
        var done = await ChangeAsync(OperationKind.Reset, $"Resetting {name}…", async token =>
            {
                try
                {
                    result = await resetter.ResetAsync(review.Repository, new(review.Preview, mode, confirmed), token);
                }
                catch (Exception ex)
                {
                    failure = ex;
                    // The writer read everything again, so it knows.
                    if (ex is ResetUnknownException) Run?.Lose();
                    else if (ex is OperationCanceledException) Run?.Stop(unchanged: true);
                    throw;
                }
                CloseResetReview();
            }, "Git could not reset. Nothing was changed.", "", note, refs: true);
        if (!done)
        {
            if (failure is ResetUnknownException unknown)
            {
                CloseResetReview();
                ShowProblem(Problem, unknown.Moved switch
                {
                    true => $"{name} is at {target.ShortId} now, but what is staged or your files are not as reviewed.",
                    false => $"The reset stopped part way. {name} is still at {old.ShortId}, but what is staged or your files may have changed.",
                    _ => $"Whether {name} was reset is not known."
                } + $" Look at History and Changes before you go on. {old.ShortId} is kept: Recover lost commits lists it under Kept by RepoLark.", unknown);
            }
            else if (failure is RecoveryException kept) ShowProblem(note, kept.Message, kept);
            else if (failure is RefusedException && _reset != null) ResetReview.ShowState(null, again: true);
            // It was still waiting for its turn when there is no failure at all.
            else if (failure is OperationCanceledException || failure == null && note.Text == null)
                Report("Reset canceled. Nothing was changed.");
            return;
        }

        var said = (old.Id == target.Id ? mode == ResetMode.Mixed ? "Nothing is staged any more." : $"Your files match {target.ShortId} again."
                : $"Reset {name} to {target.ShortId}. {old.ShortId} is under Recover lost commits, Kept by RepoLark.")
            + (result!.FilesDiffer ? " Git still lists changes, so look at them in Changes." : "")
            + (result.Interrupted ? " Git reported a problem after that, so a hook may not have finished." : "");
        if (result.Undo is { } undo) Offer(said, "Undo", () => UndoResetAsync(undo, name, old));
        else Tell(said);
    }

    private async Task UndoResetAsync(ResetUndo undo, string name, Commit old)
    {
        var (resetter, repository) = (Resetter!, Repository!);
        var done = await ChangeAsync(OperationKind.UndoReset, "Undoing the reset…", token => resetter.UndoResetAsync(repository, undo, token),
            $"Cannot undo the reset. Check the repository, then try again. {old.ShortId} is under Recover lost commits.", "", Problem, refs: true);
        if (done) Tell($"Reset undone. {name} is at {old.ShortId} again.");
    }
}
