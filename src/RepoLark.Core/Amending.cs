namespace RepoLark.Core;

// The latest commit and what amending it now would give, worked out without changing anything. Branch is the full ref
// name, or null when HEAD is detached. Commit has the full IDs of the commit and its parents.
public sealed record AmendPreview(string? Branch, Commit Commit, string Message)
{
    // The most files listed.
    public const int Limit = 200;

    // What is staged on top of the commit. None means that only the message can change.
    public IReadOnlyList<FileChange> Staged { get; init; } = [];
    // Tells one staged content from another, given the same commit.
    public string StagedKey { get; init; } = "";
    // What the new commit changes against its first parent, up to Limit. Null when Git could not list it.
    public IReadOnlyList<FileChange>? Files { get; init; } = [];
    public int FileCount { get; init; }
    // The remote branches that had the commit when they were last fetched. Null when Git could not tell.
    public IReadOnlyList<string>? Remotes { get; init; } = [];

    public bool MayBeShared => Remotes is not { Count: 0 };
}

// Replace the reviewed commit. ShareConfirmed is set once the user was told that a remote may have it, and went on.
public sealed record AmendRequest(AmendPreview Reviewed, string Message, bool ShareConfirmed);

// Commit is null when it was made and could not be read back. Kept holds the old commit, and is null when Git made the
// very same commit again. Undo is null when moving the branch back would not restore what was there.
public sealed record AmendResult(string? Commit, RecoveryRef? Kept, CommitUndo? Undo = null)
{
    // The commit does not hold what was reviewed, as when a hook staged something else.
    public bool FilesDiffer { get; init; }
    // It does not stand where the old one stood, as when a hook committed on top.
    public bool ParentsDiffer { get; init; }
    // Git was stopped or failed after the commit was made.
    public bool Interrupted { get; init; }
    // What Git said then.
    public string? Detail { get; init; }
}

public static class AmendRules
{
    // Why the message cannot be written, or null when it can. A commit without changes is only kept as one.
    public static string? Blocked(AmendPreview preview, string message) =>
        string.IsNullOrWhiteSpace(message) ? "Add a summary first."
        : preview is { Staged.Count: 0 } && message == preview.Message ? "Nothing would change. Edit the message or stage files first."
        : preview is { Staged.Count: > 0, Files.Count: 0, Commit.Parents.Length: < 2 }
            ? "What is staged takes back everything in this commit, so nothing would be left of it."
        : null;
}

// The amend failed or was stopped, and what the branch holds now does not say whether it was made. Kept still holds the old commit.
public sealed class AmendUnknownException(RecoveryRef kept, string detail)
    : GitException("Whether the commit was amended is not known.", detail)
{
    public RecoveryRef Kept { get; } = kept;
}

// Replacing the latest commit with a new one. Nothing here touches a remote.
public interface ICommitAmender
{
    // Throws RefusedException with the reason when the latest commit cannot be amended now.
    Task<AmendPreview> PreviewAmendAsync(Repository trustedRoot, CancellationToken token);
    // Keeps the old commit under a recovery ref, then amends exactly what was reviewed, with hooks and signing as Git
    // is set up. Throws RefusedException, and changes nothing, when the branch, the commit, what is staged or the
    // remote branches that have it are not as reviewed. Throws RecoveryException, and changes nothing, when the old
    // commit cannot be kept, and AmendUnknownException when nobody can say what happened. Any other failure or
    // cancellation means that the commit is still the old one.
    Task<AmendResult> AmendAsync(Repository trustedRoot, AmendRequest request, CancellationToken token);
}
