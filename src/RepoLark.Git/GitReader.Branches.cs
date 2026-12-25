using System.Globalization;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

public sealed partial class GitReader
{
    public Task<BranchReport> BranchesAsync(Repository trustedRoot, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var (baseRef, baseName) = await BaseAsync(root, token);
            const string format = "%(refname)%00%(objectname)%00%(upstream:short)%00%(upstream:track,nobracket)%00%(worktreepath)";
            byte[] output;
            // Git 2.41 counts against the base in the same pass. Older Git is asked about one branch at a time.
            var counted = baseRef != null;
            try
            {
                output = await ForBranches(counted ? $"{format}%00%(ahead-behind:{baseRef})" : format);
            }
            catch (IOException) when (counted && !token.IsCancellationRequested)
            {
                counted = false;
                output = await ForBranches(format);
            }

            var branches = new List<LocalBranch>();
            foreach (var line in Encoding.UTF8.GetString(output).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                token.ThrowIfCancellationRequested();
                var fields = line.TrimEnd('\r').Split('\0');
                if (fields.Length != (counted ? 6 : 5) || !fields[0].StartsWith("refs/heads/", StringComparison.Ordinal))
                    throw new InvalidDataException();
                var branch = new LocalBranch(fields[0]["refs/heads/".Length..], fields[1])
                {
                    Upstream = fields[2].Length == 0 ? null : fields[2],
                    Worktree = fields[4].Length == 0 ? null : fields[4]
                };
                if (branch.Upstream != null && fields[3] != "gone")
                    branch = branch with { Ahead = Tracked(fields[3], "ahead "), Behind = Tracked(fields[3], "behind ") };
                if (baseRef != null)
                {
                    var counts = counted ? fields[5] : Encoding.UTF8.GetString(await RunAsync(root, token, "rev-list",
                        "--left-right", "--count", $"{fields[0]}...{baseRef}", "--"));
                    var parts = counts.Split([' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length != 2) throw new InvalidDataException();
                    branch = branch with
                    {
                        BaseAhead = int.Parse(parts[0], CultureInfo.InvariantCulture),
                        BaseBehind = int.Parse(parts[1], CultureInfo.InvariantCulture)
                    };
                }
                branches.Add(branch);
            }
            return new BranchReport(baseRef, baseName, branches);

            Task<byte[]> ForBranches(string fields) =>
                RunAsync(root, token, "for-each-ref", "--sort=refname", $"--format={fields}", "refs/heads");
        }, token);

    // "ahead 2, behind 1", or nothing when level.
    private static int Tracked(string track, string side)
    {
        var at = track.IndexOf(side, StringComparison.Ordinal);
        if (at < 0) return 0;
        var digits = track[(at + side.Length)..].TakeWhile(char.IsAsciiDigit).ToArray();
        return int.Parse(digits, CultureInfo.InvariantCulture);
    }

    // The remote's default branch, as the clone, a fetch with newer Git or the last "remote set-head" recorded it:
    // origin's, or the only remote's, or that of the remote the current branch follows.
    private async Task<(string?, string?)> BaseAsync(string root, CancellationToken token)
    {
        var output = await RunAsync(root, token, "for-each-ref", "--format=%(refname)%00%(symref)%00%(HEAD)%00%(upstream:remotename)",
            "refs/heads", "refs/remotes");
        var refs = Encoding.UTF8.GetString(output).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r').Split('\0')).Where(f => f.Length == 4).ToArray();
        var heads = refs.Where(f => f[0].StartsWith("refs/remotes/", StringComparison.Ordinal)
                && f[0].EndsWith("/HEAD", StringComparison.Ordinal) && f[1].Length > 0)
            .ToDictionary(f => f[0], f => f[1], StringComparer.Ordinal);
        var followed = refs.FirstOrDefault(f => f[2] == "*" && f[0].StartsWith("refs/heads/", StringComparison.Ordinal))?[3];
        var chosen = heads.GetValueOrDefault("refs/remotes/origin/HEAD")
            ?? (heads.Count == 1 ? heads.Values.First() : heads.GetValueOrDefault($"refs/remotes/{followed}/HEAD"));
        if (chosen == null || chosen.Split('/', 4) is not ["refs", "remotes", _, var branch]) return (null, null);
        return (chosen, branch);
    }
}
