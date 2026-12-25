using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// What a reset would do to the branch, the index and the files, each on its own.
public sealed partial class GitReader
{
    // Both sides of a path that differs. A side without it has a mode and an ID of zeros.
    internal sealed record SidesChange(char Action, string OldMode, string Mode, string Id)
    {
        public bool IsSubmodule => OldMode == "160000" || Mode == "160000";
        // Git calls it changed, but only its line endings are, and those are not in a commit.
        public bool OnlyEndings => Id.Length == 0;
    }

    internal Task<ResetPreview> PreviewResetAsync(Repository trustedRoot, string target, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            if (!IsId(target)) throw new InvalidDataException("Not a commit ID.");
            var (operation, _) = await OperationAsync(root, token);
            if (OperationRules.Blocked(operation, (await StagesAsync(root, token, "-u")).Count > 0) is { } reason)
                throw new InterruptedException(reason);
            var bisecting = await ValueAsync(root, token, "rev-parse", "--git-path", "BISECT_LOG") ?? throw new InvalidDataException();
            if (File.Exists(Path.GetFullPath(bisecting, root))) throw new InterruptedException("Finish the bisect first.");

            var head = await ValueAsync(root, token, "rev-parse", "--quiet", "--verify", "HEAD^{commit}")
                ?? throw new RefusedException("There is no commit to reset from yet.");
            if (await ValueAsync(root, token, "rev-parse", "--quiet", "--verify", target + "^{commit}") != target)
                throw new RefusedException("Git no longer has this commit.");
            var staged = await SidesAsync(root, token, "diff-index", "--cached", "--ita-invisible-in-index", head);
            var preview = new ResetPreview(await ValueAsync(root, token, "symbolic-ref", "--quiet", "HEAD"),
                await CommitAsync(root, head, token), await CommitAsync(root, target, token),
                await CompareAsync(trustedRoot, head, target, token))
            {
                Staged = Listed(staged),
                StagedKey = Key(staged)
            };
            preview = preview with { Pushed = await PushedAsync(root, head, target, preview.Commits.Ahead, token) };
            try
            {
                return await EffectsAsync(root, preview, staged, token);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException && !token.IsCancellationRequested)
            {
                // Too many to list, or a file or folder that cannot be read. The other two modes never write to files.
                return preview with
                {
                    Unstaged = null, FilesKey = null, StagedAfter = null, UnstagedAfter = null, Written = null, IndexHasMarks = true,
                    Uncertain = "Git could not list everything a reset of the files would change, so RepoLark does not do it."
                };
            }
        }, token);

    private async Task<ResetPreview> EffectsAsync(string root, ResetPreview preview, Dictionary<string, SidesChange> staged, CancellationToken token)
    {
        var target = preview.Target.Id;
        var unstaged = await UnstagedAsync(root, token);
        // From the target to the index and to the files. A file that Git does not track counts as missing.
        var index = await SidesAsync(root, token, "diff-index", "--cached", "--ita-invisible-in-index", target);
        var files = await SidesAsync(root, token, "diff", target);
        var marked = await MarkedAsync(root, token);

        bool OnlyAnnounced(string path) => unstaged.TryGetValue(path, out var change) && change.Action == 'A';
        var going = index.Where(pair => pair.Value.Action == 'A').Select(pair => pair.Key);
        // A tracked file that is gone can have a folder or a link in its place, or in the place of its folder.
        var replaced = unstaged.Keys.Where(path => index.GetValueOrDefault(path)?.Action != 'A' && !OnlyAnnounced(path)).ToArray();
        var coming = index.Where(pair => pair.Value.Action == 'D').Select(pair => pair.Key);
        return preview with
        {
            Unstaged = Listed(unstaged),
            FilesKey = FilesKey(root, unstaged, token),
            StagedAfter = ResetFiles.Of(Listed(index)),
            UnstagedAfter = ResetFiles.Of(files.Select(pair => new FileChange(pair.Key,
                // One taken out of the index only is still there to be compared once the index has it again.
                (pair.Value.Action == 'D' && File.Exists(Path.Combine(root, pair.Key)) ? 'M' : pair.Value.Action) + ".")).ToArray()),
            Written = ResetFiles.Of(files.Select(pair => new FileChange(pair.Key,
                pair.Value.Action switch { 'A' => "D.", 'D' => "A.", var other => $"{other}." })).ToArray()),
            LostStaged = Listed(staged.Where(pair => index.ContainsKey(pair.Key))),
            LostUnstaged = Listed(unstaged.Where(pair => files.ContainsKey(pair.Key) || pair.Value.OnlyEndings || OnlyAnnounced(pair.Key))),
            InTheWay = InTheWay(root, coming.Concat(replaced), going.Concat(replaced), token),
            Uncertain = Submodules(index, unstaged) ?? marked.Hidden ?? await MissingAsync(root, target, token),
            IndexHasMarks = marked.Any || unstaged.Keys.Any(OnlyAnnounced)
        };

        static string? Submodules(params Dictionary<string, SidesChange>[] changes) =>
            changes.SelectMany(some => some).Where(pair => pair.Value.IsSubmodule).Select(pair => pair.Key).Distinct().ToArray() is { Length: > 0 } names
                ? $"The submodule{(names.Length == 1 ? "" : "s")} {MergeRules.Names(names)} would have to change too, which RepoLark does not do. Use Git in a terminal." : null;
    }

    // From the index to the files, and what the status lists besides: a reset writes those again as well.
    internal async Task<Dictionary<string, SidesChange>> UnstagedAsync(string root, CancellationToken token)
    {
        var changes = await SidesAsync(root, token, "diff");
        var status = StatusParser.Parse(await RunAsync(root, token, "--no-optional-locks", "-c", "core.fsmonitor=false",
            "status", "--porcelain=v2", "--branch", "-z", "--untracked-files=no", "--no-renames"), token);
        foreach (var file in status.Files.Where(file => file.Unstaged)) changes.TryAdd(file.Path, new('M', "", "", ""));
        return changes;
    }

    // What differs, by path, from the first side to the second. A rename is the old name deleted and the new one added.
    // Files whose content is the same are left out, whatever their dates say.
    internal async Task<Dictionary<string, SidesChange>> SidesAsync(string root, CancellationToken token, params string[] command)
    {
        var fields = Encoding.UTF8.GetString(await RunAsync(root, token,
            ["--no-optional-locks", "-c", "core.fsmonitor=false", "-c", "diff.autoRefreshIndex=true", "-c", "diff.relative=false",
             command[0], "--raw", "-z", "--no-abbrev", "--no-renames", "--no-ext-diff", "--ignore-submodules=none", .. command[1..], "--"])).Split('\0');
        if (fields[^1].Length != 0 || fields.Length % 2 == 0) throw new InvalidDataException();
        var changes = new Dictionary<string, SidesChange>(StringComparer.Ordinal);
        for (var i = 0; i < fields.Length - 1; i += 2)
        {
            if (fields[i].Split(' ') is not [[':', .. var old], var mode, _, var id, { Length: > 0 } action]) throw new InvalidDataException();
            changes[fields[i + 1]] = new(action[0], old, mode, id);
        }
        return changes;
    }

    internal static string Key(Dictionary<string, SidesChange> changes) => Fingerprint(changes
        .Select(pair => $"{pair.Value.Action} {pair.Value.Mode} {pair.Value.Id} {pair.Key}"));

    private static FileChange[] Listed(IEnumerable<KeyValuePair<string, SidesChange>> changes) =>
        changes.Select(pair => new FileChange(pair.Key, $"{pair.Value.Action}.")).ToArray();

    // Tells whether any changed file was edited again.
    internal static string FilesKey(string root, Dictionary<string, SidesChange> unstaged, CancellationToken token) =>
        Fingerprint(unstaged.Select(pair =>
        {
            token.ThrowIfCancellationRequested();
            var file = new FileInfo(Path.Combine(root, pair.Key));
            if (file.LinkTarget != null) return $"{pair.Key}\0link {file.LinkTarget}";
            if (!file.Exists) return $"{pair.Key}\0{(Directory.Exists(file.FullName) ? "folder" : "none")}";
            using var content = file.OpenRead();
            var mode = OperatingSystem.IsWindows() ? default : file.UnixFileMode;
            return $"{pair.Key}\0{(int)mode} {Convert.ToHexStringLower(SHA256.HashData(content))}";
        }));

    private static string Fingerprint(IEnumerable<string> lines) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(lines.Order(StringComparer.Ordinal).Select(line => line + "\0")))));

    // Files that Git is told not to look at. Hidden says so when one is there: changes in it would go unseen.
    private async Task<(bool Any, string? Hidden)> MarkedAsync(string root, CancellationToken token)
    {
        // A letter, a space and the path. A small letter is assume-unchanged, and S is skip-worktree.
        var marked = Encoding.UTF8.GetString(await RunAsync(root, token, "ls-files", "-v", "-z")).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line[0] is 'S' or (>= 'a' and <= 'z')).Select(line => (Flag: line[0], Path: line[2..])).ToArray();
        var hidden = marked.Where(file => file.Flag != 'S' || Path.Exists(Path.Combine(root, file.Path))).Select(file => file.Path).ToArray();
        return (marked.Length > 0, hidden.Length == 0 ? null : $"Git is told not to look at {MergeRules.Names(hidden)} (assume-unchanged or "
            + "skip-worktree), so RepoLark cannot tell what would be lost there.");
    }

    // In a partial clone, files can be missing until they are needed, and a reset would stop halfway without a connection.
    private async Task<string?> MissingAsync(string root, string commit, CancellationToken token)
    {
        if ((await ExecuteAsync(root, token, 64 * 1024, ["config", "--get-regexp", @"^(remote\..*\.promisor|extensions\.partialclone)$"])).Code != 0)
            return null;
        var objects = Encoding.UTF8.GetString(await RunAsync(root, token, "rev-list", "--objects", "--missing=print", "--max-count=1", commit, "--"));
        return objects.Split('\n').Any(line => line.StartsWith('?'))
            ? "This partial clone has not downloaded every file of that commit, so the reset could stop halfway." : null;
    }

    // How many of the commits that leave a remote branch has.
    private async Task<int?> PushedAsync(string root, string head, string target, int leaving, CancellationToken token)
    {
        if (leaving == 0) return 0;
        try
        {
            return leaving - int.Parse(Encoding.ASCII.GetString(await RunAsync(root, token,
                "rev-list", "--count", head, "^" + target, "--not", "--remotes", "--")).Trim(), CultureInfo.InvariantCulture);
        }
        catch (GitException) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }
}
