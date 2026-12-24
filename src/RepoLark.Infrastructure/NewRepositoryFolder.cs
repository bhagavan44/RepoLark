using RepoLark.Core;

namespace RepoLark.Infrastructure;

// Whether a repository can be made in a folder. It reads names only and never runs Git.
public static class NewRepositoryFolder
{
    // Where the folder really is, with links followed. This is what the user approves.
    public static string Resolve(string folder) =>
        RepositoryScanner.Resolve(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));

    // Null when a repository can be made there, else why not.
    public static string? Problem(string folder)
    {
        if (!Path.IsPathFullyQualified(folder)) return "Enter the full path of a folder.";
        try
        {
            if (File.Exists(folder)) return "That is a file. Choose a folder.";
            if (!Directory.Exists(folder)) return "That folder does not exist. Make it first, then choose it.";
            var resolved = Resolve(folder);
            if (resolved.Contains('\0')) return "That folder is behind a link that cannot be followed.";
            if (RepositoryScanner.IsRepository(resolved)) return "This folder already holds a repository. Use Add repository to open it.";
            if (RepositoryInspector.IsBare(resolved)) return "This folder already holds a bare repository.";
            for (var parent = Path.GetDirectoryName(resolved); parent != null; parent = Path.GetDirectoryName(parent))
                if (RepositoryScanner.IsRepository(parent) || RepositoryInspector.IsBare(parent))
                    return $"This folder is inside the repository at {parent}. Choose a folder outside it.";
            // Hidden files count: they are the user's too.
            if (Directory.EnumerateFileSystemEntries(resolved).Any()) return "This folder is not empty. Choose an empty one.";
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "RepoLark cannot read that folder.";
        }
    }

    public static void Require(string folder)
    {
        if (Problem(folder) is { } problem) throw new RepositoryRefusedException(problem);
    }
}
