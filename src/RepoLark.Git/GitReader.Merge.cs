using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// What a merge would give, asked of Git without touching the index or any file.
public sealed partial class GitReader
{
    // What one side of a comparison holds at a path. A deleted file has an ID of zeros.
    internal sealed record RawChange(char Action, string Mode, string Id);

    internal Task<MergePreview> PreviewMergeAsync(Repository trustedRoot, string ours, string theirs, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var comparison = await CompareAsync(trustedRoot, ours, theirs, token);
            var preview = new MergePreview(comparison, await CommitAsync(root, ours, token), await CommitAsync(root, theirs, token));
            if (!preview.Possible) return preview;

            var merged = preview.FastForward ? (Tree: theirs, Conflicts: (string[])[]) : await TryMergeAsync(root, null, ours, theirs, token);
            Dictionary<string, RawChange> changes;
            try
            {
                changes = await RawAsync(root, token, "diff-tree", "-r", merged?.Tree == null ? comparison.Base!.Id : ours,
                    merged?.Tree ?? theirs);
            }
            catch (Exception ex) when (ex is GitException or InvalidDataException && !token.IsCancellationRequested)
            {
                // Too many to list, or trees that were never downloaded. Git itself still refuses to write over
                // an untracked file, but nobody looked for ignored ones.
                return preview with { Files = null, Conflicts = merged?.Conflicts };
            }
            var conflicts = (merged?.Conflicts ?? []).ToHashSet(StringComparer.Ordinal);
            var files = conflicts.Select(path => new FileChange(path, "UU"))
                .Concat(changes.Where(pair => !conflicts.Contains(pair.Key)).Select(pair => new FileChange(pair.Key, $"{pair.Value.Action}.")))
                .ToArray();
            var added = changes.Where(pair => pair.Value.Action != 'D').Select(pair => pair.Key);
            if (merged == null)
            {
                // These are the changes on the other side, so a file can be new there and known here.
                var known = await TrackedAsync(root, ours, token);
                added = added.Where(path => !known.Contains(path));
            }
            else added = added.Where(path => changes[path].Action == 'A');
            return preview with
            {
                Files = files.Take(MergePreview.Limit).ToArray(),
                FileCount = files.Length,
                Conflicts = merged?.Conflicts,
                InTheWay = InTheWay(root, added, changes.Where(pair => pair.Value.Action == 'D').Select(pair => pair.Key), token)
            };
        }, token);

    // The tree a merge gives, conflict markers and all, and the files that conflict. Null when this Git cannot tell:
    // it needs 2.38, and 2.40 when the base is given.
    internal async Task<(string Tree, string[] Conflicts)?> TryMergeAsync(string root, string? parted, string ours, string theirs,
        CancellationToken token)
    {
        try
        {
            var (code, output, _) = await ExecuteAsync(root, token, 16 * 1024 * 1024, ["merge-tree", "--write-tree", "-z",
                "--name-only", "--no-messages", .. parted == null ? [] : new[] { $"--merge-base={parted}" }, ours, theirs]);
            var fields = Encoding.UTF8.GetString(output).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            return code is 0 or 1 && fields.Length > 0 && IsId(fields[0])
                ? (fields[0], fields[1..].Distinct(StringComparer.Ordinal).ToArray()) : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    internal Task<Commit> HeadAsync(string root, CancellationToken token) => CommitAsync(root, "HEAD", token);

    internal async Task<Commit> CommitAsync(string root, string revision, CancellationToken token) =>
        (await LogAsync(root, token, "--max-count=1", revision)).Single();

    // The last commit two others share, or null.
    internal async Task<string?> PartedAsync(string root, string ours, string theirs, CancellationToken token) =>
        Encoding.ASCII.GetString((await ExecuteAsync(root, token, 4096, ["merge-base", ours, theirs])).Output).Trim()
            is var id && IsId(id) ? id : null;

    // What differs, by path. A rename is the old name deleted and the new one added.
    internal async Task<Dictionary<string, RawChange>> RawAsync(string root, CancellationToken token, params string[] command)
    {
        var fields = Encoding.UTF8.GetString(await RunAsync(root, token,
            [command[0], "--raw", "-z", "--no-abbrev", "--no-renames", "--no-ext-diff", .. command[1..], "--"])).Split('\0');
        if (fields[^1].Length != 0 || fields.Length % 2 == 0) throw new InvalidDataException();
        var changes = new Dictionary<string, RawChange>(StringComparer.Ordinal);
        for (var i = 0; i < fields.Length - 1; i += 2)
        {
            // Both modes, both IDs and what happened. An unmerged file is listed once for each side.
            if (fields[i].Split(' ') is not [_, var mode, _, var id, { Length: > 0 } action]) throw new InvalidDataException();
            changes[fields[i + 1]] = new(action[0], mode, id);
        }
        return changes;
    }

    internal async Task<HashSet<string>> TrackedAsync(string root, string commit, CancellationToken token) =>
        Encoding.UTF8.GetString(await RunAsync(root, token, "ls-tree", "-r", "-z", "--name-only", "--full-tree", commit))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    // The files already on disk where Git would write one it does not track yet. Git writes over an ignored file
    // without a word. Going are the tracked files that make room.
    internal static string[] InTheWay(string root, IEnumerable<string> coming, IEnumerable<string> going, CancellationToken token)
    {
        // Where the file system does not tell Fix from fix, a new name can be the old file.
        var leaving = going.ToHashSet(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in coming)
        {
            token.ThrowIfCancellationRequested();
            // A file or a link can have the name of a folder that is needed.
            for (var at = path.IndexOf('/'); at >= 0; at = path.IndexOf('/', at + 1))
                if (IsFile(Path.Combine(root, path[..at])) && !leaving.Contains(path[..at])) found.Add(path[..at]);
            var full = Path.Combine(root, path);
            if (IsFile(full))
            {
                if (!leaving.Contains(path)) found.Add(path);
            }
            else if (Directory.Exists(full) && Left(full, path) is { } left) found.Add(left);
        }
        return [.. found];

        static bool IsFile(string full) => new FileInfo(full) is var file && (file.Exists || file.LinkTarget != null);

        // The first file in a folder that would still be there.
        string? Left(string folder, string name)
        {
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                var path = $"{name}/{entry.Name}";
                if (entry is DirectoryInfo && entry.LinkTarget == null)
                {
                    if (Left(entry.FullName, path) is { } inside) return inside;
                }
                else if (!leaving.Contains(path)) return path;
            }
            return null;
        }
    }
}
