namespace RepoLark.Core;

// One entry of Git's stash list. Position is only its place in the list when it was read, and moves whenever another
// stash is made or removed. Id never does, so it is what a write is asked for by. Message is the subject Git gave the
// stash commit, such as "On main: Try the wide sidebar".
public sealed record StashEntry(string Id, int Position, string Message)
{
    // The commit it was made on.
    public string? Base { get; init; }
    // The commit that holds what was staged. Null for a commit that something else put in the list, which is no stash.
    public string? Index { get; init; }
    // The commit that holds the untracked files, if any were taken.
    public string? Untracked { get; init; }
    public DateTimeOffset? When { get; init; }

    public string Name => $"stash@{{{Position}}}";
    // Without a message of the user's, Git writes "WIP on main: 1234567 Subject of the commit".
    public string Title => Split() is { Named: true } parts ? parts.Text : Message;
    // Null when it was made without a branch, or when the message does not say.
    public string? Branch => Split() is { Branch: not "(no branch)" } parts ? parts.Branch : null;

    // A branch name has no colon.
    private (string Branch, string Text, bool Named)? Split()
    {
        foreach (var (start, named) in new[] { ("On ", true), ("WIP on ", false) })
            if (Message.StartsWith(start, StringComparison.Ordinal) && Message.IndexOf(": ", StringComparison.Ordinal) is > 0 and var end)
                return (Message[start.Length..end], Message[(end + 2)..], named);
        return null;
    }
}

// What a stash would take now, read from the status it holds. Problem says why Git should not be asked to.
public sealed record StashScope(RepositoryStatus Status)
{
    public string? Problem { get; init; }

    private static bool IsSubmodule(FileChange file) => file.IndexEntry?.StartsWith("160000 ", StringComparison.Ordinal) == true;

    public IReadOnlyList<FileChange> Tracked => Status.Files.Where(file => !file.Untracked && (file.Staged || !IsSubmodule(file))).ToArray();
    public IReadOnlyList<FileChange> Untracked => Status.Files.Where(file => file.Untracked && !file.Path.EndsWith('/')).ToArray();
    // Git leaves these where they are: another repository inside this one, and a submodule that is at another commit.
    public IReadOnlyList<string> Left => Status.Files.Except([.. Tracked, .. Untracked]).Select(file => file.Path).ToArray();

    // Why it cannot be done, or null when it can.
    public string? Blocked(bool untracked) => Problem != null ? Problem
        // Git does not count a submodule as a change worth stashing.
        : Tracked.Any(file => !IsSubmodule(file)) || untracked && Untracked.Count > 0 ? null
        : Untracked.Count > 0 ? "Only files that Git does not track have changed. Include them to stash them."
        : Tracked.Count > 0 || Left.Count > 0 ? "Git does not stash changes to submodules or to repositories inside this one, and there are no others."
        : "There is nothing to stash.";

    // Whether a stash would take the same files in the same state. What is written in them can differ.
    public bool Same(StashScope other, bool untracked) => (Problem, Status.Branch, Status.Head) == (other.Problem, other.Status.Branch, other.Status.Head)
        && Tracked.SequenceEqual(other.Tracked) && (!untracked || Untracked.SequenceEqual(other.Untracked));
}

// Message can be empty, and Git then writes one.
public sealed record StashRequest(StashScope Reviewed, bool Untracked, string Message);

// Stash is null when Git stopped before it made one, but not before it had changed something.
public sealed record StashMade(StashEntry? Stash)
{
    // What was reviewed and is not in the stash.
    public IReadOnlyList<string> Missing { get; init; } = [];
    // What is in the stash and still in the working tree as well, as Git stopped before it cleared it.
    public IReadOnlyList<string> Left { get; init; } = [];
    public string? Detail { get; init; }
    // Git ran, and what it did could not be read afterwards.
    public bool Unchecked { get; init; }
    public bool Done => Stash != null && Missing.Count == 0 && Left.Count == 0;
}

// What applying a stash to the current branch would do, worked out without touching the index or any file.
public sealed record StashPreview(StashEntry Stash, RepositoryStatus Status)
{
    public const int Limit = 200;

