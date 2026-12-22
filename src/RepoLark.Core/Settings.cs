namespace RepoLark.Core;

public enum ThemePreference { System, Light, Dark }

// The user's preferences. Trust, tabs and the repository list are in WorkspaceState.
public sealed record AppSettings
{
    public ThemePreference Theme { get; init; }
    // Whether lists of changed files group them by folder.
    public bool FilesAsTree { get; init; }
}

public interface ISettingsStore
{
    // Never throws for a missing or damaged file. A value that cannot be used is its default.
    AppSettings Load();
    Task SaveAsync(AppSettings settings);
}
