using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Sending one reviewed commit to one branch of a remote, and finding out later whether it arrived.
public sealed partial class GitRemoteSync
{
    private RemoteConfig.Run Config(string root, CancellationToken token) => async arguments =>
    {
        var (output, _, exit) = await StartAsync(root, Prepare(root, arguments), null, token);
        return (output, exit);
    };

    public Task<PushResult> PushAsync(Repository trustedRoot, PushRequest request, bool interactive,
        IProgress<string>? progress, CancellationToken token) => InRepositoryAsync(trustedRoot, token, async root =>
    {
        var (branch, commit, remote, target) = request;
        await RequireTargetAsync(root, request, token);
        var head = (await LinesAsync(root, token, 1, "symbolic-ref", "--quiet", "HEAD")).FirstOrDefault();
        if (head != "refs/heads/" + branch || await CommitAsync(root, head, token) != commit)
            throw new RefusedException("The branch changed since you reviewed it. Nothing was pushed.");
        var tracking = await RemoteConfig.TrackingAsync(Config(root, token), remote, target);
        if ((tracking == null ? null : await CommitAsync(root, tracking, token)) != request.Known)
            throw new RefusedException($"{request.Destination} moved since you reviewed it. Nothing was pushed.");
        // The user was told that this makes a new branch. Only a fetch from the same place can show one that is there.
        if (request.Known == null && tracking != null && await PlacesAsync(root, remote, token) is [var only] && only == remote
            && await TipAsync(root, only, target, interactive, progress, token) is { } tip && tip != commit)
            throw new SyncException(SyncFailure.Refused,
                $"{remote} already has a branch named {target}, which was not known here when you reviewed the push.");

        token.ThrowIfCancellationRequested();
        (byte[] Output, string Errors, int Exit) result;
        try
        {
            // Both sides are named in full and there is no "+", so no setting can widen what is sent or force it.
            result = await StartNetworkAsync(root, interactive, progress, token,
            [
                "-c", "protocol.ext.allow=never", "push", "--porcelain", "--progress", "--no-follow-tags", "--", remote,
                $"{commit}:refs/heads/{target}"
            ]);
        }
        catch (OperationCanceledException)
        {
            throw new PushLostException("");
        }
        if (result.Exit != 0) throw Failure(result, request.Addresses);
        // The commits are there. Nothing from here on may report the push as failed.
        return request.Follow ? await FollowAsync(root, request) : new(false);
    });

    // Refuses a destination that is not allowed, or no longer the one the user was shown.
    private async Task RequireTargetAsync(string root, PushRequest request, CancellationToken token)
    {
        var (_, _, remote, target) = request;
        if (BranchNames.Check(target, []) is { } reason) throw new RefusedException(reason);
        if ((await StartAsync(root, Prepare(root, ["check-ref-format", "refs/heads/" + target]), null, token)).Exit != 0)
            throw new RefusedException($"Git does not allow a branch named {target}.");
        if (!(await LinesAsync(root, token, 0, "remote")).Contains(remote))
            throw new SyncException(SyncFailure.Other, $"There is no remote called {remote}.");
        var configured = await RemoteConfig.ReadAsync(Config(root, token), remote);
        if (configured.PushBlocked is { } blocked)
            throw new SyncException(SyncFailure.Other, $"RepoLark does not push to this remote. {blocked}");
        if (!configured.PushUrls.SequenceEqual(request.Addresses))
            throw new RefusedException($"The address of {remote} changed since you reviewed it.");
    }

    private async Task<string?> CommitAsync(string root, string reference, CancellationToken token) =>
        (await LinesAsync(root, token, 1, "rev-parse", "--verify", "--quiet", reference + "^{commit}")).FirstOrDefault();

    // What to ask for each address a push goes to. The remote's name does when it is the one address for both ways, so
    // that the settings of the remote apply.
    private async Task<string[]> PlacesAsync(string root, string remote, CancellationToken token)
    {
        var (fetch, push) = await RemoteConfig.RawAsync(Config(root, token), remote);
        return push is [var only] && only == fetch ? [remote] : push;
    }

