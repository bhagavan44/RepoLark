using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// The two versions behind a diff, for what its text cannot show. Nothing here runs a filter, so Git LFS is never asked
// for content: a pointer's object is only looked for in the local folder where Git LFS keeps it.
public sealed partial class GitReader : IFileContentReader
{
    private const int DiskReads = 3;

    // A Git without GIT_NO_LAZY_FETCH would ask the remote of a partial clone for a missing object.
    private static readonly string[] Offline = ["-c", "protocol.allow=never", .. new[] { "https", "http", "ssh", "git", "file", "ext" }
        .SelectMany(name => new[] { "-c", $"protocol.{name}.allow=never" })];

    // One side as Git names it. OnDisk stands for the file in the working tree.
    private sealed record Endpoint(string Mode, string? Id, bool OnDisk = false)
    {
        public static readonly Endpoint None = new("000000", null);
        public bool IsFile => OnDisk || Id == null || Mode.StartsWith("100", StringComparison.Ordinal);
    }

    private sealed record EndpointPair(ComparedPart Part, Endpoint Old, Endpoint New);

    public Task<FileContents> WorkingContentsAsync(Repository trustedRoot, FileChange file, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var pairs = new List<EndpointPair>();
            var disk = new Endpoint("100644", null, OnDisk: true);
            if (file.Conflict)
            {
                var sides = (await StagesAsync(root, token, "-u", file.Path)).GetValueOrDefault(file.Path) ?? [];
                var (operation, _) = await OperationAsync(root, token);
                var (mine, theirs) = operation == GitOperation.Rebase ? (3, 2) : (2, 3);
                Endpoint Side(int stage) => sides.TryGetValue(stage, out var side) ? new(side.Mode, side.Id) : Endpoint.None;
                pairs.Add(new(ComparedPart.Conflict, Side(mine), Side(theirs)));
            }
            else if (file.Untracked)
            {
                if (!file.Path.EndsWith('/')) pairs.Add(new(ComparedPart.NotStaged, Endpoint.None, disk));
            }
            else
            {
                if (file.Staged)
                    pairs.Add(await EndpointsAsync(root, ComparedPart.Staged, file, token, "--no-optional-locks", "--literal-pathspecs",
                        "-c", "core.fsmonitor=false", "diff", "--cached"));
                if (file.Unstaged)
                {
                    // Not git diff, which would run the filters on the file.
                    var path = file.Code[1] == 'R' && file.OriginalPath != null ? file.OriginalPath : file.Path;
                    var index = (await StagesAsync(root, token, "-s", path)).GetValueOrDefault(path);
                    // Only the name of a file can be staged, and the index then has an empty blob for it.
                    var old = file.Code[1] != 'A' && index?.TryGetValue(0, out var entry) == true ? new(entry.Mode, entry.Id) : Endpoint.None;
                    pairs.Add(new(ComparedPart.NotStaged, old, disk));
                }
            }
            return await ReadContentsAsync(root, pairs, file.Path, token);
        }, token);

    public Task<FileContents> CommitContentsAsync(Repository trustedRoot, Commit commit, FileChange file, CancellationToken token,
        string? baseId = null) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            return await ReadContentsAsync(root, [await CommittedAsync(root, ComparedPart.Commit, Revisions(commit, baseId), file, token)], null, token);
        }, token);

    public Task<FileContents> StashContentsAsync(Repository trustedRoot, StashEntry stash, FileChange file, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var (from, index) = Parts(stash);
            var pairs = new List<EndpointPair>();
            if (file.Untracked)
            {
                if (stash.Untracked is { } untracked) pairs.Add(await CommittedAsync(root, ComparedPart.NotStaged, [untracked], file, token));
            }
            else
            {
                if (file.Staged) pairs.Add(await CommittedAsync(root, ComparedPart.Staged, [from, index], file, token));
                if (file.Unstaged) pairs.Add(await CommittedAsync(root, ComparedPart.NotStaged, [index, stash.Id], file, token));
            }
            return await ReadContentsAsync(root, pairs, null, token);
        }, token);

    private Task<EndpointPair> CommittedAsync(string root, ComparedPart part, string[] revisions, FileChange file, CancellationToken token) =>
        EndpointsAsync(root, part, file, token, ["--literal-pathspecs", "diff-tree", "--root", "-r", "--no-commit-id", .. revisions]);

    // The blobs that Git compares for the file, found the way its diff finds them.
    private async Task<EndpointPair> EndpointsAsync(string root, ComparedPart part, FileChange file, CancellationToken token, params string[] command)
    {
        string[] paths = file.OriginalPath == null ? [file.Path] : [file.OriginalPath, file.Path];
        var fields = Encoding.UTF8.GetString(await RunAsync(root, token,
            [.. command, "--raw", "-z", "--no-abbrev", "-M", "--no-ext-diff", "--no-textconv", "--", .. paths])).Split('\0');
        Endpoint old = Endpoint.None, current = Endpoint.None, gone = Endpoint.None;
        var found = false;
        for (var i = 0; i + 1 < fields.Length;)
        {
            if (fields[i].TrimStart(':').Split(' ') is not [var fromMode, var toMode, var from, var to, var action]) throw new InvalidDataException();
            Endpoint Of(string mode, string id) => id.All(c => c == '0') ? Endpoint.None : IsId(id) ? new(mode, id) : throw new InvalidDataException();
            var renamed = action[0] is 'R' or 'C';
            var path = fields[i + (renamed ? 2 : 1)];
            i += renamed ? 3 : 2;
            if (path == file.Path) (old, current, found) = (Of(fromMode, from), Of(toMode, to), true);
            else if (path == file.OriginalPath) gone = Of(fromMode, from);
        }
        if (!found) throw new IOException("The file changed since it was listed.");
        // By itself, a pair can fall short of what makes a rename in the whole diff.
        return new(part, old.Id == null ? gone : old, current);
    }

    // Working is the path of a file whose attributes count. Those of an old commit can have been others.
    private async Task<FileContents> ReadContentsAsync(string root, IReadOnlyList<EndpointPair> pairs, string? working, CancellationToken token)
    {
        var disk = working != null && pairs.Any(pair => pair.New.OnDisk) ? await ReadDiskAsync(root, working, token) : null;
        pairs = pairs.Where(pair => pair.Old.IsFile && pair.New.IsFile && (disk != null || !pair.New.OnDisk)).ToArray();
        if (pairs.Count == 0) return new([]);
        var blobs = await BlobsAsync(root, pairs.SelectMany(pair => new[] { pair.Old.Id, pair.New.Id }).OfType<string>().Distinct().ToArray(), token);
        var assigned = working != null && await IsAssignedAsync(root, working, token);

        LfsFolder? folder = null;
        var versions = new Dictionary<Endpoint, FileVersion>();
        foreach (var endpoint in pairs.SelectMany(pair => new[] { pair.Old, pair.New }).Distinct())
        {
            var version = endpoint.OnDisk ? disk! : endpoint.Id == null ? FileVersion.Absent : blobs[endpoint.Id];
            if (version.State is ContentState.Read or ContentState.TooLarge)
            {
                if (version.Content is { } content && LfsPointer.Parse(content) is { } pointer)
                    version = await InFolderAsync(folder ??= await LfsFolderAsync(root, token), version with { PointerOnDisk = endpoint.OnDisk }, pointer, token);
                else if (assigned)
                    version = endpoint.OnDisk
                        ? version with
                        {
                            Lfs = LfsState.OnDisk,
                            Pointer = version.Content is { } bytes ? new(Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length) : null
                        }
                        : version with { Lfs = LfsState.NotUsed };
            }
            versions[endpoint] = version;
        }
        var contents = new FileContents(pairs.Select(pair => new VersionPair(pair.Part, versions[pair.Old], versions[pair.New])).ToArray());
        return contents.UsesLfs ? contents with { LfsInstalled = IsLfsInstalled() } : contents;
    }

    private async Task<Dictionary<string, FileVersion>> BlobsAsync(string root, string[] ids, CancellationToken token)
    {
        var versions = new Dictionary<string, FileVersion>(StringComparer.Ordinal);
        if (ids.Length == 0) return versions;
        // Sizes first, so that a large blob is never read.
        foreach (var id in ids)
        {
            var version = new FileVersion(ContentState.NotInRepository) { Id = id };
            // In a partial clone Git fails for an object it may not download. Elsewhere it says that one is missing.
            var (code, output, _) = await ExecuteAsync(root, token, 4096, [.. Offline, "cat-file", "--batch-check"], Encoding.ASCII.GetBytes(id + "\n"));
            var line = Encoding.ASCII.GetString(output).TrimEnd('\r', '\n');
            if (code == 0 && !line.EndsWith(" missing", StringComparison.Ordinal))
            {
                if (line.Split(' ') is not [_, "blob", var length]
                    || !long.TryParse(length, NumberStyles.None, CultureInfo.InvariantCulture, out var size)) throw new InvalidDataException();
                version = version with { State = size > FileContents.Limit ? ContentState.TooLarge : ContentState.Read, Size = size };
                if (version.State == ContentState.Read)
                    version = version with { Content = await RunLimitedAsync(root, token, FileContents.Limit, [.. Offline, "cat-file", "blob", id]) };
            }
            versions[id] = version;
        }
        return versions;
    }

    // The file as it is on disk, in one piece. One that is being written is read again.
    // Null for a link, which has no content of its own to show.
    private static async Task<FileVersion?> ReadDiskAsync(string root, string path, CancellationToken token)
    {
        var parts = path.Split('/');
        if (parts.Any(part => part is "" or "." or "..")) throw new InvalidDataException();
        var full = root;
        foreach (var part in parts)
        {
            full = Path.Combine(full, part);
            // Git follows none here, and what they lead to can be anywhere.
            if (new FileInfo(full).LinkTarget != null) return null;
        }
        for (var i = 0; i < DiskReads; i++)
        {
            if (i > 0) await Task.Delay(100, token);
            var before = new FileInfo(full);
            if (!before.Exists) return FileVersion.Absent;
            if (before.Length > FileContents.Limit) return new(ContentState.TooLarge) { Size = before.Length };
            byte[] content;
            try
            {
                content = await ReadWholeAsync(before, token);
            }
            catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException or EndOfStreamException)
            {
                continue;
            }
            var after = new FileInfo(full);
            if (after.Exists && (after.Length, after.LastWriteTimeUtc) == (before.Length, before.LastWriteTimeUtc))
                return new(ContentState.Read) { Size = content.Length, Content = content };
        }
        return new(ContentState.Changing);
    }

    private static async Task<byte[]> ReadWholeAsync(FileInfo file, CancellationToken token)
    {
        // Nothing to open, and a pipe, which has no length either, would never answer.
        if (file.Length == 0) return [];
        await using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous);
        var content = new byte[file.Length];
        await stream.ReadExactlyAsync(content, token);
        return content;
    }

    private async Task<bool> IsAssignedAsync(string root, string path, CancellationToken token) =>
        Encoding.UTF8.GetString(await RunAsync(root, token, "check-attr", "-z", "filter", "--", path)).Split('\0') is [_, _, "lfs", ..];

    // Null for a folder that is not looked in.
    private sealed record LfsFolder(string? Path);

    private async Task<LfsFolder> LfsFolderAsync(string root, CancellationToken token)
    {
        var common = Path.GetFullPath(Encoding.UTF8.GetString(await RunAsync(root, token, "rev-parse", "--git-common-dir")).TrimEnd('\r', '\n'), root);
        var (code, output, error) = await ExecuteAsync(root, token, 64 * 1024, ["config", "--type=path", "-z", "--get", "lfs.storage"]);
        // It exits with 1 when nothing is set.
        if (code is not (0 or 1)) throw new GitException("Git command failed.", error);
        return new(StoragePath(common, code == 1 ? "" : Encoding.UTF8.GetString(output).TrimEnd('\0')));
    }

    // A full path on this computer, or a folder inside the Git directory. A network share is neither, as opening it
    // contacts another computer, and a relative path that leads out of the Git directory is not one to guess at.
    internal static string? StoragePath(string common, string setting)
    {
        if (setting.Length == 0) return Path.Combine(common, "lfs");
        if (setting.StartsWith(@"\\", StringComparison.Ordinal) || setting.StartsWith("//", StringComparison.Ordinal)) return null;
        if (Path.IsPathFullyQualified(setting)) return Path.GetFullPath(setting);
        if (Path.IsPathRooted(setting)) return null;
        var inside = Path.GetFullPath(setting, common);
        return inside.StartsWith(Path.TrimEndingDirectorySeparator(common) + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? inside : null;
    }

    private static async Task<FileVersion> InFolderAsync(LfsFolder folder, FileVersion version, LfsPointer pointer, CancellationToken token)
    {
        version = version with { Pointer = pointer, Size = pointer.Size, Content = null, Lfs = LfsState.NotCached };
        if (folder.Path == null) return version with { Lfs = LfsState.FolderUnknown };
        var file = new FileInfo(Path.Combine(folder.Path, "objects", pointer.Oid[..2], pointer.Oid[2..4], pointer.Oid));
        if (!file.Exists || file.LinkTarget != null) return version;
        if (file.Length != pointer.Size) return version with { Lfs = LfsState.Damaged };
        if (file.Length > FileContents.Limit) return version with { Lfs = LfsState.CachedUnchecked, State = ContentState.TooLarge };
        byte[] content;
        try
        {
            content = await ReadWholeAsync(file, token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return version;
        }
        return Convert.ToHexStringLower(SHA256.HashData(content)) == pointer.Oid
            ? version with { Lfs = LfsState.Cached, Content = content } : version with { Lfs = LfsState.Damaged };
    }

    private string? _lfsFoundFor;

    // Looks for the program without running it. Once found it is not looked for again.
    private bool IsLfsInstalled()
    {
        var git = Executable;
        if (_lfsFoundFor == git) return true;
        if (!LfsPlaces(git, Environment.GetEnvironmentVariable("PATH")).Any(File.Exists)) return false;
        _lfsFoundFor = git;
        return true;
    }

    // Git runs it from PATH, or from its own folders. Git for Windows brings it along.
    internal static IEnumerable<string> LfsPlaces(string git, string? searchPath)
    {
        var name = OperatingSystem.IsWindows() ? "git-lfs.exe" : "git-lfs";
        var beside = Path.GetDirectoryName(git)!;
        var up = Path.GetDirectoryName(beside) ?? beside;
        string[] own = [beside, Path.Combine(up, "libexec", "git-core"), Path.Combine(up, "lib", "git-core"),
            .. OperatingSystem.IsWindows() ? new[] { "mingw64", "clangarm64" }.SelectMany(part => new[]
                { Path.Combine(up, part, "bin"), Path.Combine(up, part, "libexec", "git-core") }) : []];
        return (searchPath ?? "").Split(Path.PathSeparator).Select(folder => folder.Trim('"')).Where(Path.IsPathFullyQualified)
            .Concat(own).Select(folder => Path.Combine(folder, name));
    }
}
