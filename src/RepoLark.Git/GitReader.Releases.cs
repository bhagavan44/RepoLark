using System.Globalization;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

public sealed partial class GitReader : IReleaseReader
{
    // Enough titles to tell what the next version should be, without reading a long history twice over.
    private const int TitlesRead = 10_000;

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
