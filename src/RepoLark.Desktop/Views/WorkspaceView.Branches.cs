using RepoLark.Core;

namespace RepoLark.Desktop;

// Switching branches and clearing out merged ones, each with a way back.
public partial class WorkspaceView
{
    private async Task SwitchAsync(string name)
    {
        if (Writer == null || Repository is not { } repository) return;
        HideBar();
        BranchSwitch? switched = null;
        var changed = _status?.Files.Count ?? 0;
        var tip = _refs.Report.Branches.FirstOrDefault(branch => branch.Name == name)?.Tip;
        var done = await ChangeAsync(OperationKind.SwitchBranch, $"Switching to {name}…",
            async token => switched = await Writer.SwitchBranchAsync(repository, name, token, tip),
            $"Cannot switch to {name}. Nothing was changed.", "", Branches.Problem, refs: true);
        if (!done) return;
        var said = $"Switched to {name}.{CameAlong(changed)}";
        if (switched!.CanUndo) Offer(said, "Undo", () => UndoSwitchAsync(switched));
        else Tell(said);
        if (switched.Problem is not { } problem) return;
        Branches.Problem.Text = $"Switched to {name}, but a Git hook reported a problem.";
        Branches.Problem.Detail = problem;
    }

    private static string CameAlong(int changed) => changed switch
    {
        0 => "",
        1 => " Your 1 changed file came with you.",
        _ => $" Your {changed:N0} changed files came with you."
    };

    private async Task UndoSwitchAsync(BranchSwitch switched)
    {
        var repository = Repository!;
        var done = await ChangeAsync(OperationKind.SwitchBranch, "Switching back…",
            token => Writer!.UndoSwitchAsync(repository, switched, token),
            "Cannot switch back. Check the repository, then try again.", "", Branches.Problem, refs: true);
        if (done) Tell(switched.Detached ? $"Back on commit {switched.From[..8]}." : $"Back on {switched.From}.");
    }

    private async Task DeleteMergedAsync()
    {
        if (Writer == null || Repository is not { } repository || _refs.Report.Base is not { } baseRef) return;
        var listed = _refs.Merged;
        if (listed.Count == 0) return;
        HideBar();
        IReadOnlyList<DeletedBranch> deleted = [];
        var done = await ChangeAsync(OperationKind.DeleteBranches, "Deleting merged branches…",
            async token => deleted = await Writer.DeleteMergedAsync(repository, baseRef, listed, token),
            "Cannot delete the merged branches. Check the list, then try again.", "", Branches.Problem);
        // Some can have gone even when a later one failed, and HEAD has not moved to show it.
        await LoadAsync(repository);
        if (!done) return;
        var kept = listed.Count - deleted.Count;
        var said = deleted.Count == 1 ? "Deleted 1 merged local branch."
            : $"Deleted {deleted.Count:N0} merged local branches.";
        if (kept > 0) said += $" Kept {kept:N0} that changed since the list was read.";
        if (deleted.Count == 0) Tell(said);
        else Offer(said, "Undo", () => RestoreBranchesAsync(deleted));
    }

    private async Task RestoreBranchesAsync(IReadOnlyList<DeletedBranch> deleted)
    {
        var repository = Repository!;
        IReadOnlyList<string> taken = [];
        var done = await ChangeAsync(OperationKind.RestoreBranches, "Restoring branches…",
            async token => taken = await Writer!.RestoreBranchesAsync(repository, deleted, token),
            "Cannot restore every branch. Check the list.", "", Branches.Problem);
        await LoadAsync(repository);
        if (!done) return;
        Tell(taken.Count == 0 ? "Restored the deleted branches."
            : $"Not restored, because the name is in use again: {string.Join(", ", taken)}.");
    }
}
