namespace RepoLark.Core;

public enum ContentState
{
    // The content is here, or it is known to be a pointer without its content.
    Read,
    // This version does not have the file.
    Absent,
    TooLarge,
    // Git knows the version but does not have it, as in a partial clone.
    NotInRepository,
    // The file on disk kept changing while it was read.
    Changing
}

public enum LfsState
{
    None,
    // The file on disk is what Git LFS stores, not a pointer.
    OnDisk,
    Cached,
    // Of the right size, but too large to check here.
    CachedUnchecked,
    NotCached,
    // What the local folder holds does not have the size or the hash in the pointer.
    Damaged,
    // The folder that lfs.storage names is not one to look in.
    FolderUnknown,
    // The attributes give the file to Git LFS, but Git holds the content itself.
    NotUsed
}

// One side of a comparison. For a pointer whose content is in the local Git LFS folder, Content is that content.
public sealed record FileVersion(ContentState State)
{
    public static readonly FileVersion Absent = new(ContentState.Absent);

    // The blob in Git, or null for the file on disk.
    public string? Id { get; init; }
    public long? Size { get; init; }
    public byte[]? Content { get; init; }
    public LfsState Lfs { get; init; }
    public LfsPointer? Pointer { get; init; }
    // The file on disk is only a pointer.
    public bool PointerOnDisk { get; init; }
}

public enum ComparedPart { Commit, Staged, NotStaged, Conflict }

// For a conflict, Old is the user's side and New the other one.
public sealed record VersionPair(ComparedPart Part, FileVersion Old, FileVersion New)
{
    public bool UsesLfs => Old.Lfs != LfsState.None || New.Lfs != LfsState.None;
}

// The parts of a diff, each with its two versions. A link or a submodule has none.
public sealed record FileContents(IReadOnlyList<VersionPair> Pairs)
{
    // More than this is not read, for each side.
    public const int Limit = 20 * 1024 * 1024;

    // Only looked for when a version uses Git LFS.
    public bool LfsInstalled { get; init; }
    public bool UsesLfs => Pairs.Any(pair => pair.UsesLfs);

    // Whether the text of a diff leaves out what changed, so that the versions themselves are worth reading.
    public static bool HiddenBy(string? patch) => !string.IsNullOrEmpty(patch)
        && (!patch.Contains("\n@@", StringComparison.Ordinal) || patch.Contains(LfsPointer.FirstLine, StringComparison.Ordinal));
}

// Reads the two versions behind a diff by the IDs Git compares, or from disk for changes that are not staged. Never
// downloads anything and never runs a filter.
public interface IFileContentReader
{
    // The staged part, then the part that is not staged. A file in conflict has one part, its two sides.
    Task<FileContents> WorkingContentsAsync(Repository trustedRoot, FileChange file, CancellationToken token);
    Task<FileContents> CommitContentsAsync(Repository trustedRoot, Commit commit, FileChange file, CancellationToken token,
        string? baseId = null);
    Task<FileContents> StashContentsAsync(Repository trustedRoot, StashEntry stash, FileChange file, CancellationToken token);
}
