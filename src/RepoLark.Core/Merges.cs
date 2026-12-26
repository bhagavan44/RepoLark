namespace RepoLark.Core;

// What merging one commit into another would do, worked out without touching the index or any file.
public sealed record MergePreview(BranchComparison Comparison, Commit Ours, Commit Theirs)
{
    public const int Limit = 200;

    // Without commits of its own, a branch only moves forward. Otherwise a merge commit is made.
    public bool FastForward => Comparison.Relation == BranchRelation.Behind;
    public bool Possible => Comparison.Relation is BranchRelation.Behind or BranchRelation.Diverged;
    // The files that change on this side, those that conflict first, up to Limit. Null when Git could not list them.
    public IReadOnlyList<FileChange>? Files { get; init; } = [];
    public int FileCount { get; init; }
    // The files that will conflict. Null when Git cannot tell in advance.
    public IReadOnlyList<string>? Conflicts { get; init; } = [];
    // Untracked and ignored files where the merge would write.
    public IReadOnlyList<string> InTheWay { get; init; } = [];
}

// Merge Source, a branch the user reviewed at that commit, into the branch Into, which was at Head.
public sealed record MergeRequest(BranchStart Source, string Into, string Head)
{
    // Says what was merged into what, as Git's own message does.
    public string Message => $"Merge {(Source.CanFollow ? "remote-tracking branch" : "branch")} '{Source.Name}' into {Into}";
}

public enum MergeEnd
{
    Done,
    Conflicts,
    // Everything was merged, but a hook or a setting kept Git from making the commit. The merge is still in progress.
    Stopped
}

// Undo is null when moving the branch back would not restore what was there. Detail is what Git said when it stopped.
public sealed record MergeResult(MergeEnd End, MergeUndo? Undo = null)
{
    public string? Detail { get; init; }
}

// The branch, by its full name, and where it was before and after the merge. Remotes lists the remote branches that
// had the result already.
public sealed record MergeUndo(string Branch, string Before, string After, string Remotes);

// What aborting would throw away. Blocked says why it cannot put everything back, and is null when it can.
public sealed record AbortPreview(GitOperation Operation, string? Blocked, IReadOnlyList<string> Resolved,
    IReadOnlyList<string> Edited)
{
    public bool LosesNothing => Resolved.Count == 0 && Edited.Count == 0;

    public bool Equals(AbortPreview? other) => other != null && Operation == other.Operation && Blocked == other.Blocked
        && Resolved.SequenceEqual(other.Resolved) && Edited.SequenceEqual(other.Edited);
    public override int GetHashCode() => HashCode.Combine(Operation, Blocked, Resolved.Count, Edited.Count);
}

public static class MergeRules
{
    // Why the reviewed merge cannot be made now, or null when it can. Uncommitted are the local changes that Git tracks.
    public static string? Blocked(MergePreview preview, string from, string into, IReadOnlyList<FileChange> uncommitted)
    {
        if (preview.Comparison.Relation == BranchRelation.Unrelated)
            return $"{from} and {into} share no commit, so RepoLark does not combine them.";
        if (!preview.Possible) return $"{into} already has every commit of {from}.";
        if (uncommitted.Count > 0)
            return $"You have uncommitted changes in {Names(uncommitted.Select(file => file.Path).ToArray())}. "
                + "Commit or discard them first, so that the merge can be undone.";
        return InTheWay(preview.InTheWay);
    }

    public static string? InTheWay(IReadOnlyList<string> files) => files.Count == 0 ? null
        : $"The merge would write over {Names(files)}, which Git does not track. Move {(files.Count == 1 ? "it" : "them")} first.";

    public static string Names(IReadOnlyList<string> files)
    {
        const int most = 3;
        return string.Join(", ", files.Take(most)) + (files.Count > most ? $" and {files.Count - most:N0} more" : "");
    }
}

// Merging a reviewed commit into the current branch. Nothing here touches a remote, squashes or uses force.
public interface IBranchMerger
{
    // Compares two commits by full ID and looks for files in the way. Changes neither the index nor any file.
    Task<MergePreview> PreviewMergeAsync(Repository trustedRoot, string ours, string theirs, CancellationToken token);
    // Merges exactly the reviewed commit. Throws RefusedException, and changes nothing, when either branch moved, or
    // the index and the files Git tracks are not clean. Hooks run. What stops the merge part way is left in place.
    Task<MergeResult> MergeAsync(Repository trustedRoot, MergeRequest request, CancellationToken token);
    // Moves the branch back. Throws RefusedException, and changes nothing, when that would not restore what was there.
    Task UndoMergeAsync(Repository trustedRoot, MergeUndo undo, CancellationToken token);
    Task<AbortPreview> PreviewAbortAsync(Repository trustedRoot, CancellationToken token);
}
