using System.Text.RegularExpressions;

namespace RepoLark.Core;

// A working tree of the repository, as Git lists it.
public sealed partial record Worktree(string Path)
{
    // Null before the first commit, and for a bare repository.
    public string? Head { get; init; }
    // The full name of the branch it has checked out. Null when it is on a commit by itself.
    public string? Branch { get; init; }
    // The one the repository was made with, or the bare repository itself. Git never removes it.
    public bool IsMain { get; init; }
    public bool IsBare { get; init; }
    // The one that was asked.
    public bool IsCurrent { get; init; }
    public bool IsLocked { get; init; }
    public string? LockReason { get; init; }
    // Its folder, or the .git file in it, is not where Git last saw it.
    public bool IsMissing { get; init; }

    public string? BranchName => Branch?.StartsWith("refs/heads/", StringComparison.Ordinal) == true ? Branch["refs/heads/".Length..] : Branch;
    public string Name => System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Path)) is { Length: > 0 } name ? name : Path;
    // Made by RepoLark for one merge, and removed after it.
    public bool IsTemporary => MergeFolder().IsMatch(Name);

    [GeneratedRegex("^RepoLark-merge-[0-9a-f]{32}$")]
    private static partial Regex MergeFolder();
}

// A new working tree, and what it has checked out. Folder is where it goes, as a repository that checks each time that
// what is there belongs to the one it was made from.
public sealed record WorktreeRequest(Repository Folder, string Branch, string Commit)
{
    // Where a new branch starts. Null checks out a branch that is there, whose commit the user was shown.
    public BranchStart? NewFrom { get; init; }
    // Sets the start, a remote branch, as what the new branch pulls from and pushes to.
    public bool Follow { get; init; }
    // Looks at the folder with the working trees there are now, and throws when it cannot be used.
    public Action<IReadOnlyList<Worktree>>? Check { get; init; }
}

public sealed record AddedWorktree(Worktree Worktree)
{
    // False when following was asked for and did not work. Problem says why.
    public bool Follows { get; init; }
    // What Git or a hook said went wrong once the working tree was there. Null when nothing did.
    public string? Problem { get; init; }
    // Its files are not all as in the commit, as after a hook that changed some.
    public bool FilesDiffer { get; init; }
}

// Commits that only the commit a working tree is on leads to. They are kept before it goes.
public sealed record StrandedCommits(Commit Tip, int Count);

// What removing a working tree takes away.
public sealed record WorktreeRemoval(Worktree Worktree)
{
    // Why it cannot be removed, or null.
    public string? Blocked { get; init; }
    // Files and folders that Git ignores, which it would delete without a word. A folder ends in "/".
    public IReadOnlyList<string> Ignored { get; init; } = [];
    public StrandedCommits? Stranded { get; init; }

    public bool SameAs(WorktreeRemoval other) => Worktree == other.Worktree && Blocked == other.Blocked
        && Ignored.SequenceEqual(other.Ignored) && Stranded?.Tip.Id == other.Stranded?.Tip.Id;
}

public sealed record RemovedWorktree(RecoveryRef? Kept)
{
    // Git took it off its list, but could not delete everything in the folder.
    public bool FolderLeft { get; init; }
    public string? Detail { get; init; }
}

// Entries whose folder is gone. Each is taken off the list by itself, so no other goes with them.
public sealed record MissingWorktree(Worktree Worktree)
{
    public StrandedCommits? Stranded { get; init; }
}

public sealed record ClearedWorktrees(IReadOnlyList<Worktree> Cleared, int Kept)
{
    // Why the rest was left. Null when all are gone.
    public string? Problem { get; init; }
    public string? Detail { get; init; }
}

// Git could not finish, and something it or RepoLark made is still there. The message names it.
public sealed class WorktreeLeftException(string message, string detail) : GitException(message, detail);

public interface IWorktreeReader
{
    // The main one first. Throws InvalidDataException when Git's list cannot be read for certain.
    Task<IReadOnlyList<Worktree>> WorktreesAsync(Repository trustedRoot, CancellationToken token);
}

public interface IWorktreeEditor
{
    // Makes the branch when it is new, then the working tree. The token only counts until Git starts, since a stop
    // after that would leave half of it. A failure leaves nothing behind, or throws WorktreeLeftException.
    Task<AddedWorktree> AddWorktreeAsync(Repository trustedRoot, WorktreeRequest request, CancellationToken token);
    // Folder is the working tree to remove, by the path Git lists. It is only read when it can be removed at all.
    Task<WorktreeRemoval> PreviewRemoveWorktreeAsync(Repository trustedRoot, Repository folder, CancellationToken token);
    // Looks again first, and refuses when anything is not as reviewed. Never forces Git. Its branch stays.
    Task<RemovedWorktree> RemoveWorktreeAsync(Repository trustedRoot, Repository folder, WorktreeRemoval reviewed, bool ignoredToo,
        CancellationToken token);
    Task<IReadOnlyList<MissingWorktree>> MissingWorktreesAsync(Repository trustedRoot, CancellationToken token);
    // Clears exactly these entries, and never one that is locked or whose folder is back.
    Task<ClearedWorktrees> ClearWorktreesAsync(Repository trustedRoot, IReadOnlyList<MissingWorktree> reviewed, CancellationToken token);
}

public static partial class WorktreeNames
{
    private const int Longest = 100;

    // A folder name such as orchard-feature-login, that every system can have.
    public static string Propose(string repository, string? branch)
    {
        if (repository.EndsWith(".git", StringComparison.OrdinalIgnoreCase) && repository.Length > 4) repository = repository[..^4];
        var name = new string($"{repository}-{branch}".Select(c =>
            char.IsControl(c) || char.IsWhiteSpace(c) || char.IsSurrogate(c) || c == '\uFFFD' || "/\\:*?\"<>|'`$&;%#".Contains(c) ? '-' : c).ToArray());
        name = Repeated().Replace(name, "-").Trim('-', '.', ' ');
        if (name.Length > Longest) name = name[..Longest].TrimEnd('-', '.', ' ');
        return name.Length == 0 ? "worktree" : name;
    }

    [GeneratedRegex("-{2,}")]
    private static partial Regex Repeated();
}
