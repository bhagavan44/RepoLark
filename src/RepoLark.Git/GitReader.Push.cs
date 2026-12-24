using System.Globalization;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

public sealed partial class GitReader : IPushPlanner
{
    public Task<PushPlan> PlanPushAsync(Repository trustedRoot, string? remote, string? target, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            RemoteConfig.Run run = async arguments =>
            {
                var (code, output, _) = await ExecuteAsync(root, token, 16 * 1024 * 1024, arguments);
                return (output, code);
            };
            async Task<string?> Line(params string[] arguments)
            {
                var (output, exit) = await run(arguments);
                if (exit is not (0 or 1)) throw new GitException("Git command failed.", "Cannot read the branch.") { ExitCode = exit };
                return Encoding.UTF8.GetString(output).Split('\n')[0].TrimEnd('\r') is { Length: > 0 } line ? line : null;
            }

            var head = await Line("symbolic-ref", "--quiet", "HEAD");
            if (head?.StartsWith("refs/heads/", StringComparison.Ordinal) != true) throw new RefusedException("No branch is checked out.");
            var branch = head["refs/heads/".Length..];
            var commit = await Line("rev-parse", "--verify", "--quiet", head + "^{commit}")
                ?? throw new RefusedException("Make a commit first.");
            var remotes = await RemoteConfig.ReadAsync(run);
            if (remotes.Count == 0) throw new RefusedException("There is no remote to push to.");
            var configured = await Line("config", "--get", $"branch.{branch}.remote");
            var merge = await Line("config", "--get", $"branch.{branch}.merge");
            // With no usual remote, the first one. The user sees which it is, and can choose another.
            var chosen = remote == null ? remotes.FirstOrDefault(r => r.IsDefault) ?? remotes[0]
                : remotes.FirstOrDefault(r => r.Name == remote) ?? throw new RefusedException($"There is no remote called {remote}.");
            var followed = chosen.Name == configured && merge?.StartsWith("refs/heads/", StringComparison.Ordinal) == true
                ? merge["refs/heads/".Length..] : null;
            target ??= followed ?? branch;
            if (BranchNames.Check(target, []) is { } reason) throw new RefusedException(reason);

            var tracking = await RemoteConfig.TrackingAsync(run, chosen.Name, target);
            var known = tracking == null ? null : await Line("rev-parse", "--verify", "--quiet", tracking + "^{commit}");
            return new PushPlan(branch, commit, remotes, chosen, target,
                known == null ? await NewAsync(root, commit, chosen.Name, token)
                    : await CompareAsync(trustedRoot, commit, known, token))
            {
                Known = known, Tracking = tracking, Follows = configured != null && merge != null, FollowsTarget = followed == target
            };
        }, token);

    // For a branch the remote does not have yet: the commits that none of its other branches has either.
    private async Task<BranchComparison> NewAsync(string root, string commit, string remote, CancellationToken token)
    {
        string[] range = [commit, "--not", "--remotes=" + remote];
        var count = int.Parse(Encoding.ASCII.GetString(await RunAsync(root, token, ["rev-list", "--count", .. range, "--"])).Trim(),
            CultureInfo.InvariantCulture);
        return new(commit, "")
        {
            Ahead = count,
            OnlyOurs = count == 0 ? [] : await LogAsync(root, token, [$"--max-count={BranchComparison.Limit}", .. range])
        };
    }
}
