namespace RepoLark.Core;

// Why a file has no lines to attribute.
public enum LinesUnavailable { Missing, Submodule, SymbolicLink, Binary, TooLarge }

// Lines next to each other that came from one commit. Line numbers start at 1, and the original ones count in that
// commit's version of the file, under the name it had there.
public sealed record LineRange(Commit Commit, int Start, int Count, string OriginalPath, int OriginalStart)
{
    // Git found nothing before this commit: it is the first one, or a shallow clone ends here.
    public bool Boundary { get; init; }
    // The clone ends here, so an older commit that is not on this computer can have written the lines.
    public bool MayBeOlder { get; init; }
}

// Ranges cover every line, in order. Both are empty for an empty file, and when Unavailable says why.
public sealed record LineAuthors(IReadOnlyList<string> Lines, IReadOnlyList<LineRange> Ranges)
{
    public LinesUnavailable? Unavailable { get; init; }
}

public interface ILineAuthorReader
{
    const int MaxBytes = 2 * 1024 * 1024;
    const int MaxLines = 50_000;

    // The commit is a full ID, so the answer never changes. The path is one file from the top of the repository,
    // exactly as Git has it.
    Task<LineAuthors> LineAuthorsAsync(Repository trustedRoot, string commitId, string path, CancellationToken token);
}
