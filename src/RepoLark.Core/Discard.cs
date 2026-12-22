namespace RepoLark.Core;

// What one path held, on disk and in the index. A null is a path that was not there.
public sealed record SavedPath(string Path)
{
    public byte[]? Content { get; init; }
    // The target when the path is a symbolic link, which has no content of its own.
    public string? LinkTarget { get; init; }
    public UnixFileMode? Permissions { get; init; }
    public string? IndexMode { get; init; }
    public byte[]? IndexContent { get; init; }
    // Added with "git add --intent-to-add": named in the index, with nothing staged.
    public bool IntentToAdd { get; init; }
}

// Enough to tell whether a path has changed since: a hash of what is on disk, and the index entry.
public sealed record PathStamp(string Path, string? Content, string? Index);

// The copy taken before a discard, and what the discard left behind. Undo needs both.
public sealed record DiscardRecord(FileChange File, IReadOnlyList<SavedPath> Paths)
{
    public IReadOnlyList<PathStamp> After { get; init; } = [];

    // For a discard without a copy, which cannot be undone.
    public static DiscardRecord Without(FileChange file) => new(file, []);
}

// The diffs that were on screen, so that a file is only discarded while it still reads the same.
public sealed record DiffShown(string? Staged, string? Unstaged, bool IgnoredSpacing = false);

// Keeps discarded work on this computer for a while.
public interface IDiscardStore
{
    // Where the copies are.
    string Folder { get; }
    // Saves the copy and removes those older than the number of days. Throws when it cannot be saved.
    Task SaveAsync(Repository repository, DiscardRecord record, int keepDays);
}
