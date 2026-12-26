using System.Text;
using RepoLark.Core;

namespace RepoLark.Infrastructure;

// Where a new working tree can go, and working trees by their folder. It reads names only and never runs Git.
public static class WorktreeFolder
{
    // The folder with links on the way to it followed. This is what the user approves.
    public static string Resolve(string folder) =>
        RepositoryScanner.Resolve(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));

    // A working tree of the same repository. Git runs in it only while it leads there, so trust in the repository
    // never covers anything else that comes to be at the path.
    public static Repository Open(string folder, string commonDirectory) => new(folder)
    {
        Verify = () =>
        {
            if (Path.Exists(Path.Combine(folder, ".git")) && !BelongsTo(folder, commonDirectory))
                throw new RepositoryRefusedException($"{folder} belongs to another repository now. Nothing was done there.");
        }
    };

    public static bool BelongsTo(string folder, string commonDirectory) =>
        RepositoryInspector.Locate(folder) is { } target && Same(target.CommonDirectory, commonDirectory);

    // Null when a working tree can be made there, else why not.
    public static string? Problem(string folder, string commonDirectory, IReadOnlyList<Worktree> worktrees)
    {
        if (!Path.IsPathFullyQualified(folder)) return "Enter the full path of a folder.";
        // RepoLark could not open it afterwards.
        if (folder.Any(char.IsControl) || folder.Contains('\uFFFD')) return "The path has a character that cannot be used in a folder name.";
        try
        {
            folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if (Path.GetDirectoryName(folder) is not { } parent) return "Choose a folder, not a whole drive.";
            if (IsTooLong(folder)) return "The path is too long. Choose a shorter one.";
            if (new DirectoryInfo(folder).LinkTarget != null) return "That is a link to another place. Choose a folder that is not a link.";
            if (File.Exists(folder)) return "That is a file. Choose another name.";
            if (!Directory.Exists(parent)) return $"There is no folder {parent}. Make it first, or choose another one.";
            var resolved = Resolve(folder);
            if (resolved.Contains('\0')) return "That folder is behind a link that cannot be followed.";
            if (Inside(resolved, commonDirectory)) return "That is inside the repository's own Git folder. Choose a folder outside it.";
            foreach (var tree in worktrees.Where(tree => !tree.IsBare))
            {
                var place = Resolve(tree.Path);
                if (Same(resolved, place))
                    return tree.IsMissing ? "Git still lists a worktree there whose folder is gone. Clear missing entries first, or choose another folder."
                        : "There is already a worktree there.";
                if (Inside(resolved, place)) return $"That is inside the worktree at {tree.Path}. Choose a folder outside it.";
            }
            if (Directory.Exists(resolved))
            {
                if (RepositoryScanner.IsRepository(resolved) || RepositoryInspector.IsBare(resolved)) return "That folder already holds a repository.";
                // Hidden files count: they are the user's too.
                if (Directory.EnumerateFileSystemEntries(resolved).Any()) return "That folder is not empty. Choose a new or an empty one.";
            }
            for (var above = Path.GetDirectoryName(resolved); above != null; above = Path.GetDirectoryName(above))
            {
                if (Same(above, commonDirectory) || !RepositoryScanner.IsRepository(above) && !RepositoryInspector.IsBare(above)) continue;
                // A folder that only points to a bare repository beside its worktrees has no files of its own.
                if (worktrees.Any(tree => tree.IsBare) && BelongsTo(above, commonDirectory)) continue;
                return $"That is inside the repository at {above}. Choose a folder outside it.";
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "RepoLark cannot read that folder.";
        }
    }

    // The same right before Git runs. The folder must still be the one that was approved, with no new link on the way.
    public static void Require(string folder, string commonDirectory, IReadOnlyList<Worktree> worktrees)
    {
        if (Problem(folder, commonDirectory, worktrees) is { } problem) throw new RepositoryRefusedException(problem);
        if (!Same(Resolve(folder), folder)) throw new RepositoryRefusedException("That folder leads somewhere else now. Review it again.");
    }

    // A free place beside the main working tree, or beside the bare repository.
    public static string Propose(IReadOnlyList<Worktree> worktrees, string commonDirectory, string? branch)
    {
        var main = Path.TrimEndingDirectorySeparator(worktrees.FirstOrDefault(tree => tree.IsMain)?.Path ?? commonDirectory);
        var parent = Path.GetDirectoryName(main) ?? main;
        var name = Path.GetFileName(main);
        // A bare repository in a hidden folder goes by the name of the folder it is in.
        if (name.StartsWith('.') && Path.GetFileName(parent) is { Length: > 0 } above) name = above;
        name = WorktreeNames.Propose(name, branch);
        var proposed = Path.Combine(parent, name);
        for (var i = 2; i < 100 && (Path.Exists(proposed) || worktrees.Any(tree => Same(tree.Path, proposed))); i++)
            proposed = Path.Combine(parent, $"{name}-{i}");
        return proposed;
    }

    private static bool IsTooLong(string folder) => OperatingSystem.IsWindows() ? folder.Length > 200
        : Encoding.UTF8.GetByteCount(folder) > (OperatingSystem.IsMacOS() ? 900 : 3800) || Encoding.UTF8.GetByteCount(Path.GetFileName(folder)) > 255;

    private static readonly StringComparison Comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool Same(string a, string b) => string.Equals(a, b, Comparison);

    private static bool Inside(string path, string folder) =>
        Same(path, folder) || path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, Comparison);
}
