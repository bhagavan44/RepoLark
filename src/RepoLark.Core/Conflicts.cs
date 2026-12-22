namespace RepoLark.Core;

// What Git has stopped in the middle of. None with conflicted files is a stash that did not apply cleanly.
// Other is something RepoLark does not finish, such as applying patches.
public enum GitOperation { None, Merge, Rebase, CherryPick, Revert, Other }

// Mine is the branch the user is on, or during a rebase their own commit. Theirs is the other one.
public enum ConflictSide { Mine, Theirs }

// A file that had a conflict. Markers counts the places still marked in it.
public sealed record ConflictFile(string Path, bool Resolved)
{
    public int Markers { get; init; }
    public bool Binary { get; init; }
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
