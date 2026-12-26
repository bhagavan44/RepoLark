using RepoLark.Core;

namespace RepoLark.Desktop;

// How operations read in the status bar and the activity list.
internal static class OperationText
{
    public static string Title(OperationKind kind) => kind switch
    {
        OperationKind.Stage => "Stage",
        OperationKind.Unstage => "Unstage",
        OperationKind.Commit => "Commit",
        OperationKind.UndoCommit => "Undo commit",
        OperationKind.Amend => "Amend commit",
        OperationKind.UndoAmend => "Undo amend",
        OperationKind.Reset => "Reset",
        OperationKind.UndoReset => "Undo reset",
        OperationKind.EditCommits => "Edit commits",
        OperationKind.UndoEditCommits => "Undo edited commits",
        OperationKind.SaveCopy => "Save a copy",
        OperationKind.Discard => "Discard",
        OperationKind.RestoreDiscarded => "Restore changes",
        OperationKind.RemoveRecovery => "Remove kept commit",
        OperationKind.CreateStash => "Stash changes",
        OperationKind.ApplyStash => "Apply stash",
        OperationKind.PopStash => "Pop stash",
        OperationKind.UndoStash => "Undo applied stash",
        OperationKind.SwitchBranch => "Switch branch",
        OperationKind.CreateBranch => "Create branch",
        OperationKind.RemoveBranch => "Undo new branch",
        OperationKind.DeleteBranches => "Delete merged branches",
        OperationKind.RestoreBranches => "Restore branches",
        OperationKind.RenameBranch => "Rename branch",
        OperationKind.DeleteBranch => "Delete branch",
        OperationKind.CreateTag => "Create tag",
        OperationKind.DeleteTag => "Delete tag",
        OperationKind.RestoreTag => "Restore tag",
        OperationKind.Merge => "Merge",
        OperationKind.UndoMerge => "Undo merge",
        OperationKind.CherryPick => "Cherry-pick",
        OperationKind.UndoCherryPick => "Undo cherry-pick",
        OperationKind.Revert => "Revert",
        OperationKind.Resolve => "Resolve conflict",
        OperationKind.Finish => "Finish",
        OperationKind.Abort => "Abort",
        OperationKind.Fetch => "Fetch",
        OperationKind.Pull => "Pull",
        OperationKind.Push => "Push",
        OperationKind.Publish => "Publish branch",
        OperationKind.ReplaceCommits => "Replace commits",
        OperationKind.MergeStage => "Merge and push",
        OperationKind.Clone => "Clone",
        OperationKind.CreateRepository => "New repository",
        OperationKind.AddRemote => "Add remote",
        OperationKind.RenameRemote => "Rename remote",
        OperationKind.ChangeRemote => "Change remote address",
        OperationKind.RemoveRemote => "Remove remote",
        OperationKind.AddWorktree => "Add worktree",
        OperationKind.RemoveWorktree => "Remove worktree",
        OperationKind.ClearWorktrees => "Clear missing worktrees",
        OperationKind.UpdateSubmodule => "Update submodule",
        OperationKind.CreatePullRequest => "Create pull request",
        _ => kind.ToString()
    };

