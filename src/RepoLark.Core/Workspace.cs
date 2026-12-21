namespace RepoLark.Core;

public enum ThemePreference { System, Light, Dark }

// What RepoLark remembers between launches.
public sealed record WorkspaceState
{
    public ThemePreference Theme { get; init; }
}

public interface IWorkspaceStore
{
    // Returns defaults when nothing usable is saved, so a damaged file never blocks startup.
    WorkspaceState Load();
    Task SaveAsync(WorkspaceState state);
}
