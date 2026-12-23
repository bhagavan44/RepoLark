namespace RepoLark.Core;

// Where a working tree keeps its data, with links followed. Linked worktrees share CommonDirectory, and each has
// its own GitDirectory.
public sealed record RepositoryTarget(string WorkTree, string GitDirectory, string CommonDirectory);

// RepoLark will not run Git here. The message tells the user why.
public sealed class RepositoryRefusedException(string message) : IOException(message);

public sealed record Repository(string RootPath)
{
    // Throws RepositoryRefusedException when Git must not run in the folder. Every Git command runs it first.
    public Action? Verify { get; init; }

    // After trust, compare Git's own paths with the independently inspected target.
    public Action<RepositoryTarget>? VerifyGitTarget { get; init; }

    public string Name => Path.GetFileName(Path.TrimEndingDirectorySeparator(RootPath)) is { Length: > 0 } name
        ? name
        : RootPath;
}
