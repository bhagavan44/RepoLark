using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

public sealed partial class GitWriter
{
    // Uncommitted changes come along. Git refuses, changing nothing, when the switch would write over them.
    public async Task<BranchSwitch> SwitchBranchAsync(Repository trustedRoot, string branch, CancellationToken token,
        string? tip = null)
    {
        await RequireNothingStoppedAsync(trustedRoot, token);
        var back = await WayBackAsync(trustedRoot, branch, token);
        if (!back.Detached && back.From == branch) throw new RefusedException($"{branch} is the branch you are on.");
        var name = "refs/heads/" + branch;
        if (await LineAsync(trustedRoot, token, "rev-parse", "--quiet", "--verify", name) is not { } now)
            throw new RefusedException($"There is no branch named {branch} any more.");
        if (tip != null && now != tip)
            throw new RefusedException($"{branch} has moved since the list was read. Check it, then try again.");
        if (await CheckedOutAsync(trustedRoot, name, token) is { } elsewhere)
            throw new RefusedException($"{branch} is checked out in {elsewhere}.");
        return back with
        {
            Problem = await SwitchedAsync(trustedRoot, branch, token, "--no-guess", "--no-overwrite-ignore", branch)
        };
    }

    public async Task UndoSwitchAsync(Repository trustedRoot, BranchSwitch switched, CancellationToken token)
    {
        await RequireNothingStoppedAsync(trustedRoot, token);
        if (await LineAsync(trustedRoot, token, "symbolic-ref", "--quiet", "HEAD") != "refs/heads/" + switched.To)
            throw new RefusedException("Another branch has been checked out since, so nothing was changed.");
        if (switched.Detached)
            await RunAsync(trustedRoot, [], token, "switch", "--quiet", "--detach", "--no-overwrite-ignore", switched.From);
        else await SwitchAsync(trustedRoot, switched.From, token);
    }

    public async Task<NewBranch> CreateBranchAsync(Repository trustedRoot, string name, CancellationToken token)
    {
        // Git reads a name that starts with "-" as an option.
        if (!WorkflowRules.IsBranchName(name) || BranchPattern.IsPattern(name))
            throw new RefusedException($"Git does not allow a branch named {name}.");
        await RequireNothingStoppedAsync(trustedRoot, token);
        var from = await LineAsync(trustedRoot, token, "symbolic-ref", "--quiet", "--short", "HEAD")
            ?? throw new RefusedException("No branch is checked out.");
        var tip = await LineAsync(trustedRoot, token, "rev-parse", "--quiet", "--verify", "HEAD");
        if (await LineAsync(trustedRoot, token, "rev-parse", "--quiet", "--verify", "refs/heads/" + name) != null)
            throw new RefusedException($"A branch named {name} already exists.");
        await RunAsync(trustedRoot, [], token, "switch", "--quiet", "--no-track", "-c", name);
        return new(new(name, from, false), tip);
    }

    public async Task UndoCreateBranchAsync(Repository trustedRoot, NewBranch created, CancellationToken token)
    {
        var (switched, tip) = created;
        if (tip == null) throw new RefusedException("There was no commit to come back to.");
        if (await LineAsync(trustedRoot, token, "rev-parse", "--quiet", "--verify", "refs/heads/" + switched.To) != tip)
            throw new RefusedException($"{switched.To} has changed since it was made, so it was left as it is.");
        await UndoSwitchAsync(trustedRoot, switched, token);
        // Git deletes it only if it still points where it started.
        await RunAsync(trustedRoot, [], token, "update-ref", "-d", "refs/heads/" + switched.To, tip);
    }

    // Deletes the local branches that are still as they were listed, still wholly on the base and not checked
    // out. Returns those it deleted.
    public async Task<IReadOnlyList<DeletedBranch>> DeleteMergedAsync(Repository trustedRoot, string baseRef,
        IReadOnlyList<LocalBranch> branches, CancellationToken token)
    {
        if (!baseRef.StartsWith("refs/remotes/", StringComparison.Ordinal))
            throw new InvalidDataException("The base must be a remote branch.");
        var deleted = new List<DeletedBranch>();
        var awaited = await AwaitedAsync(trustedRoot, token);
        foreach (var branch in branches)
        {
            token.ThrowIfCancellationRequested();
            var name = "refs/heads/" + branch.Name;
            // One that is only another name for a branch would take that branch with it.
            if (await LineAsync(trustedRoot, token, "for-each-ref", "--format=%(objectname)%(symref)%(worktreepath)", name)
                    != branch.Tip || awaited.Contains(name)
                || !await ContainsAsync(trustedRoot, baseRef, branch.Tip, token))
                continue;
            deleted.Add(await RemoveLocalAsync(trustedRoot, branch, token));
        }
        return deleted;
    }

    private async Task<DeletedBranch> RemoveLocalAsync(Repository trustedRoot, LocalBranch branch, CancellationToken token)
    {
        var name = "refs/heads/" + branch.Name;
        var config = await BranchConfigAsync(trustedRoot, branch.Name, token);
        // Git deletes the ref only if it still points at that commit.
        await RunAsync(trustedRoot, [], token, "update-ref", "--no-deref", "-d", name, branch.Tip);
        try
        {
            if (config.Count > 0)
                await RunAsync(trustedRoot, [], CancellationToken.None, "config", "--local", "--remove-section",
                    "branch." + branch.Name);
        }
        catch (GitException)
        {
            // The branch is gone all the same. Its settings are still there if it comes back.
            config = [];
        }
        return new(branch.Name, branch.Tip, config);
    }

    // Returns the branches it could not bring back because one of the same name exists again.
    public async Task<IReadOnlyList<string>> RestoreBranchesAsync(Repository trustedRoot,
        IReadOnlyList<DeletedBranch> branches, CancellationToken token)
    {
        var taken = new List<string>();
        foreach (var branch in branches)
        {
            var name = "refs/heads/" + branch.Name;
            if (await LineAsync(trustedRoot, token, "rev-parse", "--quiet", "--verify", name) != null)
            {
                taken.Add(branch.Name);
                continue;
            }
            // The empty old value means the ref must not exist.
            await RunAsync(trustedRoot, [], token, "update-ref", name, branch.Tip, "");
            foreach (var (key, value) in branch.Config)
                await RunAsync(trustedRoot, [], CancellationToken.None, "config", "--local", "--add", key, value);
        }
        return taken;
    }

    private async Task<bool> ContainsAsync(Repository repository, string reference, string commit, CancellationToken token)
    {
        try
        {
            await RunAsync(repository, [], token, "merge-base", "--is-ancestor", commit, reference);
            return true;
        }
        catch (GitException)
        {
            return false;
        }
    }

    // The branch's own settings in the repository, such as what it follows.
    private async Task<List<KeyValuePair<string, string>>> BranchConfigAsync(Repository repository, string branch,
        CancellationToken token)
    {
        var output = await OutputAsync(repository, token, "config", "--local", "-z", "--list");
        var prefix = $"branch.{branch}.";
        return Encoding.UTF8.GetString(output).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(entry => entry.Split('\n', 2))
            // A dot after the prefix would make it the setting of a branch whose name only starts the same.
            .Where(entry => entry.Length == 2 && entry[0].StartsWith(prefix, StringComparison.Ordinal)
                && !entry[0][prefix.Length..].Contains('.'))
            .Select(entry => KeyValuePair.Create(entry[0], entry[1])).ToList();
    }
}
