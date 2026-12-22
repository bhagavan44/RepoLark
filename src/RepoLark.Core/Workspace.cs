namespace RepoLark.Core;

// A repository the user trusted.
public sealed record SavedRepository(string Path, bool Pinned, DateTimeOffset LastUsed);

// What RepoLark remembers between launches.
public sealed record WorkspaceState
{
    public IReadOnlyList<SavedRepository> Repositories { get; init; } = [];
    // Paths of the repositories open in tabs, from left to right. No active path means the home tab.
    public IReadOnlyList<string> OpenTabs { get; init; } = [];
    public string? ActiveTab { get; init; }
}

public interface IWorkspaceStore
{
    // Returns defaults when nothing usable is saved, so a damaged file never blocks startup.
    WorkspaceState Load();
    Task SaveAsync(WorkspaceState state);
}
