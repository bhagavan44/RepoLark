namespace RepoLark.Core;

// What a reset does besides moving the branch.
public enum ResetMode
{
    // Leaves what is staged and the files alone.
    Soft,
    // Makes what is staged match the commit, and leaves the files alone.
    Mixed,
    // Makes both match the commit.
    Hard
}

// The first files of a list, and how many there are.
public sealed record ResetFiles(IReadOnlyList<FileChange> First, int Count)
{
    public const int Limit = 200;

    public static ResetFiles Of(IReadOnlyList<FileChange> all) => new(all.Take(Limit).ToArray(), all.Count);
}

// What resetting to a commit would do in each mode, worked out without changing anything. Branch is the full ref name,
// or null when HEAD is detached. Commits has what leaves the branch on our side, and what comes in on theirs.
public sealed record ResetPreview(string? Branch, Commit Head, Commit Target, BranchComparison Commits)
{
    // How many of the commits that leave were on a remote branch at the last fetch. Null when Git could not tell.
    public int? Pushed { get; init; } = 0;

    // The uncommitted changes to files that Git tracks. Unstaged is null when Git could not list them.
    public IReadOnlyList<FileChange> Staged { get; init; } = [];
    public IReadOnlyList<FileChange>? Unstaged { get; init; } = [];
    // Tell one staged or unstaged content from another, given the same commit. FilesKey is null when nobody can.
    public string StagedKey { get; init; } = "";
    public string? FilesKey { get; init; } = "";

    // What is staged after a soft reset, what is changed and not staged after a mixed one, and what a hard one changes
    // on disk. Null when Git could not list it.
    public ResetFiles? StagedAfter { get; init; } = new([], 0);
    public ResetFiles? UnstagedAfter { get; init; } = new([], 0);
    public ResetFiles? Written { get; init; } = new([], 0);

    // The changes that a hard reset throws away, by where they are. What the target has as well is not lost.
    public IReadOnlyList<FileChange> LostStaged { get; init; } = [];
    public IReadOnlyList<FileChange> LostUnstaged { get; init; } = [];
    // Untracked and ignored files where a hard reset would write.
    public IReadOnlyList<string> InTheWay { get; init; } = [];
    // Why nobody can say for certain what a hard reset would do, or null.
    public string? Uncertain { get; init; }
    // Whether the index holds more than its content, such as files only announced, which no reset brings back.
    public bool IndexHasMarks { get; init; }

    public bool Loses => LostStaged.Count + LostUnstaged.Count > 0;
    public bool Clean => Staged.Count == 0 && Unstaged is { Count: 0 } && !IndexHasMarks;
}

// Reset to the reviewed commit. LossConfirmed is set once the user was told which changes a hard reset throws away, and
// went on.
public sealed record ResetRequest(ResetPreview Reviewed, ResetMode Mode, bool LossConfirmed);

// Where the branch was and is. StagedKey is what was staged on Before.
public sealed record ResetUndo(ResetMode Mode, string? Branch, string Before, string After, string StagedKey);

// Kept holds the commit the branch was at. Undo is null when going back would not restore exactly what was there.
public sealed record ResetResult(RecoveryRef Kept, ResetUndo? Undo)
{
    // After a hard reset, Git still lists changes, as when a filter writes a file in another way than it was committed.
    public bool FilesDiffer { get; init; }
    // Git failed after everything was done. Detail is what it said.
    public bool Interrupted { get; init; }
    public string? Detail { get; init; }
}

public static class ResetRules
{
    // Why the reviewed reset cannot be made in this mode, or null when it can.
    public static string? Blocked(ResetPreview preview, ResetMode mode)
    {
        var moves = preview.Head.Id != preview.Target.Id;
        return mode switch
        {
            ResetMode.Soft => moves ? null : "This is the commit you are on, so nothing would change.",
            ResetMode.Mixed => moves || preview.Staged.Count > 0 || preview.IndexHasMarks ? null
                : "This is the commit you are on and nothing is staged, so nothing would change.",
            _ => preview.Uncertain is { } uncertain ? uncertain
                : preview.InTheWay.Count > 0 ? InTheWay(preview.InTheWay)
                : moves || !preview.Clean ? null
                : "This is the commit you are on and no file is changed, so nothing would change."
        };
    }

    public static string InTheWay(IReadOnlyList<string> files) =>
        $"The reset would write over {MergeRules.Names(files)}, which Git does not track. Move {(files.Count == 1 ? "it" : "them")} first.";

    // The one that keeps the most and still does something. Never the one that writes to files.
    public static ResetMode Suggested(ResetPreview preview) =>
        Blocked(preview, ResetMode.Soft) != null && Blocked(preview, ResetMode.Mixed) == null ? ResetMode.Mixed : ResetMode.Soft;
}

// The reset stopped part way, or nobody can say what it did. Kept still holds the commit the branch was at.
public sealed class ResetUnknownException(RecoveryRef kept, bool? moved, string detail)
    : GitException("The reset did not finish as reviewed.", detail)
{
    public RecoveryRef Kept { get; } = kept;
    // Whether the branch is at the target now. Null when it is at neither commit, or cannot be read.
    public bool? Moved { get; } = moved;
}

// Moving the current branch to another commit. Nothing here touches a remote or another branch.
public interface IResetter
{
    // Takes the full ID of a commit. Throws RefusedException with the reason when nothing can be reset now.
    Task<ResetPreview> PreviewResetAsync(Repository trustedRoot, string target, CancellationToken token);
    // Keeps the commit the branch is at under a recovery ref, then resets as reviewed. Once Git has started it is not
    // stopped. Throws RefusedException, and changes nothing, when the branch, what is staged or, for a hard reset, the
    // changed files are not as reviewed. Throws RecoveryException, and changes nothing, when the commit cannot be
    // kept, and ResetUnknownException when only a part was done. After any other failure everything is as it was.
    Task<ResetResult> ResetAsync(Repository trustedRoot, ResetRequest request, CancellationToken token);
    // Throws RefusedException, and changes nothing, when that would not restore exactly what was there.
    Task UndoResetAsync(Repository trustedRoot, ResetUndo undo, CancellationToken token);
}