    // The files that change, those that conflict first, up to Limit.
    public IReadOnlyList<FileChange> Files { get; init; } = [];
    public int FileCount { get; init; }
    // The files that will conflict. Null when Git cannot tell in advance.
    public IReadOnlyList<string>? Conflicts { get; init; } = [];
    // Files with uncommitted changes that the stash changes too.
    public IReadOnlyList<string> Edited { get; init; } = [];
    // Untracked and ignored files where the stash would write.
    public IReadOnlyList<string> InTheWay { get; init; } = [];
    // How many files had staged changes that the branch does not have yet.
    public int Staged { get; init; }
    // Why those cannot be staged again, to follow "because". Null when they can, or there are none.
    public string? StagedProblem { get; init; }

    public bool RestoresStaged => Staged > 0 && StagedProblem == null;

    public string? Blocked => Status.Head == null ? "This branch has no commit to apply a stash to yet."
        : Edited.Count > 0 ? $"You have uncommitted changes in {MergeRules.Names(Edited)}, which the stash changes too. "
            + "Commit, stash or discard them first."
        : InTheWay.Count > 0 ? $"The stash would write over {MergeRules.Names(InTheWay)}, which "
            + $"{(InTheWay.Count == 1 ? "is" : "are")} already here. Move {(InTheWay.Count == 1 ? "it" : "them")} first."
        : null;

    public bool Same(StashPreview other) => Stash.Id == other.Stash.Id && (Status.Branch, Status.Head) == (other.Status.Branch, other.Status.Head)
        && FileCount == other.FileCount && Files.SequenceEqual(other.Files) && Edited.SequenceEqual(other.Edited)
        && InTheWay.SequenceEqual(other.InTheWay) && (Staged, StagedProblem) == (other.Staged, other.StagedProblem)
        && (Conflicts == null ? other.Conflicts == null : other.Conflicts != null && Conflicts.SequenceEqual(other.Conflicts));
}

public enum StashEnd
{
    Done,
    // Left in the files to be resolved. Nothing is in progress as far as Git is concerned.
    Conflicts,
    // Git stopped after it had changed some files.
    Partial,
    // Git ran, and what it did could not be read afterwards.
    Unchecked,
    // Applied, but still in the list, although it was to be removed.
    Kept
}

// The stash is still in the list, unless End is Done and it was popped. Undo is null when taking the changes out
// again would not restore exactly what was there. Detail is what Git said.
public sealed record StashApplied(StashEnd End, StashUndo? Undo = null)
{
    // Untracked files of the stash that Git did not put back.
    public IReadOnlyList<string> Missing { get; init; } = [];
    public string? Detail { get; init; }
}

// Where the changes were applied and what each path then held.
public sealed record StashUndo(StashEntry Stash, string Branch, string Head, IReadOnlyList<PathStamp> After);

public interface IStashReader
{
    // Every file in a stash. The code says what was staged, what was not and what was untracked, as in a status.
    Task<IReadOnlyList<FileChange>> StashFilesAsync(Repository trustedRoot, StashEntry stash, CancellationToken token);
    // The part of one of those files that was staged, and the part that was not. A null is a part it does not have.
    Task<(string? Staged, string? Unstaged)> StashDiffAsync(Repository trustedRoot, StashEntry stash, FileChange file,
        CancellationToken token, bool ignoreSpacing = false);
}

// Making a stash and bringing one back. Everything is checked against what the user reviewed right before it is
// written. A stash is never dropped unless all of it was applied first.
public interface IStasher
{
    Task<StashScope> PreviewStashAsync(Repository trustedRoot, CancellationToken token);
    // Throws RefusedException when the changes are not those reviewed or cannot be stashed, and GitException when Git
    // failed. Either way nothing was changed.
    Task<StashMade> StashAsync(Repository trustedRoot, StashRequest request, CancellationToken token);
    // Changes neither the index nor any file.
    Task<StashPreview> PreviewApplyAsync(Repository trustedRoot, StashEntry stash, CancellationToken token);
    // Applies exactly the reviewed stash, and with pop drops that same stash afterwards. Throws as above.
    Task<StashApplied> ApplyAsync(Repository trustedRoot, StashPreview reviewed, bool pop, CancellationToken token);
    // Takes the applied changes out again. A stash that is no longer in the list is put back first. Throws
    // UndoRefusedException, and changes nothing, when anything has changed since.
    Task UndoApplyAsync(Repository trustedRoot, StashUndo undo, CancellationToken token);
}
