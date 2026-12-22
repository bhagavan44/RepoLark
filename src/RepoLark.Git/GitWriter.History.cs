using RepoLark.Core;

namespace RepoLark.Git;

// Cherry-pick and revert. Both start from a clean working tree, so that stopping them part way can put
// everything back. A conflict is left in place to be resolved.
public sealed partial class GitWriter
{
    public async Task<CherryPick> CherryPickAsync(Repository trustedRoot, Commit commit, string branch,
        CancellationToken token)
    {
        var from = await ReadyToApplyAsync(trustedRoot, commit, token);
        var target = "refs/heads/" + branch;
        if (target == from) throw new RefusedException($"{branch} is the branch you are on.");
        var back = from["refs/heads/".Length..];
        await SwitchAsync(trustedRoot, branch, token);
        try
        {
            var before = await LineAsync(trustedRoot, token, "rev-parse", "--verify", "HEAD");
            await ApplyAsync(trustedRoot, "cherry-pick", commit, [], token);
            var after = await LineAsync(trustedRoot, CancellationToken.None, "rev-parse", "--verify", "HEAD");
            return new(new(target, before, after!), back);
        }
        catch (ConflictsException ex)
        {
            // The conflicts are resolved where they are. Aborting can bring the user back.
            throw new ConflictsException(ex.Message, back);
        }
        catch
        {
            // Nothing was committed, so go back to where the user was.
            await SwitchAsync(trustedRoot, back, CancellationToken.None);
            throw;
        }
    }

    // Stages the opposite of the commit and leaves committing it to the user.
    public async Task RevertAsync(Repository trustedRoot, Commit commit, CancellationToken token)
    {
        await ReadyToApplyAsync(trustedRoot, commit, token);
        await ApplyAsync(trustedRoot, "revert", commit, ["--no-commit"], token);
        // Without this, discarding the staged changes would leave Git waiting for the revert to finish.
        await RunAsync(trustedRoot, [], CancellationToken.None, "revert", "--quit");
    }

    public async Task UndoCherryPickAsync(Repository trustedRoot, CherryPick picked, CancellationToken token)
    {
        var undo = picked.Made;
        await StillUndoableAsync(trustedRoot, undo, token);
        if (await DirtyAsync(trustedRoot, token))
            throw new RefusedException("Commit or discard your changes first. Nothing was undone.");
        // Going back recreates what the commit deleted. Git would write over an ignored file there.
        var returning = await OutputAsync(trustedRoot, token, "diff-tree", "-r", "-z", "--no-renames",
            "--name-only", "--diff-filter=A", undo.Commit, undo.Parent!);
        var root = Root(trustedRoot);
        if (System.Text.Encoding.UTF8.GetString(returning).Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Any(path => Path.Exists(Path.Combine(root, path))))
            throw new UndoRefusedException("A file is now where the undo would put one, so nothing was undone.");
        await RunAsync(trustedRoot, [], token, "reset", "--quiet", "--keep", undo.Parent!);
        await SwitchAsync(trustedRoot, picked.From, CancellationToken.None);
    }

    private Task SwitchAsync(Repository repository, string branch, CancellationToken token) =>
        RunAsync(repository, [], token, "switch", "--quiet", "--no-guess", "--no-overwrite-ignore", branch);

    private async Task<bool> DirtyAsync(Repository repository, CancellationToken token) =>
        (await OutputAsync(repository, token, "status", "--porcelain", "--untracked-files=no")).Length > 0;

    // Returns the branch HEAD is on.
    private async Task<string> ReadyToApplyAsync(Repository repository, Commit commit, CancellationToken token)
    {
        if (commit.Id.Length is not (40 or 64) || !commit.Id.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Not a commit ID.");
        var root = Root(repository);
        foreach (var marker in new[] { "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "rebase-merge", "rebase-apply" })
        {
            var path = await LineAsync(repository, token, "rev-parse", "--git-path", marker);
            if (path != null && Path.Exists(Path.GetFullPath(path, root)))
                throw new RefusedException("Finish the merge, rebase, cherry-pick or revert that is under way first.");
        }
        if (await DirtyAsync(repository, token))
            throw new RefusedException("Commit or discard your changes first.");
        return await LineAsync(repository, token, "symbolic-ref", "--quiet", "HEAD") is { } branch
            && branch.StartsWith("refs/heads/", StringComparison.Ordinal)
            ? branch : throw new RefusedException("Check out a branch first.");
    }

    // The tree was clean, so whatever a failed run left behind is its own and can be taken away.
    private async Task ApplyAsync(Repository repository, string command, Commit commit, string[] options,
        CancellationToken token)
    {
        try
        {
            await RunAsync(repository, [], token,
                [command, .. options, .. commit.Parents.Length > 1 ? new[] { "--mainline", "1" } : [], commit.Id]);
        }
        catch (Exception ex) when (ex is GitException or OperationCanceledException)
        {
            var none = CancellationToken.None;
            var conflict = (await OutputAsync(repository, none, "diff", "--name-only", "--diff-filter=U")).Length > 0;
            if (conflict && ex is GitException)
                throw new ConflictsException("This conflicts. Resolve the files under Changes, or abort there.");
            var empty = !conflict && !await DirtyAsync(repository, none);
            var started = await LineAsync(repository, none, "rev-parse", "--quiet", "--verify",
                command == "revert" ? "REVERT_HEAD" : "CHERRY_PICK_HEAD") != null;
            if (conflict || !empty) await RunAsync(repository, [], none, "reset", "--quiet", "--merge");
            if (started) await RunAsync(repository, [], none, command, "--quit");
            if (empty && started) throw new RefusedException("The branch already has this change. Nothing was changed.");
            throw;
        }
    }
}
