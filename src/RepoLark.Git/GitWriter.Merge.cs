using RepoLark.Core;

namespace RepoLark.Git;

// Merging a branch the user reviewed, and taking that back. Everything is checked again right before it is written.
public sealed partial class GitWriter : IBranchMerger
{
    public Task<MergePreview> PreviewMergeAsync(Repository trustedRoot, string ours, string theirs, CancellationToken token) =>
        new GitReader(Executable).PreviewMergeAsync(trustedRoot, ours, theirs, token);

    public async Task<MergeResult> MergeAsync(Repository trustedRoot, MergeRequest request, CancellationToken token)
    {
        var (source, into, head) = request;
        var none = CancellationToken.None;
        if (!IsCommitId(source.Commit) || !IsCommitId(head)) throw new InvalidDataException("Not a commit ID.");
        if (source.Ref == null) throw new InvalidDataException("Not a full ref name.");
        await RequireNothingStoppedAsync(trustedRoot, token);
        if (await LineAsync(trustedRoot, token, "symbolic-ref", "--quiet", "HEAD") != Heads + into)
            throw new RefusedException($"{into} is no longer the branch you are on. Review the merge again.");
        if (await LineAsync(trustedRoot, token, "rev-parse", "--quiet", "--verify", "HEAD") != head)
            throw new RefusedException($"{into} has moved since you reviewed the merge. Review it again.");
        await RequireStartAsync(trustedRoot, source, token);
        if (await DirtyAsync(trustedRoot, token)) throw new RefusedException("Commit or discard your changes first.");
        var preview = await PreviewMergeAsync(trustedRoot, head, source.Commit, token);
        if (MergeRules.Blocked(preview, source.Name, into, []) is { } reason) throw new RefusedException(reason);
        var remotes = await RemotesWithAsync(trustedRoot, source.Commit, token);
        token.ThrowIfCancellationRequested();

        string? said = null;
        GitException? failure = null;
        try
        {
            // No token from here: stopping a merge part way would leave the working tree half changed. The branch can
            // have merge options of its own, such as --squash, which would give another result than the reviewed one.
            await RunAsync(trustedRoot, [], none, ["-c", "merge.autoStash=false", "-c", "submodule.recurse=false",
                .. into.Contains('=') ? [] : new[] { "-c", $"branch.{into}.mergeOptions=" },
                "merge", "--quiet", "--commit", "--no-squash", "--no-edit", "--no-overwrite-ignore",
                .. preview.FastForward ? new[] { "--ff-only" } : ["--no-ff", "-m", request.Message], source.Commit]);
        }
        catch (GitException ex)
        {
            (failure, said) = (ex, ex.Detail);
        }

        // Whatever Git said, the repository tells what happened.
        var reader = new GitReader(Executable);
        var root = Root(trustedRoot);
        if ((await reader.StagesAsync(root, none, "-u")).Count > 0) return new(MergeEnd.Conflicts) { Detail = said };
        if ((await reader.OperationAsync(root, none)).Operation == GitOperation.Merge) return new(MergeEnd.Stopped) { Detail = said };
        var made = (await LineAsync(trustedRoot, none, "rev-list", "--parents", "--max-count=1", "HEAD"))?.Split(' ') ?? [];
        var asReviewed = preview.FastForward ? made.FirstOrDefault() == source.Commit
            : made.Skip(1).SequenceEqual([head, source.Commit]);
        if (failure != null && !asReviewed) throw failure;
        // A hook can have added a commit or changed files, and then going back is no longer simple.
        return new(MergeEnd.Done, asReviewed && remotes != null && !await DirtyAsync(trustedRoot, none)
            ? new(Heads + into, head, made[0], preview.FastForward ? remotes : "") : null) { Detail = said };
    }

    public async Task UndoMergeAsync(Repository trustedRoot, MergeUndo undo, CancellationToken token)
    {
        await RequireNothingStoppedAsync(trustedRoot, token);
        if (await LineAsync(trustedRoot, token, "symbolic-ref", "--quiet", "HEAD") != undo.Branch
            || await LineAsync(trustedRoot, token, "rev-parse", "--quiet", "--verify", "HEAD") != undo.After)
            throw new UndoRefusedException("The branch has moved since the merge, so it was left as it is.");
        if (await RemotesWithAsync(trustedRoot, undo.After, token) != undo.Remotes)
            throw new UndoRefusedException("The merge has already been pushed, so it was left as it is.");
        if (await DirtyAsync(trustedRoot, token))
            throw new RefusedException("Commit or discard your changes first. Nothing was undone.");
        var root = Root(trustedRoot);
        var back = await new GitReader(Executable).RawAsync(root, token, "diff-tree", "-r", undo.After, undo.Before);
        if (GitReader.InTheWay(root, back.Where(pair => pair.Value.Action == 'A').Select(pair => pair.Key),
                back.Where(pair => pair.Value.Action == 'D').Select(pair => pair.Key), token) is [var first, ..])
            throw new UndoRefusedException($"{first} is now where the undo would put a file, so nothing was undone.");
        token.ThrowIfCancellationRequested();
        await RunAsync(trustedRoot, [], CancellationToken.None, "-c", "submodule.recurse=false", "reset", "--quiet", "--keep", undo.Before);
    }

    // The remote branches that have the commit. Null when Git cannot say.
    private async Task<string?> RemotesWithAsync(Repository repository, string commit, CancellationToken token)
    {
        try
        {
            return System.Text.Encoding.UTF8.GetString(await OutputAsync(repository, token,
                "for-each-ref", "--format=%(refname)", "--contains", commit, "refs/remotes"));
        }
        catch (GitException)
        {
            return null;
        }
    }
}
