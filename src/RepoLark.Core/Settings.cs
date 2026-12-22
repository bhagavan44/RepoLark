namespace RepoLark.Core;

public enum ThemePreference { System, Light, Dark }

public enum StartupView { RestoreTabs, AllRepositories }

// The user's preferences. Trust, tabs and the repository list are in WorkspaceState.
public sealed record AppSettings
{
    public static IReadOnlyList<int> InterfaceSizes { get; } = [90, 100, 110, 125];
    public static IReadOnlyList<int> CodeTextSizes { get; } = [11, 12, 13, 14, 16];
    public static IReadOnlyList<int> TabWidths { get; } = [2, 4, 8];

    public ThemePreference Theme { get; init; }
    // Whether lists of changed files group them by folder.
    public bool FilesAsTree { get; init; }
    public StartupView Startup { get; init; }
    // In percent.
    public int InterfaceSize { get; init; } = 100;
    public int CodeTextSize { get; init; } = 12;
    public int TabWidth { get; init; } = 4;
}

public interface ISettingsStore
{
    // Never throws for a missing or damaged file. A value that cannot be used is its default.
    AppSettings Load();
    Task SaveAsync(AppSettings settings);
}
