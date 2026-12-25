using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Moving the current branch to a commit the user reviewed. Git changes the files and the index before the branch, so
// everything that can refuse is asked first, and all three are read again afterwards.
public sealed partial class GitWriter : IResetter
{
    public Task<ResetPreview> PreviewResetAsync(Repository trustedRoot, string target, CancellationToken token) =>
        new GitReader(Executable).PreviewResetAsync(trustedRoot, target, token);

    public async Task<ResetResult> ResetAsync(Repository trustedRoot, ResetRequest request, CancellationToken token)
    {
        var (reviewed, mode, confirmed) = request;
        var (head, target) = (reviewed.Head.Id, reviewed.Target.Id);
        var now = await PreviewResetAsync(trustedRoot, target, token);
        if (now.Branch != reviewed.Branch || now.Head.Id != head)
            throw new RefusedException("The branch has moved since you reviewed the reset. Nothing was changed.");
        if (now.StagedKey != reviewed.StagedKey) throw new RefusedException("The staged files changed since you reviewed the reset. Review it again.");
        if (mode == ResetMode.Hard && now.FilesKey != reviewed.FilesKey)
            throw new RefusedException("Your files changed since you reviewed the reset. Review it again.");
        if (ResetRules.Blocked(now, mode) is { } reason) throw new RefusedException(reason);
        if (mode == ResetMode.Hard && now.Loses && !confirmed)
            throw new RefusedException("This would throw away changes that are in no commit. Confirm that first.");
        await RequireMovableAsync(trustedRoot, head, target, token);
        if (mode == ResetMode.Hard) await NoteDatesAsync(trustedRoot, token);

        var kept = await KeepAsync(trustedRoot, head, RecoveryKind.Reset, token);
        GitException? failure = null;
        try
        {
            // No token from here: stopping it part way would leave the files half changed.
            await RunAsync(trustedRoot, [], CancellationToken.None, "-c", "submodule.recurse=false", "reset", "--quiet",
                "--" + mode.ToString().ToLowerInvariant(), target, "--");
        }
        catch (GitException ex)
        {
            failure = ex;
        }
        return await Task.Run(() => CheckResetAsync(trustedRoot, now, mode, kept, failure));
    }

    // Asks Git to lock the branch for this move and let go again. Without this, a branch that is locked or protected by
    // a hook would only be noticed once the files are changed.
    private async Task RequireMovableAsync(Repository repository, string head, string target, CancellationToken token)
    {
        try
        {
            await RunAsync(repository, Encoding.ASCII.GetBytes($"start\nupdate HEAD {target} {head}\nprepare\nabort\n"), token, "update-ref", "--stdin");
        }
        catch (GitException ex) when (ex.Detail.Contains("unknown command: start", StringComparison.Ordinal))
        {
            // Git before 2.27 cannot be asked.
        }
    }

    // Has Git compare files with a new date by their content. A hard reset would write those again that did not change,
    // with other line endings than they have now. No content in the index changes.
    private async Task NoteDatesAsync(Repository repository, CancellationToken token)
    {
        try
        {
            await RunAsync(repository, [], token, "-c", "core.fsmonitor=false", "update-index", "-q", "--refresh");
        }
        catch (GitException)
        {
            // It also fails to say that some files did change. The reset itself says what is wrong with the index.
        }
    }

