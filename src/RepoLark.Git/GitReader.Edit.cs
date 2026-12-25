using System.Globalization;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// The latest commits as they would be edited, and what a new order of them would do.
public sealed partial class GitReader
{
    internal Task<EditRange> ReadRangeAsync(Repository trustedRoot, string first, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            if (!IsId(first)) throw new InvalidDataException("Not a commit ID.");
            var (operation, _) = await OperationAsync(root, token);
            if (OperationRules.Blocked(operation, (await StagesAsync(root, token, "-u")).Count > 0) is { } reason)
                throw new InterruptedException(reason);
            var bisecting = await ValueAsync(root, token, "rev-parse", "--git-path", "BISECT_LOG") ?? throw new InvalidDataException();
            if (File.Exists(Path.GetFullPath(bisecting, root))) throw new InterruptedException("Finish the bisect first.");
            if (!KnowsNewMessages(Encoding.UTF8.GetString(await RunAsync(root, token, "--version"))))
                throw new RefusedException("Editing commits needs Git 2.32 or newer.");

            var head = await ValueAsync(root, token, "rev-parse", "--quiet", "--verify", "HEAD^{commit}")
                ?? throw new RefusedException("There is no commit to edit yet.");
            if (await ValueAsync(root, token, "rev-parse", "--quiet", "--verify", first + "^{commit}") != first)
                throw new RefusedException("Git no longer has this commit.");
            if (!await SameAsync(root, token, "merge-base", "--is-ancestor", first, head))
                throw new RefusedException("This commit is not part of the branch you are on.");

            // One more than allowed, to notice that there are more.
            var later = first == head ? [] : await LogAsync(root, token, $"--max-count={EditRange.Limit}", $"{first}..{head}");
            var oldest = await CommitAsync(root, first, token);
            var commits = later.Append(oldest).Reverse().ToArray();
            if (commits.FirstOrDefault(commit => commit.Parents.Length > 1) is { } merge)
                throw new RefusedException($"{merge.ShortId} is a merge, and RepoLark only edits commits in a straight line. Choose a commit after it.");
            if (commits.Length > EditRange.Limit)
                throw new RefusedException($"That is more than {EditRange.Limit} commits. Choose a later one.");
            if (commits.Zip(commits.Skip(1)).Any(pair => pair.Second.Parents is not [var parent] || parent != pair.First.Id))
                throw new RefusedException("There is a merge after this commit, and RepoLark only edits commits in a straight line. Choose a later one.");

            var ids = commits.Select(commit => commit.Id).ToArray();
            var replaced = Encoding.ASCII.GetString(await RunAsync(root, token, "for-each-ref", "--format=%(refname)", "refs/replace"))
                .Split('\n').Select(name => name.TrimEnd('\r').Split('/')[^1]).ToHashSet(StringComparer.Ordinal);
            var written = await WrittenAsync(root, ids, token);
            foreach (var commit in commits)
                if (replaced.Contains(commit.Id) || !written[commit.Id].Parents.SequenceEqual(commit.Parents))
                    throw new RefusedException($"This clone does not have the real parents of {commit.ShortId}, or shows another commit in its place, so editing would lose them. Choose a later one.");

            if ((await SidesAsync(root, token, "diff-index", "--cached", head)).Count > 0 || (await UnstagedAsync(root, token)).Count > 0)
                throw new RefusedException("Commit, stash or discard your changes first.");
            if ((await MarkedAsync(root, token)).Hidden != null)
                throw new RefusedException("Git is told not to look at some files (assume-unchanged or skip-worktree), so RepoLark cannot tell what would be lost there.");
            if (await MissingAsync(root, head, token) != null)
                throw new RefusedException("This partial clone has not downloaded every file, so the edit could stop halfway.");
            await RequireRoomAsync(root, ids, head, token);

            var known = await DescribedAsync(root, ids, token);
            var pushed = await UnpushedAsync(root, ids, token);
            var basis = oldest.Parents.FirstOrDefault();
            return new EditRange(await ValueAsync(root, token, "symbolic-ref", "--quiet", "HEAD"), basis == null ? null : await CommitAsync(root, basis, token),
                basis == null ? await EmptyTreeAsync(root, token) : await ValueAsync(root, token, "rev-parse", "--verify", basis + "^{tree}") ?? throw new InvalidDataException(),
                commits.Select(commit => new EditableCommit(commit, known[commit.Id].Message, known[commit.Id].Tree, known[commit.Id].Identity)
                {
                    Signed = written[commit.Id].Signed,
                    Pushed = pushed == null ? null : !pushed.Contains(commit.Id)
                }).ToArray())
            {
                Refs = await RefsAtAsync(root, ids, token),
                Signs = await ValueAsync(root, token, "config", "--type=bool", "--get", "commit.gpgSign") == "true"
            };
        }, token);

    // "fixup -C", which gives a combined commit its message without an editor, came with 2.32.
    internal static bool KnowsNewMessages(string version)
    {
        var numbers = version.Trim().Split(' ').ElementAtOrDefault(2)?.Split('.') ?? [];
        return numbers.Length > 1 && int.TryParse(numbers[0], CultureInfo.InvariantCulture, out var major)
            && int.TryParse(numbers[1], CultureInfo.InvariantCulture, out var minor) && (major, minor).CompareTo((2, 32)) >= 0;
    }

    // Git writes files of the older commits on the way, and over an ignored one without a word.
    private async Task RequireRoomAsync(string root, string[] ids, string head, CancellationToken token)
    {
        var touched = Encoding.UTF8.GetString(await RunLimitedAsync(root, token, 16 * 1024 * 1024,
                ["diff-tree", "--stdin", "--root", "-r", "-z", "--no-commit-id", "--name-only", "--no-renames", "--no-ext-diff"],
                input: Encoding.ASCII.GetBytes(string.Concat(ids.Select(id => id + "\n")))))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var tracked = await TrackedAsync(root, head, token);
        if (InTheWay(root, touched.Where(path => !tracked.Contains(path)), touched.Where(tracked.Contains), token) is { Length: > 0 } files)
            throw new RefusedException($"The older commits have {MergeRules.Names(files)}, which Git does not track now and would write over. "
                + $"Move {(files.Length == 1 ? "it" : "them")} first, or choose a later commit.");
    }

    // What the commits themselves say, whatever a shallow clone or a replacement shows.
    private async Task<Dictionary<string, (string[] Parents, bool Signed)>> WrittenAsync(string root, string[] ids, CancellationToken token)
    {
        var output = await RunLimitedAsync(root, token, 16 * 1024 * 1024, ["--no-replace-objects", "cat-file", "--batch"],
            input: Encoding.ASCII.GetBytes(string.Concat(ids.Select(id => id + "\n"))));
        var written = new Dictionary<string, (string[], bool)>(StringComparer.Ordinal);
        for (var at = 0; at < output.Length;)
        {
            // "id commit size", the content and a line break.
            var line = Array.IndexOf(output, (byte)'\n', at);
            if (line < 0 || Encoding.ASCII.GetString(output, at, line - at).Split(' ') is not [var id, "commit", var length]
                || !int.TryParse(length, NumberStyles.None, CultureInfo.InvariantCulture, out var size)) throw new InvalidDataException();
            var headers = Encoding.UTF8.GetString(output, line + 1, size).Split('\n').TakeWhile(header => header.Length > 0).ToArray();
            written[id] = (headers.Where(header => header.StartsWith("parent ", StringComparison.Ordinal)).Select(header => header["parent ".Length..]).ToArray(),
                headers.Any(header => header.StartsWith("gpgsig", StringComparison.Ordinal)));
            at = line + 1 + size + 1;
        }
        return written.Count == ids.Length ? written : throw new InvalidDataException();
    }

    // The whole message, the tree, and who wrote it when.
    internal async Task<Dictionary<string, (string Message, string Tree, string Identity, string[] Parents)>> DescribedAsync(string root,
        IReadOnlyCollection<string> ids, CancellationToken token)
    {
        if (ids.Count == 0) return [];
        var bytes = await RunAsync(root, token, ["--no-pager", "log", "--no-walk=unsorted", "--no-color", "--no-show-signature", "--no-notes",
            "--no-patch", "--encoding=UTF-8", "-z", "--format=%H%x00%P%x00%T%x00%an%x00%ae%x00%ad%x00%B", "--date=raw", .. ids, "--"]);
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new RefusedException("A message here is not valid text, so RepoLark cannot keep it. Edit these commits with Git instead.");
        }
        var fields = text.Split('\0');
        if (fields[^1].Length != 0 || (fields.Length - 1) % 7 != 0) throw new InvalidDataException();
        return fields[..^1].Chunk(7).ToDictionary(commit => commit[0], commit => (commit[6].TrimEnd('\r', '\n'), commit[2],
            string.Join('\n', commit[3..6]), commit[1].Split(' ', StringSplitOptions.RemoveEmptyEntries)), StringComparer.Ordinal);
    }

    // Those that no remote branch had at the last fetch. Null when Git cannot tell.
    private async Task<HashSet<string>?> UnpushedAsync(string root, string[] ids, CancellationToken token)
    {
        try
        {
            return Encoding.ASCII.GetString(await RunAsync(root, token, ["rev-list", .. ids, "--not", "--remotes", "--"]))
                .Split('\n').Select(line => line.TrimEnd('\r')).Where(ids.Contains).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is GitException or InvalidDataException && !token.IsCancellationRequested)
        {
            return null;
        }
    }

    // The other branches and the tags at one of the commits.
    private async Task<EditRef[]> RefsAtAsync(string root, string[] ids, CancellationToken token) =>
        Encoding.UTF8.GetString(await RunAsync(root, token, "for-each-ref",
                "--format=%(HEAD)%00%(refname)%00%(symref)%00%(objectname)%00%(*objectname)", "refs/heads", "refs/tags"))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split('\0'))
            .Where(fields => fields is [not "*", _, "", _, _])
            .Select(fields => (Name: fields[1], Commit: fields[4].Length > 0 ? fields[4] : fields[3]))
            .Where(found => ids.Contains(found.Commit))
            .Select(found => new EditRef(found.Name.Split('/', 3)[2], found.Name.StartsWith("refs/tags/", StringComparison.Ordinal), found.Commit)).ToArray();

    internal Task<EditForecast> ForecastAsync(Repository trustedRoot, EditRange range, IReadOnlyList<EditStep> steps, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            if (EditRules.Blocked(range, steps) is { } reason) return new EditForecast(true) { Blocked = reason };
            var parents = range.Commits.Zip([range.BaseTree, .. range.Commits.Select(commit => commit.Tree)])
                .ToDictionary(pair => pair.First.Id, pair => pair.Second, StringComparer.Ordinal);
            var plan = EditRules.Plan(range, steps);
            // The files so far, and a commit that has them.
            var now = range.BaseTree;
            foreach (var planned in plan)
            {
                var start = now;
                foreach (var source in planned.Sources)
                {
                    token.ThrowIfCancellationRequested();
                    var (before, first) = (now, source == planned.Sources[0]);
                    // On the files it was made on, a commit always gives its own.
                    if (parents[source.Id] == now) now = source.Tree;
                    else if (source.Tree != parents[source.Id])
                    {
                        var merged = await TryMergeAsync(root, await HoldingAsync(root, parents[source.Id], token), await HoldingAsync(root, now, token), source.Id, token);
                        var root0 = range.Base == null && planned == plan[0] && first;
                        if (merged is not { } result)
                            // Git leaves an empty commit below when the very first one conflicts.
                            return root0 ? new(false) { Blocked = $"This version of Git cannot tell whether {source.Commit.ShortId} can be the first commit of the repository." } : new(false);
                        if (result.Conflicts.Length > 0)
                            return new(true)
                            {
                                Conflict = source.Commit, Files = result.Conflicts,
                                Blocked = root0 ? $"{source.Commit.ShortId} cannot be the first commit of the repository, as it changes what an earlier one adds." : null
                            };
                        now = result.Tree;
                    }
                    if (first ? now == before && source.Tree != parents[source.Id] : now == start && now != before)
                        return new(true)
                        {
                            Blocked = first ? $"Nothing would be left of {source.Commit.ShortId} there, as the commits before it already have its changes."
                                : $"Nothing would be left of {planned.Sources[0].Commit.ShortId} once {source.Commit.ShortId} is combined with it, as one takes back the other."
                        };
                }
            }
            return new EditForecast(true) { FilesDiffer = now != range.Commits[^1].Tree };
        }, token);

    // A commit with those files, which no branch or log ever names. Git merges commits only.
    private async Task<string> HoldingAsync(string root, string tree, CancellationToken token) =>
        await ValueAsync(root, token, "-c", "user.name=RepoLark", "-c", "user.email=repolark@localhost", "-c", "i18n.commitEncoding=UTF-8",
            "commit-tree", tree, "-m", "RepoLark") ?? throw new InvalidDataException();
}
