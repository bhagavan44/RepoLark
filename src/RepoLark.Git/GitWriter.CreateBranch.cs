using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Branches made at a commit the user reviewed, from the history or from a ref.
public sealed partial class GitWriter
{
    public async Task<CreatedBranch> CreateBranchAtAsync(Repository trustedRoot, BranchRequest request,
        CancellationToken token)
    {
        var (name, start) = request;
        if (!IsCommitId(start.Commit)) throw new InvalidDataException("Not a commit ID.");
        if (start.Ref?.StartsWith("refs/", StringComparison.Ordinal) == false) throw new InvalidDataException("Not a full ref name.");
        if (request.Follow && !start.CanFollow) throw new InvalidDataException("Only a remote branch can be followed.");
        var target = "refs/heads/" + name;
        var branches = Encoding.UTF8.GetString(await OutputAsync(trustedRoot, token, "for-each-ref",
            "--format=%(refname)", "refs/heads")).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r')["refs/heads/".Length..]);
        if (BranchNames.Check(name, branches) is { } reason) throw new RefusedException(reason);
        await RequireAllowedAsync(trustedRoot, name, target, token);
        await RequireNothingStoppedAsync(trustedRoot, token);

        var back = request.Switch ? await WayBackAsync(trustedRoot, name, token) : null;
        // A branch without a commit has no ref, yet a working tree can be on it. Making it there would look like
        // every file was deleted. Switching makes it here, with its files.
        if ((back == null || back.From != name || back.Detached)
            && await UnbornInAsync(trustedRoot, target, token) is { } elsewhere)
            throw new RefusedException($"{name} is checked out in {elsewhere}.");
        await RequireStartAsync(trustedRoot, start, token);

        // The commit is named by its ID, so nothing that moves from here on changes where the branch starts.
        string? problem = null;
        if (back != null)
            problem = await SwitchedAsync(trustedRoot, name, token, "--no-track", "--no-overwrite-ignore", "-c", name,
                start.Commit);
        else await RunAsync(trustedRoot, [], token, "branch", "--no-track", name, start.Commit);

        // The branch is made. Nothing from here on may report it as failed.
        var follows = request.Follow;
        if (follows)
            try
            {
                await RunAsync(trustedRoot, [], CancellationToken.None, "branch", "--quiet",
                    "--set-upstream-to=" + start.Ref, name);
            }
            catch (GitException ex)
            {
                (follows, problem) = (false, ex.Detail);
            }
        return new(name, start.Commit, back) { Follows = follows, Problem = problem };
    }

    public async Task UndoCreateBranchAtAsync(Repository trustedRoot, CreatedBranch created, CancellationToken token)
    {
        if (created.Switched is { CanUndo: false }) throw new RefusedException("There was no commit to come back to.");
        await RequireNothingStoppedAsync(trustedRoot, token);
        var target = "refs/heads/" + created.Name;
        if (await LineAsync(trustedRoot, token, "rev-parse", "--quiet", "--verify", target) != created.Commit)
            throw new RefusedException($"{created.Name} has changed since it was made, so it was left as it is.");
        if (created.Switched is { } switched) await UndoSwitchAsync(trustedRoot, switched, token);
        // Deleting a branch that is checked out would leave that working tree without its commit.
        if (await CheckedOutAsync(trustedRoot, target, token) is { } place)
            throw new RefusedException($"{created.Name} is checked out in {place}, so it was not removed.");
        var config = await BranchConfigAsync(trustedRoot, created.Name, token);
        // Git deletes it only if it still points where it started.
        await RunAsync(trustedRoot, [], token, "update-ref", "-d", target, created.Commit);
        if (config.Count > 0)
            await RunAsync(trustedRoot, [], CancellationToken.None, "config", "--local", "--remove-section",
                "branch." + created.Name);
    }

    // Where HEAD is now, to come back to after going to the branch.
    private async Task<BranchSwitch> WayBackAsync(Repository repository, string to, CancellationToken token)
    {
        var commit = await LineAsync(repository, token, "rev-parse", "--quiet", "--verify", "HEAD");
        // The full name, as Git's short one changes when a tag is named the same.
        var current = await LineAsync(repository, token, "symbolic-ref", "--quiet", "HEAD");
        if (current?.StartsWith("refs/heads/", StringComparison.Ordinal) == true)
            return new(to, current["refs/heads/".Length..], false) { CanUndo = commit != null };
        return new(to, commit ?? throw new RefusedException("There is no commit to come back to."), true);
    }

    // Switches once. Returns null, or what a hook said when it failed after the switch was made: Git reports
    // that as an error, although the branch is checked out.
    private async Task<string?> SwitchedAsync(Repository repository, string branch, CancellationToken token,
        params string[] arguments)
    {
        try
        {
            await RunAsync(repository, [], token, ["switch", "--quiet", .. arguments]);
            return null;
        }
        catch (GitException ex)
        {
            var none = CancellationToken.None;
            var name = "refs/heads/" + branch;
            if (await LineAsync(repository, none, "symbolic-ref", "--quiet", "HEAD") != name
                || await LineAsync(repository, none, "rev-parse", "--quiet", "--verify", name) == null)
                throw;
            return ex.Detail;
        }
    }

    // The working tree that has the branch checked out, or null.
    private Task<string?> CheckedOutAsync(Repository repository, string reference, CancellationToken token) =>
        LineAsync(repository, token, "for-each-ref", "--format=%(worktreepath)", reference);

    // The same for a branch that has no commit yet, which only the list of working trees names.
    private async Task<string?> UnbornInAsync(Repository repository, string reference, CancellationToken token)
    {
        string? place = null;
        foreach (var line in Encoding.UTF8.GetString(await OutputAsync(repository, token, "worktree", "list", "--porcelain"))
                     .Split('\n').Select(line => line.TrimEnd('\r')))
            if (line.StartsWith("worktree ", StringComparison.Ordinal)) place = line["worktree ".Length..];
            else if (line == "branch " + reference) return place;
        return null;
    }

    private async Task RequireAllowedAsync(Repository repository, string name, string reference, CancellationToken token)
    {
        try
        {
            await RunAsync(repository, [], token, "check-ref-format", reference);
        }
        catch (GitException)
        {
            throw new RefusedException($"Git does not allow a branch named {name}.");
        }
    }

    // The start is still what the user was shown.
    private async Task RequireStartAsync(Repository repository, BranchStart start, CancellationToken token)
    {
        var now = await LineAsync(repository, token, "rev-parse", "--quiet", "--verify",
            (start.Ref ?? start.Commit) + "^{commit}");
        if (now == start.Commit) return;
        throw new RefusedException(start.Ref == null ? $"The commit {start.Name} is no longer in this repository."
            : now == null ? $"{start.Name} is no longer in this repository."
            : $"{start.Name} has moved since it was read. Check it, then try again.");
    }
}
