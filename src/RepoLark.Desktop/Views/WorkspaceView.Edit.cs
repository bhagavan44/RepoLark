using Avalonia.Controls;
using Avalonia.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Editing the commits from one in History to the latest: a plan that is tried on the side while it is made, and then
// exactly that. An edit that stops on conflicts goes on in the conflict screen, also after a restart.
public partial class WorkspaceView
{
    // What is on screen. An edit takes this and nothing newer.
    private sealed record EditReviewed(Repository Repository, EditRange Range, RepositoryStatus Status, Control? Opener);

    private EditReviewed? _edit;
    // Only the latest question is shown, and only the latest plan is tried.
    private int _editAsked;
    private CancellationTokenSource? _editTrying;

    // Null takes the writer, which can do this when it is Git's.
    internal ICommitEditor? CommitEditor { get; set; }

    private ICommitEditor? HistoryEditor => Writer == null ? null : CommitEditor ?? Writer as ICommitEditor;

    private void WireEdit()
    {
        var details = HistoryView.Details;
        details.EditRequested += async commit => await ReviewEditAsync(commit.Id, details.Problem, details.EditButton);
        EditCommits.PlanChanged += async () => await TryEditAsync();
        EditCommits.EditRequested += async confirmed => await EditReviewedAsync(confirmed);
        EditCommits.ReviewRequested += async () =>
        {
            if (_edit is { } edit) await ReviewEditAsync(edit.Range.Commits[0].Id, EditCommits.Problem, edit.Opener);
        };
        EditCommits.CloseRequested += CloseEdit;
        SizeChanged += (_, _) => EditCommits.Fit(Bounds.Height);
        // One question at a time. The notice of a refused push is none.
        foreach (var other in ((Panel)EditCommits.Parent!).Children.OfType<UserControl>())
            if (other != EditCommits && other != Refused)
                other.PropertyChanged += (_, e) =>
                {
                    if (e.Property == IsVisibleProperty && other.IsVisible) CloseEdit();
                };
    }

    private void CloseEdit()
    {
        _editAsked++;
        _editTrying?.Cancel();
        if (_edit is not { } edit) return;
        var focused = EditCommits.IsKeyboardFocusWithin;
        _edit = null;
        EditCommits.IsVisible = false;
        EditCommits.Problem.Text = null;
        EditCommits.Forget();
        ShowRefusal();
        if (focused && edit.Opener is { IsEffectivelyVisible: true } opener) opener.Focus(NavigationMethod.Tab);
    }