    public static string Progress(OperationEvent now)
    {
        var doing = now.Kind switch
        {
            OperationKind.Stage => "Staging",
            OperationKind.Unstage => "Unstaging",
            OperationKind.Commit => "Committing",
            OperationKind.UndoCommit => "Undoing the commit",
            OperationKind.Amend => "Amending the commit",
            OperationKind.UndoAmend => "Undoing the amend",
            OperationKind.Reset => "Resetting",
            OperationKind.UndoReset => "Undoing the reset",
            OperationKind.EditCommits => "Editing the commits",
            OperationKind.UndoEditCommits => "Undoing the edited commits",
            OperationKind.SaveCopy => "Saving a copy",
            OperationKind.Discard => "Discarding",
            OperationKind.RestoreDiscarded => "Restoring",
            OperationKind.RemoveRecovery => "Removing the kept commit",
            OperationKind.CreateStash => "Stashing",
            OperationKind.ApplyStash => "Applying the stash",
            OperationKind.PopStash => "Popping the stash",
            OperationKind.UndoStash => "Undoing the applied stash",
            OperationKind.SwitchBranch => "Switching branch",
            OperationKind.CreateBranch => "Creating the branch",
            OperationKind.RemoveBranch => "Removing the new branch",
            OperationKind.DeleteBranches => "Deleting merged branches",
            OperationKind.RestoreBranches => "Restoring branches",
            OperationKind.RenameBranch => "Renaming the branch",
            OperationKind.DeleteBranch => "Deleting the branch",
            OperationKind.CreateTag => "Creating the tag",
            OperationKind.DeleteTag => "Deleting the tag",
            OperationKind.RestoreTag => "Restoring the tag",
            OperationKind.Merge => "Merging",
            OperationKind.UndoMerge => "Undoing the merge",
            OperationKind.CherryPick => "Cherry-picking",
            OperationKind.UndoCherryPick => "Undoing the cherry-pick",
            OperationKind.Revert => "Reverting",
            OperationKind.Resolve => "Resolving",
            OperationKind.Finish => "Finishing",
            OperationKind.Abort => "Aborting",
            OperationKind.Fetch => "Fetching",
            OperationKind.Pull => "Pulling",
            OperationKind.Push => "Pushing",
            OperationKind.Publish => "Publishing the branch",
            OperationKind.ReplaceCommits => "Replacing the commits",
            OperationKind.MergeStage => "Merging and pushing",
            OperationKind.Clone => "Cloning",
            OperationKind.AddRemote => "Adding the remote",
            OperationKind.RenameRemote => "Renaming the remote",
            OperationKind.ChangeRemote => "Changing the address",
            OperationKind.RemoveRemote => "Removing the remote",
            OperationKind.AddWorktree => "Adding the worktree",
            OperationKind.RemoveWorktree => "Removing the worktree",
            OperationKind.ClearWorktrees => "Clearing missing worktrees",
            OperationKind.UpdateSubmodule => "Updating the submodule",
            OperationKind.CreatePullRequest => "Creating the pull request",
            _ => Title(now.Kind)
        };
        if (now.Canceling) return "Canceling…";
        return now.Progress is { } progress ? $"{doing}: {Step(progress).ToLowerInvariant()}" : $"{doing}…";
    }

    public static string Step(OperationProgress progress) => (progress.Step switch
    {
        OperationStep.Counting => "Counting objects",
        OperationStep.Compressing => "Compressing objects",
        OperationStep.Receiving => "Receiving objects",
        OperationStep.Resolving => "Resolving deltas",
        OperationStep.Writing => "Writing objects",
        _ => "Updating files"
    }) + $", {progress.Done:N0} of {progress.Total:N0}";

    public static string State(OperationEvent now) => now switch
    {
        { Canceling: true } => "Canceling",
        { State: OperationState.Queued } => "Waiting",
        { State: OperationState.Running } => "Running",
        { State: OperationState.Succeeded } => "Done",
        { State: OperationState.Canceled } => "Canceled",
        { State: OperationState.Uncertain } => "Outcome unknown",
        { Cause: OperationCause.Skipped } => "Skipped",
        { Cause: OperationCause.Conflicts } => "Stopped on conflicts",
        _ => "Failed"
    };

    public static string Elapsed(TimeSpan time) => time.TotalSeconds < 1 ? "under 1 s"
        : time.TotalMinutes < 1 ? $"{(int)time.TotalSeconds} s" : $"{(int)time.TotalMinutes} min {time.Seconds} s";

