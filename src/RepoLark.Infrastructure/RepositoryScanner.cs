namespace RepoLark.Infrastructure;

// Finds repositories by looking for .git. It never runs Git, so nothing in a folder runs by being scanned.
public static class RepositoryScanner
{
    // How far below the chosen folder a repository can be.
    public const int Depth = 4;
    private const int Limit = 1000;

    // Downloaded or generated content, which holds other people's repositories if any.
    private static readonly HashSet<string> Skipped =
        new(["node_modules", "bower_components", "vendor", "target", "$RECYCLE.BIN", "System Volume Information"],
            StringComparer.OrdinalIgnoreCase);

    // Stops at a repository, and never follows a link out of the folder.
    public static IReadOnlyList<string> Scan(string folder, CancellationToken token = default)
    {
        var found = new List<string>();
        var waiting = new Queue<(string Path, int Level)>([(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), 0)]);
        while (waiting.Count > 0 && found.Count < Limit)
        {
            token.ThrowIfCancellationRequested();
            var (path, level) = waiting.Dequeue();
            if (IsRepository(path))
            {
                found.Add(path);
                continue;
            }
            if (level == Depth) continue;
            try
            {
                foreach (var child in new DirectoryInfo(path).EnumerateDirectories())
                    if (!child.Attributes.HasFlag(FileAttributes.ReparsePoint) && !child.Name.StartsWith('.') && !Skipped.Contains(child.Name))
                        waiting.Enqueue((child.FullName, level + 1));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // A folder that cannot be read holds nothing that can be listed.
            }
        }
        return found;
    }

    // A directory, or the file a worktree or submodule has in its place.
    public static bool IsRepository(string path) => Path.Exists(Path.Combine(path, ".git"));

    // The path with every link on the way followed. What does not exist stays as it was written.
    public static string Resolve(string path)
    {
        path = CanonicalMacPath(Path.GetFullPath(path));
        var resolved = Path.GetPathRoot(path)!;
        foreach (var part in path[resolved.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            resolved = Path.Combine(resolved, part);
            try
            {
                if (new DirectoryInfo(resolved) is { LinkTarget: not null } link)
                    resolved = CanonicalMacPath(Path.GetFullPath(link.ResolveLinkTarget(returnFinalTarget: true)!.FullName));
            }
            catch (IOException)
            {
                // A link that goes nowhere, or in a circle, is inside no trusted folder.
                return path + "\0";
            }
            catch (UnauthorizedAccessException)
            {
                return path + "\0";
            }
        }
        return resolved;
    }

    private static string CanonicalMacPath(string path)
    {
        if (!OperatingSystem.IsMacOS()) return path;
        if (path == "/private/var") return "/var";
        if (path.StartsWith("/private/var/", StringComparison.Ordinal)) return "/var" + path["/private/var".Length..];
        if (path == "/private/tmp") return "/tmp";
        if (path.StartsWith("/private/tmp/", StringComparison.Ordinal)) return "/tmp" + path["/private/tmp".Length..];
        return path;
    }
}