    // Shows the commits from this one on. Nothing is written until the user says so.
    internal async Task ReviewEditAsync(string first, ErrorNote note, Control? opener)
    {
        // An open diff can still be read.
        await _reading;
        if (HistoryEditor is not { } editor || Repository is not { } repository || IsBusy || _status is not { } status) return;
        note.Text = null;
        var asked = ++_editAsked;
        EditRange range;
        try
        {
            Report("Reading the commits…");
            using var slot = await EnterReadAsync(_lifetime.Token);
            range = await editor.ReadRangeAsync(repository, first, _lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (asked == _editAsked)
                ShowProblem(note, ex is RefusedException ? $"Cannot edit from here. {ex.Message}" : "Cannot read these commits. Refresh, then try again.", ex);
            return;
        }
        finally
        {
            if (!IsBusy) Report(_lastRefresh);
        }
        if (asked != _editAsked || Repository != repository || _writing || _status.Head != status.Head) return;
        if (range.Head != status.Head || range.Branch != HeadRef)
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
        CloseResetReview();
        CloseRemoteForm();
        CloseStashForm();
        HideBar();
        _edit = new(repository, range, _status, opener);
        EditCommits.Open(range, _currentBranch ?? "HEAD",
            _unsettled.Values.FirstOrDefault(push => range.Commits.Any(commit => commit.Id == push.Commit))?.Remote);
        UpdateEdit();
        ShowRefusal();
        UpdateLayout(); // The first time, the list is not on screen to take the focus until then.
        (EditCommits.Order.ContainerFromIndex(EditCommits.Order.SelectedIndex) ?? EditCommits.Cancel).Focus(NavigationMethod.Tab);
    }

    // Tries the plan on screen, once it has stayed the same for a moment.
    private async Task TryEditAsync()
    {
        _editTrying?.Cancel();
        if (HistoryEditor is not { } editor || _edit == null) return;
        using var trying = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _editTrying = trying;
        try
        {
            await Task.Delay(200, trying.Token);
            if (_edit is not { } open) return;
            var steps = EditCommits.Steps;
            if (EditRules.Blocked(open.Range, steps) != null) return;
            using var slot = await EnterReadAsync(trying.Token);
            var forecast = await editor.ForecastAsync(open.Repository, open.Range, steps, trying.Token);
            if (_editTrying == trying && _edit != null) EditCommits.ShowForecast(forecast);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            // The edit itself tries it again, and says what is wrong.
            if (_editTrying == trying && _edit != null) EditCommits.ShowForecast(new(false));
        }
        finally
        {
            if (_editTrying == trying) _editTrying = null;
        }
    }

    // Called when the status, refs or conflicts were read again.
    private void UpdateEdit()
    {
        if (_edit is not { } edit || _status is not { } status) return;
        if (edit.Repository != Repository || LocalView.Conflicts.State != null || status.Head != edit.Range.Head || HeadRef != edit.Range.Branch) CloseEdit();
        else if (status.Files.Any(file => !file.Untracked)) EditCommits.ShowState("Commit, stash or discard your changes first.", again: true);
        else EditCommits.ShowState(null, again: false);
    }

    private async Task EditReviewedAsync(bool confirmed)
    {
        if (HistoryEditor is not { } editor || _edit is not { } review) return;
        HideBar();
        var note = EditCommits.Problem;
        note.Text = null;
        var name = _currentBranch ?? "HEAD";
        var request = new EditRequest(review.Range, EditCommits.Steps, confirmed);
        var old = review.Range.Commits[^1].Commit;
        EditResult? result = null;
        Exception? failure = null;
        var done = await ChangeAsync(OperationKind.EditCommits, "Editing the commits…", async token =>
            {
                try
                {
                    result = await editor.EditAsync(review.Repository, request, token);
                }
                catch (Exception ex)
                {
                    failure = ex;
                    // The writer read everything again, so it knows.
                    if (ex is EditUnknownException) Run?.Lose();
                    else if (ex is OperationCanceledException) Run?.Stop(unchanged: true);
                    throw;
                }
                if (result.End != EditEnd.Done) Run?.Fail(OperationCause.Conflicts);
                CloseEdit();
            }, "Git could not edit the commits. Everything is as it was.", "", note, refs: true);
        if (!done)
        {
            if (failure is EditUnknownException unknown)
            {
                CloseEdit();
                ShowEditUnknown(name, old.ShortId, unknown);
            }
            else if (failure is RecoveryException or MessageRefusedException) ShowProblem(note, failure.Message, failure);
            else if (failure is RefusedException && _edit != null) EditCommits.ShowState(null, again: true);
            // It was still waiting for its turn when there is no failure at all.
            else if (failure is OperationCanceledException || failure == null && note.Text == null)
                Report("Edit canceled. Nothing was changed.");
            return;
        }
        if (result!.End == EditEnd.Done) TellEdited(name, old.ShortId, result);
        else Report($"The commits conflict in the new order. Resolve the files, or abort to go back to {old.ShortId}.");
    }

    private void ShowEditUnknown(string name, string old, EditUnknownException unknown) => ShowProblem(Problem,
        $"Whether the commits of {name} were edited is not known. Look at History and Changes before you go on. {old} is kept: "
            + "Recover lost commits lists it under Kept by RepoLark.", unknown);

    private void TellEdited(string name, string old, EditResult result)
    {
        var said = $"Edited the commits of {name}. {old} is under Recover lost commits, Kept by RepoLark."
            + (result.Differs is { } differs ? $" Not all is as planned: {differs} Look at History before you push." : "")
            + (result.Detail != null ? " Git reported a problem after that, so a hook may not have finished." : "");
        if (result.Undo is { } undo) Offer(said, "Undo", () => UndoEditAsync(undo, name, old));
        else Tell(said);
    }

    private async Task UndoEditAsync(EditUndo undo, string name, string old)
    {
        var (editor, repository) = (HistoryEditor!, Repository!);
        var done = await ChangeAsync(OperationKind.UndoEditCommits, "Undoing the edited commits…", token => editor.UndoEditAsync(repository, undo, token),
            $"Cannot undo the edited commits. Check the repository, then try again. {old} is under Recover lost commits.", "", Problem, refs: true);
        if (done) Tell($"Edited commits undone. {name} is at {old} again.");
    }

    // What the conflict screen is about to finish, when that is an edit from here.
    private Task<StoppedEdit?> StoppedEditAsync(Repository repository, CancellationToken token) =>
        HistoryEditor is { } editor ? editor.StoppedAsync(repository, token) : Task.FromResult<StoppedEdit?>(null);

    // Says what came of an edit once its conflicts are resolved.
    private async Task TellFinishedAsync(Repository repository, StoppedEdit edit)
    {
        if (HistoryEditor is not { } editor) return;
        var (name, old) = (edit.Branch?["refs/heads/".Length..] ?? "HEAD", edit.Before[..8]);
        try
        {
            using var slot = await EnterReadAsync(_lifetime.Token);
            var result = await editor.CheckAsync(repository, edit, _lifetime.Token);
            if (Repository == repository && !_writing) TellEdited(name, old, result);
        }
        catch (OperationCanceledException)
        {
        }
        catch (EditUnknownException ex)
        {
            if (Repository == repository) ShowEditUnknown(name, old, ex);
        }
    }
}
