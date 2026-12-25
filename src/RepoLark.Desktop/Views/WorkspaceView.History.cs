using Avalonia.Controls;
using Avalonia.Input.Platform;
using RepoLark.Core;

namespace RepoLark.Desktop;

// What can be done with a commit in the history.
public partial class WorkspaceView
{
    private async Task CopyHashAsync(Commit commit)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(commit.Id);
        Tell($"Copied {commit.ShortId}.");
    }

    private async Task CherryPickAsync(Commit commit, string branch, int? mainline)
    {
        if (Writer == null || Repository is not { } repository) return;
        HideBar();
        CherryPick? picked = null;
        var done = await ChangeAsync(OperationKind.CherryPick, "Cherry-picking…", async token =>
            {
                try
                {
                    picked = await Writer.CherryPickAsync(repository, commit, branch, token, mainline);
                }
                catch (ConflictsException ex)
                {
                    _abortBack = ex.From;
                    throw;
                }
            }, $"Cannot cherry-pick to {branch}. Nothing was changed.", "", HistoryView.Problem);
        if (done)
            Offer($"Cherry-picked {commit.ShortId} to {branch}, and switched to it.", "Undo",
                () => UndoCherryPickAsync(picked!));
    }

    private async Task UndoCherryPickAsync(CherryPick picked)
    {
        var repository = Repository!;
        var done = await ChangeAsync(OperationKind.UndoCherryPick, "Undoing the cherry-pick…",
            token => Writer!.UndoCherryPickAsync(repository, picked, token),
            "Cannot undo the cherry-pick. Check the repository, then try again.", "", HistoryView.Problem);
        if (done) Tell($"Cherry-pick undone. You are back on {picked.From}.");
    }

    // Puts commits that the first stage lacks on a new branch from it, as asked on the Release flow page. The
    // tab may have only just opened, so what it is reading comes first.
    internal async Task PickToNewBranchAsync(IReadOnlyList<string> commits, string name, string start)
    {
        await _reading;
        if (Writer == null || Repository is not { } repository || _status == null) return;
        HideBar();
        Show(View.Changes);
        NewBranch? made = null;
        var done = await ChangeAsync(OperationKind.CherryPick, $"Creating {name}…", async token =>
            {
                try
                {
                    made = await Writer.CherryPickToNewBranchAsync(repository, commits, name, start, token);
                }
                catch (ConflictsException ex)
                {
                    _abortBack = ex.From;
                    throw;
                }
            }, $"Cannot create {name}. Nothing was changed.", "");
        if (!done) return;
        var said = commits.Count == 1 ? "1 commit" : $"{commits.Count:N0} commits";
        Offer($"Created {name} with {said}, and switched to it.", "Undo", () => UndoPickAsync(made!));
    }

    private async Task UndoPickAsync(NewBranch made)
    {
        var repository = Repository!;
        var done = await ChangeAsync(OperationKind.RemoveBranch, "Switching back…",
            token => Writer!.UndoCreateBranchAsync(repository, made, token),
            "Cannot switch back. Check the repository, then try again.", "");
        if (done) Tell($"Back on {made.Switched.From}. {made.Switched.To} was removed.");
    }

    // Stages the revert and takes the user to it, with Git's own message ready to commit.
    private async Task RevertAsync(Commit commit, int? mainline)
    {
        if (Writer == null || Repository is not { } repository) return;
        HideBar();
        var conflicted = false;
        var done = await ChangeAsync(OperationKind.Revert, "Reverting…", async token =>
            {
                try
                {
                    await Writer.RevertAsync(repository, commit, token, mainline);
                }
                catch (ConflictsException)
                {
                    conflicted = true;
                    throw;
                }
            }, "Cannot revert. Nothing was changed.", "", HistoryView.Problem);
        // A revert with conflicts gets its message ready too, for when it is finished.
        if (!done && !conflicted) return;
        // What is staged now is for a commit of its own.
        StopAmending();
        Show(View.Changes);
        var model = LocalView.Model;
        // A message typed since stays.
        if (string.IsNullOrEmpty(model.Summary) && string.IsNullOrEmpty(model.Description))
            (model.Summary, model.Description) = ($"Revert \"{commit.Subject}\"", $"This reverts commit {commit.Id}"
                + (mainline is { } parent ? $", reversing\nchanges made to {commit.Parents[parent - 1]}." : "."));
        if (done) Report("The revert is staged. Review it, then commit.");
    }
}