    private async Task<string?> TipAsync(string root, string place, string target, bool interactive,
        IProgress<string>? progress, CancellationToken token)
    {
        var name = "refs/heads/" + target;
        var found = await NetworkAsync(root, interactive, progress, token, push: false,
            "-c", "protocol.ext.allow=never", "ls-remote", "--", place, name);
        // Git also lists refs that only end in the name.
        return Encoding.UTF8.GetString(found).Split('\n').Select(line => line.TrimEnd('\r').Split('\t'))
            .FirstOrDefault(parts => parts is [_, var listed] && listed == name)?[0];
    }

    public Task<IReadOnlyList<PushedPlace>> CheckPushAsync(Repository trustedRoot, PushRequest request, bool interactive,
        IProgress<string>? progress, CancellationToken token) =>
        InRepositoryAsync<IReadOnlyList<PushedPlace>>(trustedRoot, token, async root =>
        {
            await RequireTargetAsync(root, request, token);
            var tips = new List<string?>();
            foreach (var place in await PlacesAsync(root, request.Remote, token))
                tips.Add(await TipAsync(root, place, request.Target, interactive, progress, token));
            try
            {
                // Brings what is on the remote here, so that the next review starts from it.
                await FetchFromAsync(root, request.Remote, prune: false, interactive, progress, token);
            }
            catch (SyncException)
            {
                // The answer above stands without it.
            }
            var places = new List<PushedPlace>();
            foreach (var (tip, address) in tips.Zip(request.Addresses))
            {
                bool? arrived = tip == null ? false : tip == request.Commit ? true : null;
                // Someone can have pushed more on top since.
                if (arrived == null)
                    arrived = (await StartAsync(root, Prepare(root, ["merge-base", "--is-ancestor", request.Commit, tip!]), null, token))
                        .Exit switch { 0 => true, 1 => false, _ => null };
                places.Add(new(address.Display, tip, arrived));
            }
            return places;
        });

    public Task<PushResult> FollowAsync(Repository trustedRoot, PushRequest request, CancellationToken token) =>
        InRepositoryAsync(trustedRoot, token, root => FollowAsync(root, request));

    private async Task<PushResult> FollowAsync(string root, PushRequest request)
    {
        try
        {
            if (await RemoteConfig.TrackingAsync(Config(root, CancellationToken.None), request.Remote, request.Target) is not { } tracking)
                return new(false, $"{request.Remote} is set up without a copy of its branches here.");
            await RunAsync(root, CancellationToken.None, "branch", "--quiet", "--set-upstream-to=" + tracking, request.Branch);
            return new(true);
        }
        catch (GitException ex)
        {
            return new(false, ex.Detail);
        }
    }

    private static readonly string[] LostSigns =
    [
        "[remote failure]", "hung up unexpectedly", "unexpected disconnect", "early EOF", "Connection reset", "Broken pipe",
        "RPC failed", "Connection closed", "closed by remote host", "Read from remote host", "send disconnect", "Empty reply from server"
    ];

    // Sorts a failed push. What Git printed for each address comes after a line with "To", in the order of the addresses.
    // It gives up at the first one it cannot talk to, so the ones it did not get to are at the end.
    private static GitException Failure((byte[] Output, string Errors, int Exit) result, IReadOnlyList<RemoteAddress> addresses)
    {
        var report = Encoding.UTF8.GetString(result.Output);
        var detail = GitMessage.Sanitize($"{GitMessage.Sanitize(report)}\n{result.Errors}");
        var updated = new HashSet<int>();
        var (place, refused) = (-1, false);
        foreach (var line in report.Split('\n'))
            if (line.StartsWith("To ", StringComparison.Ordinal)) place++;
            else if (line.StartsWith("!\t", StringComparison.Ordinal)) refused = true;
            else if (line.Length > 1 && line[1] == '\t') updated.Add(Math.Max(place, 0));

        var kind = Classify(detail);
        // Without an answer from the remote, it can have taken the commits all the same.
        if (kind != SyncFailure.SignIn && LostSigns.Any(sign => detail.Contains(sign, StringComparison.OrdinalIgnoreCase)))
            return new PushLostException(detail) { ExitCode = result.Exit };
        if (updated.Count > 0 && addresses.Count > 1)
            return new PushPartlyException(addresses.Where((_, i) => updated.Contains(i)).Select(a => a.Display).ToArray(),
                addresses.Where((_, i) => !updated.Contains(i)).Select(a => a.Display).ToArray(), detail) { ExitCode = result.Exit };
        return new SyncException(refused ? SyncFailure.Refused : kind, detail) { ExitCode = result.Exit };
    }
}
