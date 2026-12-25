namespace RepoLark.Core;

public sealed record RemoteBranch(string Remote, string Name);

public sealed record RepositoryRefs(
    IReadOnlyList<string> Branches,
    string? CurrentBranch,
    IReadOnlyList<RemoteBranch> RemoteBranches,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> Stashes,
    IReadOnlyList<string> Submodules)
{
    // The commit each ref in the lists above is at, by full name. A tag on something else has none.
    public IReadOnlyDictionary<string, string> Commits { get; init; } = new Dictionary<string, string>();

    public static RepositoryRefs Empty { get; } = new([], null, [], [], [], []);
}
