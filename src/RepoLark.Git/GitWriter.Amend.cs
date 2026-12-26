using System.Runtime.ExceptionServices;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Replacing the latest commit. The old one is kept first, and what the branch holds afterwards says what happened.
public sealed partial class GitWriter : ICommitAmender
{
    public Task<AmendPreview> PreviewAmendAsync(Repository trustedRoot, CancellationToken token) =>
        new GitReader(Executable).PreviewAmendAsync(trustedRoot, token);

    public async Task<AmendResult> AmendAsync(Repository trustedRoot, AmendRequest request, CancellationToken token)
    {
        var (reviewed, message, confirmed) = request;
        var old = reviewed.Commit.Id;
        var now = await PreviewAmendAsync(trustedRoot, token);
        if (now.Branch != reviewed.Branch || now.Commit.Id != old || !now.Commit.Parents.SequenceEqual(reviewed.Commit.Parents))
            throw new RefusedException("The branch has moved since you reviewed the amend. Nothing was changed.");
        const string stagedElse = "The staged files changed since you reviewed the amend. Review it again.";
        if (now.StagedKey != reviewed.StagedKey) throw new RefusedException(stagedElse);
        if (AmendRules.Blocked(now, message) is { } reason) throw new RefusedException(reason);
        if (now.Remotes == null ? reviewed.Remotes != null : now.Remotes.Except(reviewed.Remotes ?? []).Any())
            throw new RefusedException("The commit was pushed since you reviewed the amend. Review it again.");
        if (now.MayBeShared && !confirmed) throw new RefusedException("A remote may have this commit. Confirm that first.");
        // Written now, so that the tree is known by its ID and compared as a whole.
        var tree = Encoding.ASCII.GetString(await OutputAsync(trustedRoot, token, "write-tree")).Trim();
        if (await new GitReader(Executable).StagedKeyAsync(Root(trustedRoot), old, tree, token) != reviewed.StagedKey)
            throw new RefusedException(stagedElse);

        var kept = await KeepAsync(trustedRoot, old, RecoveryKind.Amend, token);
        Exception? failure = null;
        try
        {
            // A commit that had no changes before may stay like that.
            await RunAsync(trustedRoot, Encoding.UTF8.GetBytes(message), token, ["commit", "--quiet", "--amend",
                .. now is { Staged.Count: 0, Files.Count: 0 } ? new[] { "--allow-empty" } : [], "--file=-"]);
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        return await AmendedAsync(trustedRoot, reviewed, tree, kept, failure);
    }

    // Reads what the branch holds now. Nothing here can be canceled, as it decides whether the old commit stays kept.
    private async Task<AmendResult> AmendedAsync(Repository repository, AmendPreview reviewed, string tree, RecoveryRef kept, Exception? failure)
    {
        var none = CancellationToken.None;
        var old = reviewed.Commit;
        string[] made;
        string? holds, branch;
        try
        {
            made = (await LineAsync(repository, none, "rev-list", "--parents", "--max-count=1", reviewed.Branch ?? "HEAD"))?.Split(' ') ?? [];
            holds = made.Length == 0 ? null : await LineAsync(repository, none, "rev-parse", "--quiet", "--verify", made[0] + "^{tree}");
            branch = await LineAsync(repository, none, "symbolic-ref", "--quiet", "HEAD");
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            (made, holds, branch) = ([], null, null);
        }
        var detail = (failure as GitException)?.Detail ?? "";

        if (made.Length > 0 && made[0] == old.Id)
        {
            // The branch still has the old commit, so nothing needs to keep it.
            try
            {
                await RemoveKeptAsync(repository, kept, none);
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                // One more ref does no harm, and the user can remove it.
            }
            if (failure != null) ExceptionDispatchInfo.Throw(failure);
            return new(old.Id, null);
        }

        var inPlace = made.Skip(1).SequenceEqual(old.Parents);
        if (failure != null && (made.Length == 0 || !inPlace || holds != tree)) throw new AmendUnknownException(kept, detail);
        if (made.Length == 0) return new(null, kept);
        var asReviewed = inPlace && holds == tree;
        return new(made[0], kept, asReviewed && branch == reviewed.Branch && await IndexHoldsAsync(repository, made[0])
            ? new(branch, old.Id, made[0]) : null)
        {
            FilesDiffer = holds != tree,
            ParentsDiffer = !inPlace,
            Interrupted = failure != null,
            Detail = detail.Length == 0 ? null : detail
        };
    }

    // Whether going back would leave staged exactly what was staged before.
    private async Task<bool> IndexHoldsAsync(Repository repository, string commit)
    {
        try
        {
            return (await OutputAsync(repository, CancellationToken.None, "diff-index", "--cached", "--raw", "--ita-invisible-in-index",
                "--ignore-submodules=none", commit, "--")).Length == 0;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
