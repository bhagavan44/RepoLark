namespace RepoLark.Core;

public sealed record Repository(string RootPath)
{
    public string Name => Path.GetFileName(Path.TrimEndingDirectorySeparator(RootPath)) is { Length: > 0 } name
        ? name
        : RootPath;
}
