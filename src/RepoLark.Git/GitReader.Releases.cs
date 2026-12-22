using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

public sealed partial class GitReader : IReleaseReader
{
    // Enough titles to tell what the next version should be, without reading a long history twice over.
    private const int TitlesRead = 10_000;

    // Whether the first stage has a commit's change, by the first stage's commit and the commit. Two ids always
    // give the same answer.
    private readonly ConcurrentDictionary<(string First, string Commit), bool> _present = new();
    private (string Executable, string Version)? _version;

    // Tests raise it, to stand for an older Git.
    internal Version TriesCommitsSince { get; set; } = GitVersions.TriesCommits;

    public Task<MissingCheck?> MissingCommitsAsync(Repository trustedRoot, ReleaseState state, CancellationToken token) =>
        Task.Run<MissingCheck?>(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var version = _version is var (executable, read) && executable == Executable ? read : null;
            if (version == null) _version = (Executable, version = await VersionAsync(token));
            if (!GitVersions.ChecksMissingCommits(version, TriesCommitsSince)) return null;

            // The first stage the repository has, and those after it.
            var stages = state.Stages.Select((stage, index) => (stage.Tip, Index: index))
                .Where(stage => stage.Tip != null).ToArray();
            if (stages.Length < 2) return MissingCheck.None;
            var first = stages[0].Tip!;
            var tree = Encoding.ASCII.GetString(await RunAsync(root, token, "rev-parse", "--verify", first + "^{tree}")).Trim();
            var missing = new List<MissingCommit>();
            var tried = new HashSet<string>(StringComparer.Ordinal);
            var complete = true;
            foreach (var (tip, index) in stages.Skip(1))
            {
                // With the same content the first stage lacks nothing from this one.
                if (await SameAsync(root, token, "diff", "--quiet", "--no-renames", "--no-ext-diff", "--no-textconv",
                        "--ignore-submodules=none", first, tip!, "--")) continue;
                var lines = Encoding.ASCII.GetString(await RunAsync(root, token, "rev-list", "--topo-order", "--parents",
                        "--no-merges", $"--max-count={MissingCheck.Checked + 1}", $"{first}..{tip}", "--"))
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length > MissingCheck.Checked) complete = false;
                var candidates = new List<(string Id, string? Parent)>();
                foreach (var line in lines.Take(MissingCheck.Checked))
                {
                    var ids = line.TrimEnd('\r').Split(' ');
                    if (!ids.All(IsId)) throw new InvalidDataException();
                    // A commit is listed once, under the earliest stage that has it.
                    if (tried.Add(ids[0])) candidates.Add((ids[0], ids.Length > 1 ? ids[1] : null));
                }
                var found = await LackedAsync(root, first, tree, candidates, token);
                if (found.Count == 0) continue;
                var commits = await LogAsync(root, token, ["--no-walk=unsorted", .. found]);
                var order = found.Select((id, i) => (id, i)).ToDictionary(pair => pair.id, pair => pair.i);
                missing.AddRange(commits.OrderBy(commit => order[commit.Id]).Select(commit => new MissingCommit(commit, index)));
            }
            return new(missing, complete);
        }, token);

    // The candidates whose change the first stage lacks, in their order. Each is tried on it without touching any
    // files: where the tree comes out unchanged, the change is there. One Git process tries them all.
    private async Task<List<string>> LackedAsync(string root, string first, string tree,
        IReadOnlyList<(string Id, string? Parent)> candidates, CancellationToken token)
    {
        // A commit without a parent has no change to carry over, so it is reported.
        var asked = candidates.Where(c => c.Parent != null && !_present.ContainsKey((first, c.Id))).ToArray();
        if (asked.Length > 0)
        {
            var input = Encoding.ASCII.GetBytes(string.Concat(asked.Select(c => $"{c.Parent} -- {first} {c.Id}\n")));
            var output = await RunLimitedAsync(root, token, 16 * 1024 * 1024,
                ["merge-tree", "--stdin", "--no-messages", "--name-only"], input: input);
            // For each: whether it was clean, the tree, the files in conflict and then an empty field.
            var fields = Encoding.UTF8.GetString(output).Split('\0');
            var at = 0;
            string Next() => at < fields.Length ? fields[at++] : throw new InvalidDataException();
            foreach (var candidate in asked)
            {
                var status = Next();
                var result = Next();
                if (status is not ("0" or "1") || !IsId(result)) throw new InvalidDataException();
                while (Next().Length > 0) { }
                _present[(first, candidate.Id)] = status == "1" && result == tree;
            }
        }
        return candidates.Where(c => c.Parent == null || !_present[(first, c.Id)]).Select(c => c.Id).ToList();
    }

    public Task<ReleaseState> ReleaseStateAsync(Repository trustedRoot, Workflow workflow, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var remote = await ReleaseRemoteAsync(root, token);
            var branches = remote == null ? [] : await RemoteActivityAsync(root, remote, token);
            var resolved = BranchPattern.Resolve(workflow, branches);
            // Commits are compared by id, so that a fetch part way through cannot mix two readings.
            var tips = branches.ToDictionary(branch => branch.Name, branch => branch.Tip!, StringComparer.Ordinal);

            var stages = new List<StageWaiting>();
            for (var i = 0; i < resolved.Count; i++)
            {
                var (stage, branch) = resolved[i];
                var next = branch == null ? null : BranchPattern.Next(resolved, i)?.Branch;
                stages.Add(new(stage, branch, next,
                    next == null ? null : await BetweenAsync(root, tips[next], tips[branch!], token))
                {
                    Tip = branch == null ? null : tips[branch],
                    NextTip = next == null ? null : tips[next]
                });
            }

            var unreleased = workflow.Release.Enabled && resolved is [.., { Branch: { } last }]
                ? await UnreleasedAsync(root, tips[last], workflow.Release.TagFormat, token)
                : null;
            // Git applies the user's rewrites of addresses, so this is where it would really go.
            var web = remote == null ? null : WebRemote.FromUrl(Encoding.UTF8.GetString(
                await RunAsync(root, token, "remote", "get-url", remote)).Split('\n')[0]);
            return new ReleaseState(remote, stages, unreleased) { Web = web };
        }, token);

    // origin, or the only remote there is.
    private async Task<string?> ReleaseRemoteAsync(string root, CancellationToken token)
    {
        var names = Encoding.UTF8.GetString(await RunAsync(root, token, "remote"))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(name => name.TrimEnd('\r')).ToArray();
        return names.Contains("origin") ? "origin" : names.Length == 1 ? names[0] : null;
    }

    private async Task<IReadOnlyList<BranchActivity>> RemoteActivityAsync(string root, string remote,
        CancellationToken token)
    {
        var prefix = $"refs/remotes/{remote}/";
        var output = await RunAsync(root, token, "for-each-ref",
            "--format=%(refname)%00%(symref)%00%(committerdate:unix)%00%(objectname)", $"refs/remotes/{remote}");
        var branches = new List<BranchActivity>();
        foreach (var line in Encoding.UTF8.GetString(output).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.TrimEnd('\r').Split('\0');
            if (fields.Length != 4 || !fields[0].StartsWith(prefix, StringComparison.Ordinal) || !IsId(fields[3]))
                throw new InvalidDataException();
            if (fields[1].Length != 0) continue; // Skip aliases such as origin/HEAD.
            branches.Add(new(fields[0][prefix.Length..], FromUnix(fields[2]) ?? DateTimeOffset.MinValue) { Tip = fields[3] });
        }
        return branches;
    }

    // What one stage has that the next lacks.
    private async Task<PendingChanges> BetweenAsync(string root, string next, string stage, CancellationToken token)
    {
        // With the same content nothing is waiting, which also covers a squash that brought everything across.
        // Looking for renames would read file contents, which a partial clone may not have.
        if (await SameAsync(root, token, "diff", "--quiet", "--no-renames", "--no-ext-diff", "--no-textconv",
                "--ignore-submodules=none", next, stage, "--")) return PendingChanges.None;
        string[] range = ["--cherry-pick", "--right-only", "--no-merges", $"{next}...{stage}"];
        var count = int.Parse(Encoding.ASCII.GetString(await RunAsync(root, token,
            ["rev-list", "--count", .. range, "--"])).Trim(), CultureInfo.InvariantCulture);
        if (count == 0) return PendingChanges.None;
        return new(count, (await TimesAsync(root, token, range)).Min(),
            await LogAsync(root, token, [$"--max-count={PendingChanges.Listed}", .. range]));
    }

    private async Task<Unreleased> UnreleasedAsync(string root, string branch, string format, CancellationToken token)
    {
        var last = await LastReleaseAsync(root, branch, format, token);
        string[] range = ["--no-merges", last == null ? branch : $"refs/tags/{last.Name}..{branch}"];
        var times = await TimesAsync(root, token, range);
        if (times.Count == 0) return new(last, PendingChanges.None, VersionBump.Patch);
        var footers = Encoding.ASCII.GetString(await RunAsync(root, token,
            ["rev-list", "--count", "--extended-regexp", "--grep=^BREAKING[ -]CHANGE: ", .. range, "--"])).Trim();
        var changes = new PendingChanges(times.Count, times.Min(),
            await LogAsync(root, token, [$"--max-count={PendingChanges.Listed}", .. range]));
        var titles = await LogLinesAsync(root, token, "%s", [$"--max-count={TitlesRead}", .. range]);
        return new(last, changes, NextVersion.Bump(titles, footers != "0"));
    }

    // The highest version among the release tags the branch holds. A tag made on another line of work is not one
    // of its releases.
    private async Task<ReleaseTag?> LastReleaseAsync(string root, string branch, string format, CancellationToken token)
    {
        var output = await RunAsync(root, token, "for-each-ref", $"--merged={branch}",
            "--format=%(refname)%00%(creatordate:unix)", "refs/tags");
        var releases = new List<ReleaseTag>();
        foreach (var line in Encoding.UTF8.GetString(output).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            token.ThrowIfCancellationRequested();
            var fields = line.TrimEnd('\r').Split('\0');
            if (fields.Length != 2 || !fields[0].StartsWith("refs/tags/", StringComparison.Ordinal))
                throw new InvalidDataException();
            var name = fields[0]["refs/tags/".Length..];
            if (TagFormat.Read(format, name) is { } version) releases.Add(new(name, version, FromUnix(fields[1])));
        }
        return releases.OrderByDescending(tag => tag.Version).ThenBy(tag => tag.Name, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    // When every commit in a range was committed, to count them and find the oldest. This is read in full, so it
    // asks for nothing else.
    private async Task<List<DateTimeOffset?>> TimesAsync(string root, CancellationToken token, string[] range) =>
        (await LogLinesAsync(root, token, "%ct", range)).Select(FromUnix).ToList();

    // One field of each commit. Neither a time nor a title holds a line break.
    private async Task<string[]> LogLinesAsync(string root, CancellationToken token, string field, string[] range)
    {
        var output = await RunAsync(root, token, ["--no-pager", "log", "--no-color", "--no-show-signature",
            "--no-notes", "--no-patch", "--encoding=UTF-8", $"--format={field}", .. range, "--"]);
        return Encoding.UTF8.GetString(output).Split('\n').SkipLast(1).Select(line => line.TrimEnd('\r')).ToArray();
    }

    // Null when Git has no time, or one too far off to hold.
    private static DateTimeOffset? FromUnix(string value) =>
        long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seconds)
            && seconds is >= -62_135_596_800 and <= 253_402_300_799
            ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
}
