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

    private async Task CherryPickAsync(Commit commit, string branch)
    {
        if (Writer == null || Repository is not { } repository) return;
        HideBar();
        CherryPick? picked = null;
        var done = await ChangeAsync("Cherry-picking…", async token =>
            {
                try
                {
                    picked = await Writer.CherryPickAsync(repository, commit, branch, token);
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
        var done = await ChangeAsync("Undoing the cherry-pick…",
            token => Writer!.UndoCherryPickAsync(repository, picked, token),
            "Cannot undo the cherry-pick. Check the repository, then try again.", "", HistoryView.Problem);
        if (done) Tell($"Cherry-pick undone. You are back on {picked.From}.");
    }

    // Stages the revert and takes the user to it, with Git's own message ready to commit.
    private async Task RevertAsync(Commit commit)
    {
        if (Writer == null || Repository is not { } repository) return;
        HideBar();
        var conflicted = false;
        var done = await ChangeAsync("Reverting…", async token =>
            {
                try
                {
                    await Writer.RevertAsync(repository, commit, token);
                }
                catch (ConflictsException)
                {
                    conflicted = true;
                    throw;
                }
            }, "Cannot revert. Nothing was changed.", "", HistoryView.Problem);
        // A revert with conflicts gets its message ready too, for when it is finished.
        if (!done && !conflicted) return;
        Show(View.Changes);
        var model = LocalView.Model;
        // A message typed since stays.
        if (string.IsNullOrEmpty(model.Summary) && string.IsNullOrEmpty(model.Description))
            (model.Summary, model.Description) = ($"Revert \"{commit.Subject}\"", $"This reverts commit {commit.Id}.");
        if (done) Report("The revert is staged. Review it, then commit.");
    }
}
