using System.Security.Cryptography;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Discarding and putting back. Everything here can lose work, so each step first checks that the files are still
// the ones the copy was taken from.
public sealed partial class GitWriter
{
    // A copy larger than this is not taken, and the user is asked instead.
    private const long CopyLimit = 100 * 1024 * 1024;

    public Task<DiscardRecord> CopyAsync(Repository trustedRoot, FileChange file, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = Root(trustedRoot);
            var paths = new List<SavedPath>();
            foreach (var path in Touched(file))
            {
                var full = Resolve(root, path);
                var saved = new SavedPath(path);
                var info = new FileInfo(full);
                if (info.LinkTarget != null) saved = saved with { LinkTarget = info.LinkTarget };
                else if (info.Exists)
                {
                    if (info.Length > CopyLimit) throw new IOException("The file is too large to keep a copy of.");
                    saved = saved with
                    {
                        Content = await File.ReadAllBytesAsync(full, token),
                        Permissions = OperatingSystem.IsWindows() ? null : info.UnixFileMode
                    };
                }
                if (await IndexAsync(trustedRoot, path, token) is { } entry)
                    saved = saved with
                    {
                        IndexMode = entry.Mode,
                        IndexContent = await OutputAsync(trustedRoot, token, "cat-file", "blob", entry.Id),
                        IntentToAdd = file.Code == ".A"
                    };
                paths.Add(saved);
            }
            return new DiscardRecord(file, paths);
        }, token);

    // Puts the file back to the last commit, in the index and on disk. A new file is deleted.
    public Task<DiscardRecord> DiscardFileAsync(Repository trustedRoot, DiscardRecord copy, DiffShown? shown,
        CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = Root(trustedRoot);
            var file = copy.File;
            if (file.Conflict) throw new InvalidDataException("Resolve the conflict with Git.");
            var paths = Touched(file);
            foreach (var path in paths) Resolve(root, path);
            await UnchangedAsync(trustedRoot, copy, token);
            if (shown != null) await StillShowsAsync(root, file, shown, token);

            if (file.Untracked) File.Delete(Resolve(root, file.Path));
            else if (await HasCommitAsync(trustedRoot, token))
                await RunAsync(trustedRoot, [], token,
                    ["--literal-pathspecs", "restore", "--source=HEAD", "--staged", "--worktree", "--", .. paths]);
            else
            {
                await RunAsync(trustedRoot, [], token,
                    ["--literal-pathspecs", "rm", "--quiet", "--cached", "--force", "--", .. paths]);
                foreach (var path in paths) File.Delete(Resolve(root, path));
            }
            return await StampedAsync(trustedRoot, copy, token);
        }, token);

    // Puts the file back to what is staged, which stays staged.
    public Task<DiscardRecord> DiscardUnstagedAsync(Repository trustedRoot, DiscardRecord copy, DiffShown? shown,
        CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = Root(trustedRoot);
            var file = copy.File;
            if (file.Conflict) throw new InvalidDataException("Resolve the conflict with Git.");
            if (!file.Staged || !file.Unstaged) throw new InvalidDataException("The file has no staged changes to go back to.");
            foreach (var path in Touched(file)) Resolve(root, path);
            await UnchangedAsync(trustedRoot, copy, token);
            if (shown != null) await StillShowsAsync(root, file, shown, token);
            await RunAsync(trustedRoot, [], token, "--literal-pathspecs", "restore", "--worktree", "--", file.Path);
            return await StampedAsync(trustedRoot, copy, token);
        }, token);

    // Takes one hunk back out of the file. A staged hunk leaves the index too.
    public Task<DiscardRecord> DiscardHunkAsync(Repository trustedRoot, DiscardRecord copy, DiffHunk hunk, bool staged,
        CancellationToken token) =>
        // A file Git does not know is all one hunk.
        copy.File.Untracked ? DiscardFileAsync(trustedRoot, copy, null, token) : Task.Run(async () =>
        {
            var root = Root(trustedRoot);
            var file = copy.File;
            foreach (var path in Touched(file)) Resolve(root, path);
            await UnchangedAsync(trustedRoot, copy, token);
            var diff = await new GitReader(Executable).DiffBytesAsync(root, file, staged, ignoreSpacing: false, token);
            var patch = PatchBuilder.Read(diff).Build(hunk, reverse: true) ?? throw new StaleDiffException();
            string[] apply = ["-c", "apply.ignoreWhitespace=no", "apply", "--reverse", "--whitespace=nowarn"];
            if (staged)
            {
                // Both are tried before either is changed, so lines edited again since staging stop all of it.
                await RunAsync(trustedRoot, patch, token, [.. apply, "--check", "-"]);
                await RunAsync(trustedRoot, patch, token, [.. apply, "--cached", "--check", "-"]);
                await RunAsync(trustedRoot, patch, token, [.. apply, "-"]);
                await RunAsync(trustedRoot, patch, token, [.. apply, "--cached", "-"]);
            }
            else await RunAsync(trustedRoot, patch, token, [.. apply, "-"]);
            return await StampedAsync(trustedRoot, copy, token);
        }, token);

    // Puts back what the discard took. A path that has changed since keeps what it has now, and the copy is written
    // beside it. Returns those new names.
    public Task<IReadOnlyList<string>> RestoreAsync(Repository trustedRoot, DiscardRecord record, CancellationToken token) =>
        Task.Run<IReadOnlyList<string>>(async () =>
        {
            var root = Root(trustedRoot);
            var beside = new List<string>();
            foreach (var saved in record.Paths)
            {
                token.ThrowIfCancellationRequested();
                var full = Resolve(root, saved.Path);
                var after = record.After.FirstOrDefault(stamp => stamp.Path == saved.Path);
                var now = await StampAsync(trustedRoot, saved.Path, token);
                if (now.Content == after?.Content) await WriteBackAsync(full, saved, token);
                else if (saved.Content != null && now.Content != Hash(saved.Content))
                {
                    var name = Unused(full);
                    await File.WriteAllBytesAsync(name, saved.Content, token);
                    beside.Add(Path.GetRelativePath(root, name).Replace('\\', '/'));
                }
                if (now.Index == after?.Index) await IndexBackAsync(trustedRoot, saved, token);
            }
            return beside;
        }, token);

    // A renamed file's old name is changed by the discard as well, and another file can have taken it.
    private static string[] Touched(FileChange file)
    {
        var renamed = file.OriginalPath != null && file.Code.Contains('R');
        string[] paths = renamed ? [file.Path, file.OriginalPath!] : [file.Path];
        Check(paths);
        return paths;
    }

    // The path on disk. Refuses one that leads out of the repository through a link, or where a folder and a file
    // have changed places: Git would delete what is in the way.
    private static string Resolve(string root, string path)
    {
        var parts = path.Split('/');
        if (parts.Any(part => part is "" or "." or ".." || part.Equals(".git", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("This path cannot be discarded here.");
        var full = root;
        foreach (var part in parts[..^1])
        {
            full = Path.Combine(full, part);
            if (File.Exists(full) || new DirectoryInfo(full).LinkTarget != null)
                throw new IOException($"A file or a link is where the folder {part} should be.");
        }
        full = Path.Combine(full, parts[^1]);
        if (Directory.Exists(full)) throw new IOException($"A folder is where the file {path} should be.");
        return full;
    }

    private async Task<(string Mode, string Id)?> IndexAsync(Repository repository, string path, CancellationToken token)
    {
        var output = Encoding.UTF8.GetString(await OutputAsync(repository, token,
            "--literal-pathspecs", "ls-files", "--stage", "-z", "--", path));
        if (output.Length == 0) return null;
        var fields = output[..output.IndexOf('\t')].Split(' ');
        if (fields[0] == "160000" || fields[2] != "0") throw new InvalidDataException("This file cannot be discarded here.");
        return (fields[0], fields[1]);
    }

    private async Task<PathStamp> StampAsync(Repository repository, string path, CancellationToken token)
    {
        var full = Resolve(repository.RootPath, path);
        var info = new FileInfo(full);
        var content = info.LinkTarget != null ? "link " + info.LinkTarget
            : info.Exists ? Hash(await File.ReadAllBytesAsync(full, token)) : null;
        var entry = await IndexAsync(repository, path, token);
        return new(path, content, entry is { } e ? $"{e.Mode} {e.Id}" : null);
    }

    private static string Hash(byte[] content) => Convert.ToHexString(SHA256.HashData(content));

    private async Task<DiscardRecord> StampedAsync(Repository repository, DiscardRecord copy, CancellationToken token)
    {
        var after = new List<PathStamp>();
        foreach (var saved in copy.Paths) after.Add(await StampAsync(repository, saved.Path, token));
        return copy with { After = after };
    }

    // The copy has to be of what is about to go.
    private async Task UnchangedAsync(Repository repository, DiscardRecord copy, CancellationToken token)
    {
        foreach (var saved in copy.Paths)
        {
            var full = Resolve(repository.RootPath, saved.Path);
            var info = new FileInfo(full);
            var same = saved.LinkTarget != null ? info.LinkTarget == saved.LinkTarget
                : info.LinkTarget == null && (saved.Content == null ? !info.Exists
                    : info.Exists && (await File.ReadAllBytesAsync(full, token)).AsSpan().SequenceEqual(saved.Content));
            var entry = await IndexAsync(repository, saved.Path, token);
            if (same && entry != null)
                same = saved.IndexContent != null && entry.Value.Mode == saved.IndexMode
                    && (await OutputAsync(repository, token, "cat-file", "blob", entry.Value.Id)).AsSpan()
                        .SequenceEqual(saved.IndexContent);
            else if (same) same = saved.IndexContent == null;
            if (!same) throw new StaleDiffException();
        }
    }

    private async Task StillShowsAsync(string root, FileChange file, DiffShown shown, CancellationToken token)
    {
        var reader = new GitReader(Executable);
        var repository = new Repository(root);
        foreach (var (text, staged) in new[] { (shown.Staged, true), (shown.Unstaged, false) })
            if (text != null && await reader.WorkingDiffAsync(repository, file, staged, token, shown.IgnoredSpacing) != text)
                throw new StaleDiffException();
    }

    private async Task<bool> HasCommitAsync(Repository repository, CancellationToken token)
    {
        try
        {
            await OutputAsync(repository, token, "rev-parse", "--quiet", "--verify", "HEAD");
            return true;
        }
        catch (GitException)
        {
            return false;
        }
    }

    private static async Task WriteBackAsync(string full, SavedPath saved, CancellationToken token)
    {
        if (saved.Content == null && saved.LinkTarget == null)
        {
            File.Delete(full);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (saved.LinkTarget != null)
        {
            File.Delete(full);
            File.CreateSymbolicLink(full, saved.LinkTarget);
            return;
        }
        // Writing through a link would change the file it points at.
        if (new FileInfo(full).LinkTarget != null) File.Delete(full);
        await File.WriteAllBytesAsync(full, saved.Content!, token);
        if (!OperatingSystem.IsWindows() && saved.Permissions is { } permissions) File.SetUnixFileMode(full, permissions);
    }

    private async Task IndexBackAsync(Repository repository, SavedPath saved, CancellationToken token)
    {
        if (saved.IndexContent == null)
        {
            await RunAsync(repository, [], token, "update-index", "--force-remove", "--", saved.Path);
            return;
        }
        if (saved.IntentToAdd)
        {
            await RunAsync(repository, [], token, "--literal-pathspecs", "add", "--intent-to-add", "--", saved.Path);
            return;
        }
        // The object can have been cleaned away by now, so it is stored again first.
        var id = Encoding.ASCII.GetString(await OutputAsync(repository, token, saved.IndexContent,
            "hash-object", "-w", "--no-filters", "--stdin")).Trim();
        await RunAsync(repository, [], token, "update-index", "--add", "--cacheinfo", $"{saved.IndexMode},{id},{saved.Path}");
    }

    private static string Unused(string full)
    {
        var name = full + ".restored";
        for (var i = 2; Path.Exists(name); i++) name = $"{full}.restored{i}";
        return name;
    }

    private Task<byte[]> OutputAsync(Repository repository, CancellationToken token, params string[] arguments) =>
        OutputAsync(repository, token, [], arguments);

    private async Task<byte[]> OutputAsync(Repository repository, CancellationToken token, byte[] input,
        params string[] arguments)
    {
        var output = new MemoryStream();
        await RunAsync(repository, input, token, output, arguments);
        return output.ToArray();
    }
}
