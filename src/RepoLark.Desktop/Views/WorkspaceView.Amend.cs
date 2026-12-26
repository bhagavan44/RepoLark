using Avalonia.Controls;
using Avalonia.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Amending the latest commit: its message in boxes of its own, a look at what comes of it, and then exactly that.
public partial class WorkspaceView
{
    // What the message boxes are about.
    private sealed record AmendStarted(Repository Repository, string Commit, string? Branch);

    // What is on screen. An amend takes this and nothing newer.
    private sealed record AmendReviewed(Repository Repository, AmendPreview Preview, string Message, RepositoryStatus Status, string? Blocked);

    private AmendStarted? _amending;
    private AmendReviewed? _amend;
    // Only the latest read counts.
    private int _amendReads;

    // Null takes the writer, which can do this when it is Git's.
    internal ICommitAmender? CommitAmender { get; set; }

    private ICommitAmender? Amender => Writer == null ? null : CommitAmender ?? Writer as ICommitAmender;

    // As the preview names it.
    private string? HeadRef => _currentBranch == null ? null : "refs/heads/" + _currentBranch;

    private void WireAmend()
    {
        LocalView.AmendRequested += async on =>
        {
            if (on) await StartAmendAsync();
            else StopAmending();
        };
        LocalView.Model.PropertyChanged += (_, e) =>
        {
            if (_amend != null && e.PropertyName is nameof(WorkingChangesViewModel.AmendSummary) or nameof(WorkingChangesViewModel.AmendDescription))
                UpdateAmend();
        };
        AmendReview.AmendRequested += async confirmed => await AmendReviewedAsync(confirmed);
        AmendReview.ReviewRequested += async () => await ReviewAmendAsync();
        AmendReview.CloseRequested += () => CloseAmendReview();
        SizeChanged += (_, _) => AmendReview.Fit(Bounds.Height);
        // One question at a time. The notice of a refused push is none.
        foreach (var other in ((Panel)AmendReview.Parent!).Children.OfType<UserControl>())
            if (other != AmendReview && other != Refused)
                other.PropertyChanged += (_, e) =>
                {
                    if (e.Property == IsVisibleProperty && other.IsVisible) CloseAmendReview();
                };
    }

    private void StopAmending()
    {
        _amendReads++;
        _amending = null;
        LocalView.Model.StopAmending();
        CloseAmendReview();
    }

