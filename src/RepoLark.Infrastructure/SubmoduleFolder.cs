using System.Text;
using RepoLark.Core;

namespace RepoLark.Infrastructure;

// What is at the path of a submodule. It reads a few small files and names, and never runs Git.
public static class SubmoduleFolder
{
    private const int RefLimit = 4096, PackedLimit = 8 * 1024 * 1024;

    public static SubmodulePlace Look(string root, string path)
    {
        static SubmodulePlace Unsafe(string problem) => new(SubmodulePlaceKind.Unsafe) { Problem = problem };
        if (SubmoduleRules.PathProblem(path) is { } wrong) return Unsafe(wrong);
        try
        {
            var folder = root;
            // A link anywhere on the way would have Git write somewhere else.
            foreach (var part in path.Split('/'))
            {
                folder = Path.Combine(folder, part);
                if (new DirectoryInfo(folder).LinkTarget != null) return Unsafe("Its path goes through a link, which can lead anywhere.");
                if (File.Exists(folder)) return Unsafe("There is a file at its path.");
                if (!Directory.Exists(folder)) return new(SubmodulePlaceKind.Missing);
            }
            if (!RepositoryScanner.IsRepository(folder))
                return new(Directory.EnumerateFileSystemEntries(folder).Any() ? SubmodulePlaceKind.Files : SubmodulePlaceKind.Empty);
            if (RepositoryInspector.Locate(folder) is not { } target) return Unsafe("Its .git file leads to no repository.");
            var head = Text(Path.Combine(target.GitDirectory, "HEAD"), RefLimit)?.Trim();
            const string link = "ref: refs/heads/";
            if (head?.StartsWith(link, StringComparison.Ordinal) != true)
                return new(SubmodulePlaceKind.Repository) { Target = target, Commit = IsId(head) ? head : null };
            var branch = head[link.Length..];
            return new(SubmodulePlaceKind.Repository) { Target = target, Branch = branch, Commit = Tip(target.CommonDirectory, branch) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Unsafe("Its folder cannot be read.");
        }
    }

    private static string? Tip(string common, string branch)
    {
        if (branch.Any(char.IsControl) || branch.Split('/').Any(part => part is "" or "." or "..")) return null;
        if (Text(Path.Combine(common, "refs", "heads", branch), RefLimit)?.Trim() is { } loose) return IsId(loose) ? loose : null;
        var name = " refs/heads/" + branch;
        return Text(Path.Combine(common, "packed-refs"), PackedLimit)?.Split('\n').Select(line => line.TrimEnd('\r'))
            .FirstOrDefault(line => line.EndsWith(name, StringComparison.Ordinal) && IsId(line[..^name.Length])) is { } packed ? packed[..^name.Length] : null;
    }

    // Null when it is missing or longer than that.
    private static string? Text(string path, int limit)
    {
        if (!File.Exists(path)) return null;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > limit) return null;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static bool IsId(string? text) => text?.Length is 40 or 64 && text.All(char.IsAsciiHexDigit);
}
