namespace RepoLark.Core;

public sealed record FileChange(string Path, string Code, string? OriginalPath = null)
{
    // Lines a commit added and removed. Null for a binary file, and for changes not yet committed.
    public int? Added { get; init; }
    public int? Removed { get; init; }
    // The mode and object Git holds in the index, so that a change to staged content can be told apart.
    public string? IndexEntry { get; init; }
    public bool Conflict => Code is "DD" or "AU" or "UD" or "UA" or "DU" or "AA" or "UU";
    public bool Staged => !Conflict && Code[0] is not ('.' or '?');
    public bool Unstaged => !Conflict && Code[1] is not ('.' or '?');
    public bool Untracked => Code == "??";
    public string State => Conflict ? "Conflict" : Untracked ? "Untracked" :
        Staged && Unstaged ? "Staged + edits" : Staged ? "Staged" : "Unstaged";
    public string Action => Conflict ? "Unmerged" : Untracked ? "New" : Describe(Staged ? Code[0] : Code[1]);

    // A file edited after staging has a different action on each side.
    public string StagedAction => Staged ? Describe(Code[0]) : Action;
    public string UnstagedAction => Unstaged ? Describe(Code[1]) : Action;

    private static string Describe(char code) => code switch
    {
        'M' => "Modified",
        'T' => "Type changed",
        'A' => "Added",
        'D' => "Deleted",
        'R' => "Renamed",
        'C' => "Copied",
        _ => "Changed"
    };

    public string DisplayPath => OriginalPath is null ? Path : $"{OriginalPath} → {Path}";
    // Git uses forward slashes on every platform. A backslash can be part of a name.
    private int NameStart => Path.AsSpan().TrimEnd('/').LastIndexOf('/') + 1;
    public string FileName => Path[NameStart..];
    public string PathContext => OriginalPath is null ? Path[..NameStart] :
        NameStart == 0 ? $"(from {OriginalPath})" : $"{Path[..NameStart]} (from {OriginalPath})";
}

public sealed record RepositoryStatus(string Branch, string Tracking, IReadOnlyList<FileChange> Files, string? Head = null)
{
    // Counts use local tracking refs. They are null without an upstream, or when the upstream branch is gone.
    public string? Upstream { get; init; }
    public int? Ahead { get; init; }
    public int? Behind { get; init; }

    // Whether a commit would still take the same content to the same place.
    public bool SameStagedAs(RepositoryStatus other)
    {
        static IEnumerable<(string, char, string?, string?)> Staged(RepositoryStatus status) => status.Files
            .Where(f => f.Staged).Select(f => (f.Path, f.Code[0], f.OriginalPath, f.IndexEntry)).Order();
        return Branch == other.Branch && Head == other.Head && Staged(this).SequenceEqual(Staged(other));
    }

    public string Summary => Files.Count == 0 ? "Working tree clean" :
        $"{Files.Count(f => f.Staged)} staged    {Files.Count(f => f.Unstaged)} unstaged    " +
        $"{Files.Count(f => f.Code == "??")} untracked    " +
        (Files.Count(f => f.Conflict) switch { 1 => "1 conflict", var count => $"{count} conflicts" });
}

// What the repository lists show without opening the repository.
public sealed record RepositorySummary(RepositoryStatus Status, string? RemoteHost, DateTimeOffset? LastCommit);

public interface IRepositoryReader
{
    Task<RepositorySummary> SummaryAsync(Repository trustedRoot, CancellationToken token);
    // An untracked file is all added lines. Otherwise staged compares the index with HEAD, and unstaged the worktree
    // with the index. A diff that ignores spacing is for reading only: it cannot be applied.
    Task<string> WorkingDiffAsync(Repository trustedRoot, FileChange file, bool staged, CancellationToken token,
        bool ignoreSpacing = false);
    Task<RepositoryRefs> RefsAsync(Repository trustedRoot, CancellationToken token);
    Task<BranchReport> BranchesAsync(Repository trustedRoot, CancellationToken token);
    Task<string> CommitDiffAsync(Repository trustedRoot, Commit commit, FileChange file, CancellationToken token,
        string? baseId = null, bool ignoreSpacing = false);
    Task<IReadOnlyList<FileChange>> CommitFilesAsync(Repository trustedRoot, Commit commit, CancellationToken token,
        string? baseId = null);
    Task<HistoryPage> HistoryAsync(Repository trustedRoot, string head, int skip, CancellationToken token);
    // The commits reachable from upstream and not from head, newest first, up to IncomingLimit.
    Task<IReadOnlyList<Commit>> IncomingAsync(Repository trustedRoot, string head, string upstream, CancellationToken token);
    const int IncomingLimit = 100;
    Task<RepositoryStatus> ReadAsync(Repository trustedRoot, CancellationToken token);
    // Null when nothing is stopped part way and no file has a conflict.
    Task<ConflictState?> ConflictsAsync(Repository trustedRoot, CancellationToken token);
}

