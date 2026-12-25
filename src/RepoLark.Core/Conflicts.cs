namespace RepoLark.Core;

// What Git has stopped in the middle of. None with conflicted files is a stash that did not apply cleanly.
// Other is something RepoLark does not finish, such as applying patches. Unknown is Git's own record that
// something is part way through, without saying clearly what.
public enum GitOperation { None, Merge, Rebase, CherryPick, Revert, Other, Unknown }

// What has to wait while Git is stopped part way.
public static class OperationRules
{
    // Why a commit cannot be made yet, or null when it can. A merge with every file resolved is finished by
    // committing it, as in Git itself.
    public static string? BlocksCommit(GitOperation operation, bool unmerged) =>
        operation == GitOperation.Merge && !unmerged ? null : Blocked(operation, unmerged);

    // Why a checkout or pull cannot happen yet, or null when it can. Unmerged means a file still has a conflict.
    public static string? Blocked(GitOperation operation, bool unmerged) => operation switch
    {
        GitOperation.Merge => "Finish or abort the merge first.",
        GitOperation.Rebase => "Finish or abort the rebase first.",
        GitOperation.CherryPick => "Finish or abort the cherry-pick first.",
        GitOperation.Revert => "Finish or abort the revert first.",
        GitOperation.Other => "Finish or abort applying the patches first.",
        GitOperation.Unknown => "Git is part way through something. Run git status in a terminal first.",
        _ => unmerged ? "Resolve the conflicts first." : null
    };
}

// Git was found stopped part way just before a write, so nothing was changed.
public sealed class InterruptedException(string reason) : RefusedException(reason);

// Mine is the branch the user is on, or during a rebase their own commit. Theirs is the other one.
public enum ConflictSide { Mine, Theirs }

// A file that had a conflict. Markers counts the places still marked in it.
public sealed record ConflictFile(string Path, bool Resolved)
{
    public int Markers { get; init; }
    public bool Binary { get; init; }
    // Too long to look for markers in.
    public bool TooLarge { get; init; }
    // Unresolved, and not on disk. Staging it now accepts the deletion.
    public bool Missing { get; init; }
    // One side removed the file, so there is nothing to merge line by line.
    public bool MineDeleted { get; init; }
    public bool TheirsDeleted { get; init; }
}

// Theirs is the name to show for the other side.
public sealed record ConflictState(GitOperation Operation, string Theirs, IReadOnlyList<ConflictFile> Files)
{
    // Which commit of how many a rebase has stopped at.
    public int? Step { get; init; }
    public int? Steps { get; init; }
    public int Unresolved => Files.Count(file => !file.Resolved);

    public bool Equals(ConflictState? other) => other != null && Operation == other.Operation && Theirs == other.Theirs
        && Step == other.Step && Steps == other.Steps && Files.SequenceEqual(other.Files);
    public override int GetHashCode() => HashCode.Combine(Operation, Theirs, Files.Count);
}

// The change stopped on conflicts, which are left in place to be resolved. From is the branch the user
// was on before, when the change moved to another one.
public sealed class ConflictsException(string reason, string? from = null) : RefusedException(reason)
{
    public string? From { get; } = from;
}

// The file was changed by hand since the conflict, so taking a side would lose that work.
public sealed class EditedException(string path) : RefusedException($"{path} has been edited.");
