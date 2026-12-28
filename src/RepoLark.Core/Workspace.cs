namespace RepoLark.Core;

// A repository the user trusted. FromFolder means a trusted folder is what trusts it. Target is where it led then.
// Group is the user's own, or null. CheckedAt is when its status was last read, or null if never.
public sealed record SavedRepository(string Path, bool Pinned, DateTimeOffset LastUsed, bool FromFolder = false,
    RepositoryTarget? Target = null, string? Group = null, DateTimeOffset? CheckedAt = null, string? DisplayName = null);

// What RepoLark remembers between launches.
public sealed record WorkspaceState
{
    public IReadOnlyList<SavedRepository> Repositories { get; init; } = [];
    // Paths of the repositories open in tabs, from left to right. No active path means the home tab.
    public IReadOnlyList<string> OpenTabs { get; init; } = [];
    public string? ActiveTab { get; init; }
    // Folders the user trusted, with every repository in them now and later.
    public IReadOnlyList<string> Folders { get; init; } = [];
    // Repositories in those folders that the user removed or stopped trusting.
    public IReadOnlyList<string> Excluded { get; init; } = [];
}

public interface IWorkspaceStore
{
    // Returns defaults when nothing usable is saved, so a damaged file never blocks startup.
    WorkspaceState Load();
    Task SaveAsync(WorkspaceState state);
}
