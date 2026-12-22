namespace RepoLark.Core;

public enum ThemePreference { System, Light, Dark }

// A repository the user trusted.
public sealed record SavedRepository(string Path, bool Pinned, DateTimeOffset LastUsed);

// What RepoLark remembers between launches.
public sealed record WorkspaceState
{
    public ThemePreference Theme { get; init; }
    // Whether lists of changed files group them by folder.
    public bool FilesAsTree { get; init; }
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
