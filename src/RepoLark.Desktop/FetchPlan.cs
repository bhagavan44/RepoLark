using RepoLark.Core;

namespace RepoLark.Desktop;

// One fetch the user has reviewed. Entries are the chosen repositories that share what it brings in, and Item is the one
// Git runs in. Target is where that one led when it was reviewed.
internal sealed record FetchPlan(RepositoryItem Item, IReadOnlyList<RepositoryItem> Entries, GitRemote Remote, RepositoryTarget? Target)
{
    // Whether the repository has no other remote, so that every worktree of it follows this one.
    public bool IsOnlyRemote { get; init; }
    public string Name => NameOf(Entries);

    public static string NameOf(IReadOnlyList<RepositoryItem> entries) => string.Join(", ", entries.Select(entry => entry.ActionName));

    // A fetch asks only the first address.
    public bool Matches(GitRemote? now) => now is { Blocked: null } && now.FetchUrls[0] == Remote.FetchUrls[0] && now.FetchMark == Remote.FetchMark;
}
