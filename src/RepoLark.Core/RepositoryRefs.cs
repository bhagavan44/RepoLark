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
    public static RepositoryRefs Empty { get; } = new([], null, [], [], [], []);
}
