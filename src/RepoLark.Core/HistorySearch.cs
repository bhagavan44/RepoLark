namespace RepoLark.Core;

// What to look for in the whole history, page by page. Every page starts from the same tips, so commits made
// meanwhile cannot shift the pages. All values are matched literally and without regard to case, except Path.
public sealed record HistoryQuery(IReadOnlyList<string> Tips)
{
    // Part of a commit message, or the start of a commit ID.
    public string? Text { get; init; }
    // Part of the author's name or email.
    public string? Author { get; init; }
    // Both inclusive. They compare with the commit date, which a rebase or cherry-pick renews.
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
    // A file, or a folder with everything in it, from the top of the repository. Lists the commits on every side of
    // a merge that changed it, and a merge itself only when its result differs from all of its parents.
    public string? Path { get; init; }
    // Follows Path, one file, through its renames. Merges count as above. Git has to see every commit to notice a
    // rename, so this does not combine with the other filters.
    public bool Follow { get; init; }
}

// A commit that matches. File says what it did to the file being followed, under the name it had then.
public sealed record HistoryMatch(Commit Commit, FileChange? File = null)
{
    // A shallow clone ends here, so every file looks newly added.
    public bool AtBoundary { get; init; }
}

// Next is where the page after this one starts, or null at the end.
public sealed record HistorySearchPage(IReadOnlyList<HistoryMatch> Matches, int? Next)
{
    // Older commits exist but are not in this clone. They are never fetched for a search.
    public bool Shallow { get; init; }
    // HEAD is no longer one of the query's tips. Nothing was read, and this is where it is now.
    public string? MovedTo { get; init; }
}

public interface IHistorySearcher
{
    // Start is 0, or Next from the page before.
    Task<HistorySearchPage> SearchAsync(Repository trustedRoot, HistoryQuery query, int start, CancellationToken token);
}