    // Reads what there is now, whatever Git said.
    private async Task<ResetResult> CheckResetAsync(Repository repository, ResetPreview before, ResetMode mode, RecoveryRef kept, GitException? failure)
    {
        var none = CancellationToken.None;
        var (head, target) = (before.Head.Id, before.Target.Id);
        var detail = failure?.Detail ?? "";
        string? at = null;
        bool done, unchanged, filesDiffer;
        try
        {
            var reader = new GitReader(Executable);
            var root = Root(repository);
            at = await LineAsync(repository, none, "rev-parse", "--quiet", "--verify", "HEAD");
            var sameBranch = await LineAsync(repository, none, "symbolic-ref", "--quiet", "HEAD") == before.Branch;
            var staged = GitReader.Key(await reader.SidesAsync(root, none, "diff-index", "--cached", "--ita-invisible-in-index", head));
            var asReviewed = mode == ResetMode.Soft ? staged == before.StagedKey
                : (await reader.SidesAsync(root, none, "diff-index", "--cached", target)).Count == 0;
            done = sameBranch && at == target && asReviewed;
            filesDiffer = mode == ResetMode.Hard && (await reader.SidesAsync(root, none, "diff", target)).Count > 0;
            unchanged = !done && sameBranch && at == head && staged == before.StagedKey
                && (mode != ResetMode.Hard || GitReader.FilesKey(root, await reader.UnstagedAsync(root, none), none) == before.FilesKey);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException)
        {
            throw new ResetUnknownException(kept, at == target ? true : at == head ? false : null, detail);
        }

        if (failure != null && unchanged)
        {
            // The branch still has the commit, so nothing needs to keep it.
            try
            {
                await RemoveKeptAsync(repository, kept, none);
            }
            catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException)
            {
                // One more ref does no harm, and the user can remove it.
            }
            ExceptionDispatchInfo.Throw(failure);
        }
        if (!done || failure != null && filesDiffer) throw new ResetUnknownException(kept, at == target ? true : at == head ? false : null, detail);
        var restorable = mode switch
        {
            ResetMode.Soft => true,
            ResetMode.Mixed => before.Staged.Count == 0 && !before.IndexHasMarks,
            _ => before.Clean && !filesDiffer
        };
        return new(kept, restorable && head != target ? new(mode, before.Branch, head, target, before.StagedKey) : null)
        {
            FilesDiffer = filesDiffer,
            Interrupted = failure != null,
            Detail = detail.Length == 0 ? null : detail
        };
    }

    public async Task UndoResetAsync(Repository trustedRoot, ResetUndo undo, CancellationToken token)
    {
        var (mode, branch, before, after, stagedKey) = undo;
        await RequireNothingStoppedAsync(trustedRoot, token);
        if (await LineAsync(trustedRoot, token, "symbolic-ref", "--quiet", "HEAD") != branch
            || await LineAsync(trustedRoot, token, "rev-parse", "--quiet", "--verify", "HEAD") != after)
            throw new UndoRefusedException("The branch has moved since the reset, so it was left as it is.");
        var root = Root(trustedRoot);
        var reader = new GitReader(Executable);
        const string stagedSince = "Something was staged since the reset, so nothing was undone.";
        switch (mode)
        {
            case ResetMode.Soft:
                if (GitReader.Key(await reader.SidesAsync(root, token, "diff-index", "--cached", "--ita-invisible-in-index", before)) != stagedKey)
                    throw new UndoRefusedException(stagedSince);
                // The index and the files never changed. Git moves the ref only if it is still where the reset put it.
                await RunAsync(trustedRoot, [], token, branch == null ? ["update-ref", "--no-deref", "-m", "undo reset", "HEAD", before, after]
                    : ["update-ref", "-m", "undo reset", branch, before, after]);
                return;
            case ResetMode.Mixed:
                if ((await reader.SidesAsync(root, token, "diff-index", "--cached", after)).Count > 0
                    || (await reader.UnstagedAsync(root, token)).Values.Any(change => change.Action == 'A'))
                    throw new UndoRefusedException(stagedSince);
                await RequireMovableAsync(trustedRoot, after, before, token);
                break;
            default:
                if (await DirtyAsync(trustedRoot, token)) throw new RefusedException("Commit or discard your changes first. Nothing was undone.");
                var back = await reader.RawAsync(root, token, "diff-tree", "-r", after, before);
                if (GitReader.InTheWay(root, back.Where(pair => pair.Value.Action == 'A').Select(pair => pair.Key),
                        back.Where(pair => pair.Value.Action == 'D').Select(pair => pair.Key), token) is [var first, ..])
                    throw new UndoRefusedException($"{first} is now where the undo would put a file, so nothing was undone.");
                await RequireMovableAsync(trustedRoot, after, before, token);
                break;
        }
        token.ThrowIfCancellationRequested();
        await RunAsync(trustedRoot, [], CancellationToken.None, "-c", "submodule.recurse=false", "reset", "--quiet",
            mode == ResetMode.Mixed ? "--mixed" : "--keep", before, "--");
    }
}