// Changes to a repository the user has trusted. Each call is made once, and hooks run as they would from Git itself.
public interface IRepositoryWriter
{
    Task StageAsync(Repository trustedRoot, IReadOnlyList<FileChange> files, CancellationToken token);
    Task UnstageAsync(Repository trustedRoot, IReadOnlyList<FileChange> files, CancellationToken token);
    // Move one hunk of the unstaged diff into the index, or one of the staged diff out of it. Throws
    // StaleDiffException when the file no longer has that hunk, and changes nothing.
    Task StageHunkAsync(Repository trustedRoot, FileChange file, DiffHunk hunk, CancellationToken token);
    Task UnstageHunkAsync(Repository trustedRoot, FileChange file, DiffHunk hunk, CancellationToken token);
    // Returns how to take the commit back, or null when moving the branch back would not do that.
    Task<CommitUndo?> CommitAsync(Repository trustedRoot, string message, CancellationToken token);
    // Takes the commit back and stages its changes again. Throws UndoRefusedException, and changes nothing,
    // when the branch has moved or the commit was pushed.
    Task UndoCommitAsync(Repository trustedRoot, CommitUndo undo, CancellationToken token);
    // Switches to the local branch and commits a copy of the commit there. Throws RefusedException, and leaves
    // the repository as it was, when the tree is not clean or the branch has it already. Throws ConflictsException,
    // and leaves the conflicts to be resolved, when the change conflicts. A merge has a change for each parent, so
    // mainline names one, from 1. It is refused without.
    Task<CherryPick> CherryPickAsync(Repository trustedRoot, Commit commit, string branch, CancellationToken token,
        int? mainline = null);
    Task UndoCherryPickAsync(Repository trustedRoot, CherryPick picked, CancellationToken token);
    // Stages the opposite of the commit on the current branch, to be reviewed and committed. Mainline is as above.
    Task RevertAsync(Repository trustedRoot, Commit commit, CancellationToken token, int? mainline = null);
    // Checks out a local branch, keeping uncommitted changes. With the commit the user saw it at, throws
    // RefusedException, and changes nothing, when it has moved since.
    Task<BranchSwitch> SwitchBranchAsync(Repository trustedRoot, string branch, CancellationToken token,
        string? tip = null);
    Task UndoSwitchAsync(Repository trustedRoot, BranchSwitch switched, CancellationToken token);
    // Makes a branch at HEAD and switches to it. Uncommitted and staged changes come along.
    Task<NewBranch> CreateBranchAsync(Repository trustedRoot, string name, CancellationToken token);
    // Switches back and deletes the new branch, if nothing was committed on it.
    Task UndoCreateBranchAsync(Repository trustedRoot, NewBranch created, CancellationToken token);
    // Makes a branch at a commit the user reviewed. Throws RefusedException, and changes nothing, when the name
    // cannot be used or the ref it was read from has moved.
    Task<CreatedBranch> CreateBranchAtAsync(Repository trustedRoot, BranchRequest request, CancellationToken token);
    // Switches back if it switched, then deletes the branch, if it is still where it started.
    Task UndoCreateBranchAtAsync(Repository trustedRoot, CreatedBranch created, CancellationToken token);
    // Makes a branch at the start commit, switches to it and cherry-picks the commits in the order given. Needs a
    // clean working tree. A conflict is left in place to be resolved; anything else puts everything back. A branch
    // of that name which is still at the start commit is used again, as an aborted attempt leaves one behind.
    Task<NewBranch> CherryPickToNewBranchAsync(Repository trustedRoot, IReadOnlyList<string> commits, string name,
        string start, CancellationToken token);
    Task<IReadOnlyList<DeletedBranch>> DeleteMergedAsync(Repository trustedRoot, string baseRef,
        IReadOnlyList<LocalBranch> branches, CancellationToken token);
    Task<IReadOnlyList<string>> RestoreBranchesAsync(Repository trustedRoot, IReadOnlyList<DeletedBranch> branches,
        CancellationToken token);
    // Reads everything a discard of this file can change, to be saved before discarding.
    Task<DiscardRecord> CopyAsync(Repository trustedRoot, FileChange file, CancellationToken token);
    // The discards throw StaleDiffException, and change nothing, when the file is no longer what was copied
    // or shown. They return the copy with what they left behind.
    Task<DiscardRecord> DiscardFileAsync(Repository trustedRoot, DiscardRecord copy, DiffShown? shown,
        CancellationToken token);
    // Puts a file that also has staged changes back to what is staged. The index stays as it is.
    Task<DiscardRecord> DiscardUnstagedAsync(Repository trustedRoot, DiscardRecord copy, DiffShown? shown,
        CancellationToken token);
    Task<DiscardRecord> DiscardHunkAsync(Repository trustedRoot, DiscardRecord copy, DiffHunk hunk, bool staged,
        CancellationToken token);
    // Makes a conflicted file the given side's version and stages it, also when it was resolved before.
    // Throws EditedException, and changes nothing, when that would lose edits made by hand.
    Task ResolveAsync(Repository trustedRoot, string path, ConflictSide side, bool replaceEdits, CancellationToken token);
    // Stages a file the user put right, or its deletion when it is gone. Refused while it still has conflict markers,
    // or is too large to look for them, unless the user said to stage it with them.
    Task MarkResolvedAsync(Repository trustedRoot, string path, CancellationToken token, bool withMarkers = false);
    // Takes a resolved file back to conflicted. Edits made by hand are kept.
    Task ReopenAsync(Repository trustedRoot, string path, CancellationToken token);
    // Finishes what is stopped once every file is resolved. False when the next commit has conflicts of its own.
    Task<bool> FinishAsync(Repository trustedRoot, CancellationToken token);
    // Puts everything back as it was. Refused, changing nothing, when that would lose work the operation did not make.
    Task AbortAsync(Repository trustedRoot, CancellationToken token);
    // Returns the names of copies written beside files that have changed since the discard.
    Task<IReadOnlyList<string>> RestoreAsync(Repository trustedRoot, DiscardRecord record, CancellationToken token);
}
