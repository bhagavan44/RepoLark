using System.Globalization;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// What Git's logs and RepoLark's own refs still know about commits that no branch has.
public sealed partial class GitReader : IRecoveryReader
{
    // One entry is a line, with a message of any length.
    private const int FirstRead = 64 * 1024, MostRead = 4 * 1024 * 1024;

    public Task<RefLogPage> LogAsync(Repository trustedRoot, string reference, RefLogCursor? from, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            if (reference != "HEAD" && !(reference.StartsWith("refs/heads/", StringComparison.Ordinal)
                    && WorkflowRules.IsBranchName(reference["refs/heads/".Length..]))) throw new InvalidDataException();
            var id = await ValueAsync(root, token, "rev-parse", "--quiet", "--verify", "HEAD^{commit}");
            var head = id == null ? null : (await LogAsync(root, token, "--max-count=1", id)).Single();
            if (await ValueAsync(root, token, "config", "extensions.refStorage") is { } storage && storage != "files")
                return new RefLogPage(RefLogState.Unsupported, []) { Head = head };

            // Git's own listing silently leaves out entries whose commit is gone, so this reads what it wrote. HEAD's log
            // belongs to this working tree, and the logs of branches to all of them.
            var place = await ValueAsync(root, token, "rev-parse", "--git-path", "logs/" + reference) ?? throw new InvalidDataException();
            byte[] bytes;
            long start;
            try
            {
                (bytes, start) = Tail(Path.GetFullPath(place, root), from?.Offset, from == null ? RefLogPage.Size : RefLogPage.Size + 1, token);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                if (from != null) throw Rewritten();
                var off = await ValueAsync(root, token, "config", "core.logAllRefUpdates") is { } set
                    && set.ToLowerInvariant() is "false" or "no" or "off" or "0";
                return new RefLogPage(off ? RefLogState.Off : RefLogState.None, []) { Head = head };
            }

            // Git passes over a line it cannot read, too.
            var lines = Lines(bytes, start).Select(line => (Entry: Parse(line.Text)!, line.Start, line.End))
                .Where(line => line.Entry != null).ToList();
            if (from != null)
            {
                // The entry the last page ended with is read once more. A log that only grew still has it there.
                if (lines.Count == 0 || lines[^1].Entry.Commit != from.Commit) throw Rewritten();
                lines.RemoveAt(lines.Count - 1);
            }
            if (lines.Count == 0 && from == null) return new RefLogPage(RefLogState.Empty, []) { Head = head };
            if (lines.Count > RefLogPage.Size) lines.RemoveRange(0, lines.Count - RefLogPage.Size);

            var read = lines.Select(line => line.Entry).Reverse().ToArray();
            var next = lines.Count > 0 && lines[0].Start > 0 ? new RefLogCursor(lines[0].End, read[^1].Commit) : null;
            // Git records a branch that went away as one without a commit.
            read = read.Where(entry => entry.Commit.Any(c => c != '0')).ToArray();
            var known = await KnownAsync(root, read.Select(entry => entry.Commit), token);
            return new RefLogPage(RefLogState.Read, read.Select(entry =>
                entry with { Keeper = known[entry.Commit].Keeper, Details = known[entry.Commit].Details }).ToArray(), next) { Head = head };
        }, token);

    public Task<IReadOnlyList<KeptCommit>> KeptAsync(Repository trustedRoot, CancellationToken token) =>
        Task.Run<IReadOnlyList<KeptCommit>>(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var refs = Encoding.UTF8.GetString(await RunAsync(root, token, "for-each-ref",
                    "--format=%(refname)%00%(objectname)%00%(symref)", RecoveryRefs.Folder.TrimEnd('/'), RecoveryRefs.Replaced.TrimEnd('/')))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split('\0'))
                .Where(fields => fields is [_, var id, ""] && IsId(id))
                .Select(fields => RecoveryRefs.Read(fields[0], fields[1])).OfType<RecoveryRef>()
                .OrderByDescending(kept => kept.When ?? DateTimeOffset.MinValue).ThenBy(kept => kept.Name, StringComparer.Ordinal).ToArray();
            var known = new Dictionary<string, (CommitKeeper Keeper, Commit? Details)>(StringComparer.Ordinal);
            foreach (var some in refs.Select(kept => kept.Commit).Distinct().Chunk(RefLogPage.Size))
                foreach (var (id, found) in await KnownAsync(root, some, token)) known[id] = found;
            return refs.Select(kept => new KeptCommit(kept, known[kept.Commit].Keeper) { Details = known[kept.Commit].Details }).ToArray();
        }, token);

    private static RefusedException Rewritten() => new("The log was changed while it was read. Refresh to read it again.");

    // The end of the log, back from an offset, with at least this many whole lines unless it starts earlier or they are
    // very long. Returns where the bytes start in the file.
    private static (byte[] Bytes, long Start) Tail(string path, long? before, int count, CancellationToken token)
    {
        // Git can write or replace it at any moment.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var end = before ?? file.Length;
        if (end < 0 || end > file.Length) throw Rewritten();
        for (long size = FirstRead; ; size *= 4)
        {
            token.ThrowIfCancellationRequested();
            size = Math.Min(size, MostRead);
            var start = Math.Max(0, end - size);
            var bytes = new byte[end - start];
            file.Position = start;
            file.ReadExactly(bytes);
            // The first piece is not a whole line unless the file starts there.
            if (start == 0 || bytes.AsSpan().Count((byte)'\n') > count) return (bytes, start);
            if (size < MostRead) continue;
            return bytes.AsSpan().Count((byte)'\n') > 2 ? (bytes, start) : throw new InvalidDataException("A log entry is too long.");
        }
    }

    // Whole lines, the oldest first. One that Git is still writing has no end yet, and is left for later.
    private static List<(string Text, long Start, long End)> Lines(byte[] bytes, long start)
    {
        var lines = new List<(string, long, long)>();
        var at = start == 0 ? 0 : Array.IndexOf(bytes, (byte)'\n') + 1;
        while (at < bytes.Length && Array.IndexOf(bytes, (byte)'\n', at) is >= 0 and var end)
        {
            lines.Add((Encoding.UTF8.GetString(bytes, at, end - at), start + at, start + end + 1));
            at = end + 1;
        }
        return lines;
    }

    // "old new name <email> seconds zone TAB message". A name cannot have ">" in it, and the message is optional.
    private static RefLogEntry? Parse(string line)
    {
        var parts = line.Split('\t', 2);
        var ids = parts[0].Split(' ', 3);
        if (ids.Length != 3 || !IsId(ids[0]) || !IsId(ids[1])) return null;
        var time = ids[2][(ids[2].LastIndexOf('>') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return new(ids[1], time is [var seconds, var zone] ? At(seconds, zone) : null,
            parts.Length == 2 ? RefLogText.Clean(parts[1]) : "", CommitKeeper.Unknown);
    }

    private static DateTimeOffset? At(string seconds, string zone)
    {
        if (!long.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var time)
            || !int.TryParse(zone, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var offset)) return null;
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(time).ToOffset(new(offset / 100, offset % 100, 0));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    // What the repository still has of each commit, and what keeps it. Nothing is downloaded to find out.
    private async Task<Dictionary<string, (CommitKeeper Keeper, Commit? Details)>> KnownAsync(string root, IEnumerable<string> commits,
        CancellationToken token)
    {
        var known = commits.Distinct().ToDictionary(id => id, _ => (CommitKeeper.Gone, (Commit?)null), StringComparer.Ordinal);
        if (known.Count == 0) return known;
        // "id type size", or "id missing".
        var there = Encoding.ASCII.GetString(await RunLimitedAsync(root, token, 1024 * 1024, ["cat-file", "--batch-check"],
                input: Encoding.ASCII.GetBytes(string.Concat(known.Keys.Select(id => id + "\n")))))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split(' '))
            .Where(fields => fields is [_, "commit", _]).Select(fields => fields[0]).ToArray();
        if (there.Length == 0) return known;
        var details = (await LogAsync(root, token, ["--no-walk=unsorted", .. there])).ToDictionary(commit => commit.Id);

        HashSet<string>? loose = null, unkept = null;
        try
        {
            loose = await WithoutAsync(there, "--exclude=refs/repolark/*", "--all");
            unkept = loose.Count == 0 ? loose : await WithoutAsync(loose, "--glob=refs/repolark/*");
        }
        catch (Exception ex) when (ex is GitException or InvalidDataException && !token.IsCancellationRequested)
        {
            // An older commit is missing, or far too many are lost to list. The commits themselves can still be read.
        }
        foreach (var id in there)
            known[id] = (loose == null || unkept == null ? CommitKeeper.Unknown : !loose.Contains(id) ? CommitKeeper.Ref
                : unkept.Contains(id) ? CommitKeeper.LogOnly : CommitKeeper.Recovery, details[id]);
        return known;

        // Those that none of the refs lead to.
        async Task<HashSet<string>> WithoutAsync(IReadOnlyCollection<string> ids, params string[] refs) =>
            Encoding.ASCII.GetString(await RunAsync(root, token, ["rev-list", .. ids, "--not", .. refs, "--"]))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).Where(ids.Contains)
                .ToHashSet(StringComparer.Ordinal);
    }

    // One line, or null when Git has no answer.
    private async Task<string?> ValueAsync(string root, CancellationToken token, params string[] arguments)
    {
        var (code, output, error) = await ExecuteAsync(root, token, 64 * 1024, arguments);
        if (code is not (0 or 1)) throw new GitException("Git command failed.", error) { ExitCode = code };
        var value = Encoding.UTF8.GetString(output).TrimEnd('\r', '\n');
        return code == 1 || value.Length == 0 ? null : value;
    }
}
