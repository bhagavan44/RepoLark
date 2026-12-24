using RepoLark.Core;

namespace RepoLark.Infrastructure;

public sealed record ScanCandidate(string Path, RepositoryTarget Target);
public sealed record ScanReport(IReadOnlyList<ScanCandidate> Candidates, IReadOnlyList<string> Notices);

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

    // Folder trust keeps its original boundary. Explicit review also looks for nested working trees.
    public static IReadOnlyList<string> Scan(string folder, CancellationToken token = default) =>
        Walk([folder], Depth, Skipped, false, null, token).ToArray();

    public static ScanReport Discover(IEnumerable<string> roots, int depth, IEnumerable<string> exclude,
        CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(depth);
        var skip = new HashSet<string>(Skipped, StringComparer.OrdinalIgnoreCase)
            { "bin", "obj", "build", "dist", "out", "coverage", "packages", "__pycache__" };
        skip.UnionWith(exclude);
        var notices = new List<string>();
        var found = new List<ScanCandidate>();
        foreach (var path in Walk(roots, depth, skip, true, notices, token))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (RepositoryInspector.Locate(path) is { } target)
                    found.Add(new(path, target));
                else notices.Add($"Cannot verify Git directory: {path}");
            }
            catch (Exception ex) when (CannotRead(ex)) { notices.Add($"Cannot inspect: {path}"); }
        }
        return new(found, notices);
    }

    private static bool CannotRead(Exception ex) => ex is IOException or UnauthorizedAccessException
        or System.Security.SecurityException or ArgumentException or NotSupportedException;

    private static IEnumerable<string> Walk(IEnumerable<string> roots, int depth, HashSet<string> skip,
        bool nested, List<string>? notices, CancellationToken token)
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var waiting = new Queue<(string Path, int Level)>();
        foreach (var root in roots)
        {
            token.ThrowIfCancellationRequested();
            waiting.Enqueue((Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), 0));
        }
        var count = 0;
        while (waiting.TryDequeue(out var entry))
        {
            token.ThrowIfCancellationRequested();
            var (path, level) = entry;
            if (nested)
            {
                var resolved = Resolve(path);
                if (resolved.Contains('\0')) { notices?.Add($"Cannot resolve: {path}"); continue; }
                if (!seen.Add(resolved)) continue;
            }
            if (IsRepository(path))
            {
                yield return path;
                if (++count >= Limit)
                {
                    notices?.Add($"Stopped at {Limit} repositories. Scan a smaller folder for more.");
                    yield break;
                }
                if (!nested) continue;
            }
            if (level >= depth) continue;
            try
            {
                foreach (var child in new DirectoryInfo(path).EnumerateDirectories())
                {
                    token.ThrowIfCancellationRequested();
                    if (child.Name.StartsWith('.') || skip.Contains(child.Name)) continue;
                    try
                    {
                        if (child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        {
                            notices?.Add($"Skipped linked folder: {child.FullName}");
                            continue;
                        }
                        waiting.Enqueue((child.FullName, level + 1));
                    }
                    catch (Exception ex) when (CannotRead(ex)) { notices?.Add($"Cannot inspect: {child.FullName}"); }
                }
            }
            catch (Exception ex) when (CannotRead(ex)) { notices?.Add($"Cannot open: {path}"); }
        }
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