    // What to look at, in words that are fixed here. What Git said stays beside the action that failed.
    public static string? Advice(OperationEvent now) => now.State switch
    {
        OperationState.Uncertain => $"It was stopped part way and may have taken effect. {Check(now.Kind)}",
        OperationState.Canceled when !now.Began => "It had not started. Nothing was changed.",
        OperationState.Canceled => now.Kind switch
        {
            OperationKind.Fetch => "Remote branches may be partly up to date. Your branches and files were not touched.",
            OperationKind.Pull => "Your branch was not moved. Remote branches may be up to date already.",
            OperationKind.Clone or OperationKind.CreateRepository => "Nothing was left behind.",
            OperationKind.UpdateSubmodule => "Its files were not touched. What was already fetched can still be there.",
            _ => "Nothing was changed."
        },
        // Nothing here is about Git or the files.
        OperationState.Failed when now.Kind == OperationKind.CreatePullRequest => now.Cause switch
        {
            OperationCause.SignIn => "Connect the account again under Hosts in Settings. Then try again.",
            OperationCause.Offline => "The host did not answer, and lists no such pull request. Check the pull requests before trying again.",
            OperationCause.Refused => "The host refused it. Your commits are published as before. See the notice in the repository.",
            OperationCause.Changed => "The branch was not as reviewed, or there is a pull request for it already. Nothing was created.",
            _ => Check(now.Kind)
        },
        OperationState.Failed => now.Cause switch
        {
            OperationCause.SignIn => "Sign in through Git, or fetch this repository by itself to be asked. Then try again.",
            OperationCause.Offline => "The remote cannot be reached. Check the connection and the address of the remote.",
            OperationCause.Refused => "The remote refused the push. Your commits are still on this computer. See the notice in the repository.",
            OperationCause.Conflicts when now.Kind is OperationKind.ApplyStash or OperationKind.PopStash =>
                "Open the repository and resolve the conflicts. The stash is still in the list.",
            OperationCause.Conflicts => "Open the repository and resolve the conflicts, or abort.",
            OperationCause.Unfinished => "A merge, rebase or pick is unfinished. Finish or abort it in the repository first.",
            OperationCause.Changed => "The repository was not as expected, so RepoLark stopped. Refresh it and review it first.",
            OperationCause.Skipped => "The repository was not ready to pull. Open it to see its branch and changes.",
            OperationCause.Access => "RepoLark could not read or write there. Check access to the folder.",
            _ => Check(now.Kind)
        },
        _ => null
    };

    internal static string Check(OperationKind kind) => kind switch
    {
        OperationKind.Stage or OperationKind.Unstage => "Check which files are staged before trying again.",
        OperationKind.Commit or OperationKind.UndoCommit => "Check History for the commit before trying again.",
        OperationKind.Amend or OperationKind.UndoAmend =>
            "Check History for the latest commit before trying again. The old one is under Recover lost commits.",
        OperationKind.Reset or OperationKind.UndoReset =>
            "Check History and Changes before trying again. The commit the branch was at is under Recover lost commits.",
        OperationKind.EditCommits or OperationKind.UndoEditCommits =>
            "Check History and any conflicts before trying again. The commit the branch was at is under Recover lost commits.",
        OperationKind.Discard or OperationKind.RestoreDiscarded or OperationKind.SaveCopy =>
            "Check the file before trying again. RepoLark keeps a copy of discarded work when it can.",
        OperationKind.RemoveRecovery => "Check what RepoLark keeps under Recover commits before trying again.",
        OperationKind.CreateStash or OperationKind.ApplyStash or OperationKind.PopStash or OperationKind.UndoStash =>
            "Check both Changes and Stashes before trying again.",
        OperationKind.SwitchBranch or OperationKind.CreateBranch or OperationKind.RemoveBranch =>
            "Check the current branch and your changes before trying again.",
        OperationKind.DeleteBranches or OperationKind.RestoreBranches or OperationKind.RenameBranch or OperationKind.DeleteBranch
            or OperationKind.CreateTag or OperationKind.DeleteTag or OperationKind.RestoreTag =>
            "Check the list in Branches before trying again.",
        OperationKind.CherryPick or OperationKind.UndoCherryPick or OperationKind.Revert or OperationKind.Resolve
            or OperationKind.Finish or OperationKind.Abort or OperationKind.Merge or OperationKind.UndoMerge =>
            "Check the current branch, History and any conflicts before trying again.",
        OperationKind.Fetch or OperationKind.Pull => "Open the repository and check its remote and branch before trying again.",
        OperationKind.Push or OperationKind.Publish or OperationKind.ReplaceCommits or OperationKind.MergeStage =>
            "Fetch, then compare with the remote branch before trying again.",
        OperationKind.AddRemote or OperationKind.RenameRemote or OperationKind.ChangeRemote or OperationKind.RemoveRemote =>
            "Check the remotes in Branches before trying again.",
        OperationKind.AddWorktree or OperationKind.RemoveWorktree or OperationKind.ClearWorktrees =>
            "Check the worktrees in Branches, and the folder, before trying again.",
        OperationKind.UpdateSubmodule => "Check the submodule in Branches before trying again.",
        OperationKind.CreatePullRequest => "Check the pull requests on the host before trying again.",
        OperationKind.Clone => "Check the address and the folder before trying again.",
        _ => "Check the folder before trying again."
    };
}