    private void CloseAmendReview()
    {
        if (_amend == null) return;
        var focused = AmendReview.IsKeyboardFocusWithin;
        _amend = null;
        AmendReview.IsVisible = false;
        AmendReview.Problem.Text = null;
        ShowRefusal();
        if (focused && LocalView.CommitButton is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } button) button.Focus(NavigationMethod.Tab);
    }

    // Null when it cannot be read, or something else was asked for or changed meanwhile.
    private async Task<AmendPreview?> ReadAmendAsync(ErrorNote note)
    {
        // An open diff can still be read.
        await _reading;
        if (Amender is not { } amender || Repository is not { } repository || _operation != null || _status is not { } status) return null;
        var asked = ++_amendReads;
        note.Text = null;
        AmendPreview preview;
        try
        {
            using var slot = await EnterReadAsync(_lifetime.Token);
            preview = await amender.PreviewAmendAsync(repository, _lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (asked == _amendReads) ShowProblem(note, ex is RefusedException ? $"Cannot amend. {ex.Message}"
                : "Cannot read the latest commit. Refresh, then try again.", ex);
            return null;
        }
        if (asked != _amendReads || Repository != repository || _writing || _status?.Head != status.Head) return null;
        if (preview.Commit.Id == status.Head && preview.Branch == HeadRef) return preview;
        // What is on screen is out of date.
        Changed(null);
        return null;
    }

    // Puts the message of the latest commit in the boxes. Text is what to start from instead.
    private async Task StartAmendAsync(string? text = null)
    {
        if (await ReadAmendAsync(LocalView.CommitProblem) is not { } preview) return;
        _amending = new(Repository!, preview.Commit.Id, preview.Branch);
        LocalView.Model.StartAmending(preview.Commit, preview.Message, text);
        UpdateAmend();
    }

    // Reads what the amend would do. Nothing is written until the user says so.
    private async Task ReviewAmendAsync()
    {
        var model = LocalView.Model;
        if (!model.CanCommit || _amending == null) return;
        if (await ReadAmendAsync(_amend == null ? LocalView.CommitProblem : AmendReview.Problem) is not { } preview
            || _amending is not { } started || started.Commit != preview.Commit.Id) return;
        CloseRefForms();
        NewBranch.Close();
        ClosePushReview();
        ClosePullReview();
        CloseMergeReview();
        CloseRemoteForm();
        HideBar();
        var message = model.AmendMessage;
        _amend = new(started.Repository, preview, message, _status!, AmendRules.Blocked(preview, message));
        AmendReview.Open(preview, message, _currentBranch, _unsettled.Values.FirstOrDefault(push => push.Commit == preview.Commit.Id)?.Remote);
        UpdateAmend();
        ShowRefusal();
        UpdateLayout(); // The first time, the button is not on screen to take the focus until then.
        // The safe answer has the focus.
        AmendReview.Cancel.Focus(NavigationMethod.Tab);
    }

    // Called when the status, refs or conflicts were read again, or the message was edited.
    private void UpdateAmend()
    {
        var model = LocalView.Model;
        model.AmendBlocked = Amender == null ? "Amending is not available here." : _status?.Head == null ? "There is no commit to amend yet." : null;
        if (_amending is not { } started || _status is not { } status) return;
        if (started.Repository != Repository)
        {
            StopAmending();
            return;
        }
        model.AmendMoved = status.Head != started.Commit || HeadRef != started.Branch;
        if (_amend is not { } review) return;
        if (model.AmendMoved || LocalView.Conflicts.State != null) CloseAmendReview();
        else if (!review.Status.SameStagedAs(status)) AmendReview.ShowState("The staged files changed. Review it again before amending.", again: true);
        else if (model.AmendMessage != review.Message)
            AmendReview.ShowState(model.CanCommit || model.Busy ? "You edited the message. Review it again before amending." : "Finish the message first.",
                again: model.CanCommit || model.Busy);
        else AmendReview.ShowState(review.Blocked, again: false);
    }

    private async Task AmendReviewedAsync(bool confirmed)
    {
        if (Amender is not { } amender || _amend is not { } review) return;
        HideBar();
        var note = AmendReview.Problem;
        note.Text = null;
        var old = review.Preview.Commit;
        AmendResult? result = null;
        Exception? failure = null;
        var done = await ChangeAsync(OperationKind.Amend, "Amending the commit…", async token =>
            {
                try
                {
                    result = await amender.AmendAsync(review.Repository, new(review.Preview, review.Message, confirmed), token);
                }
                catch (Exception ex)
                {
                    failure = ex;
                    // The writer read the branch again, so it knows.
                    if (ex is AmendUnknownException) Run?.Lose();
                    else if (ex is OperationCanceledException) Run?.Stop(unchanged: true);
                    throw;
                }
                StopAmending();
            }, "Cannot amend. The commit is as it was, and your message is kept.", "", note, refs: true);
        if (!done)
        {
            if (failure is AmendUnknownException unknown)
            {
                CloseAmendReview();
                ShowProblem(Problem, $"Whether {old.ShortId} was amended is not known. Look at History before trying again. "
                    + "The old commit is kept: Recover lost commits lists it under Kept by RepoLark. Your message is kept too.", unknown);
            }
            else if (failure is RecoveryException kept) ShowProblem(note, $"{kept.Message} Your message is kept.", kept);
            else if (failure is RefusedException && _amend != null) AmendReview.ShowState(null, again: true);
            // It was still waiting for its turn when there is no failure at all.
            else if (failure is OperationCanceledException || failure == null && note.Text == null)
                Report("Amend canceled. The commit is as it was.");
            return;
        }

        if (result!.Kept == null)
        {
            Tell("Git made the very same commit again, so nothing changed.");
            return;
        }
        var said = (result.Commit is { } made ? $"Amended {old.ShortId}. It is now {made[..8]}." : $"Amended {old.ShortId}.")
            + (result.ParentsDiffer ? " A hook or another program committed too, so look at it in History." : "")
            + (result is { FilesDiffer: true, ParentsDiffer: false } ? " A hook changed the files in it, so look at it in History." : "")
            + (result.Interrupted ? " Git stopped after that, so a hook may not have finished." : "")
            + " The old commit is under Recover lost commits, Kept by RepoLark.";
        if (result.Undo is { } undo) Offer(said, "Undo", () => UndoAmendAsync(undo, old, review.Message));
        else Tell(said);
    }

    private async Task UndoAmendAsync(CommitUndo undo, Commit old, string message)
    {
        var repository = Repository!;
        var done = await ChangeAsync(OperationKind.UndoAmend, "Undoing the amend…", token => Writer!.UndoCommitAsync(repository, undo, token),
            "Cannot undo the amend. Check the repository, then try again.", "", refs: true);
        if (!done) return;
        Tell($"Amend undone. {old.ShortId} is the latest commit again, and what you added is staged.");
        // The message is not lost with the commit that had it.
        if (_amending == null) await StartAmendAsync(message);
    }
}
