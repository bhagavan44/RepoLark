using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Private refs that keep the commits a rewrite leaves behind.
public sealed partial class GitWriter : IRecoveryKeeper
{
    public async Task<RecoveryRef> KeepAsync(Repository trustedRoot, string commit, RecoveryKind kind, CancellationToken token)
    {
        if (!IsCommitId(commit)) throw new InvalidDataException("Not a commit ID.");
        var name = RecoveryRefs.Name(kind, commit, DateTimeOffset.UtcNow);
        const string failed = "The old commit could not be kept, so nothing was changed.";
        if (await LineAsync(trustedRoot, token, "rev-parse", "--quiet", "--verify", commit + "^{commit}") != commit)
            throw new RecoveryException(failed, $"There is no commit {commit} in this repository.");
        // From here on nothing stops it, or a lock could stay behind.
        token.ThrowIfCancellationRequested();
        var none = CancellationToken.None;
        try
        {
            // The empty old value means the ref must not exist.
            await RunAsync(trustedRoot, [], none, "update-ref", "--no-deref", name, commit, "");
            // Read back on its own, as a rewrite relies on it.
            var kept = Encoding.UTF8.GetString(await OutputAsync(trustedRoot, none, "for-each-ref",
                "--format=%(refname)%00%(objecttype)%00%(objectname)%00%(symref)", name)).TrimEnd('\r', '\n');
            if (kept != $"{name}\0commit\0{commit}\0") throw new RecoveryException(failed, $"Git did not keep {name}.");
        }
        catch (GitException ex) when (ex is not RecoveryException)
        {
            throw new RecoveryException(failed, ex.Detail) { ExitCode = ex.ExitCode };
        }
        return RecoveryRefs.Read(name, commit)!;
    }

    public async Task RemoveKeptAsync(Repository trustedRoot, RecoveryRef kept, CancellationToken token)
    {
        if (!IsCommitId(kept.Commit) || RecoveryRefs.Read(kept.Name, kept.Commit) == null)
            throw new InvalidDataException("Not a recovery ref.");
        var now = await LineAsync(trustedRoot, token, "for-each-ref", "--format=%(refname) %(objectname)%(symref)", kept.Name);
        if (now != $"{kept.Name} {kept.Commit}")
            throw new RefusedException("What RepoLark kept has changed since it was read. Refresh and look again.");
        // Git deletes it only if it still holds that commit.
        await RunAsync(trustedRoot, [], token, "update-ref", "--no-deref", "-d", kept.Name, kept.Commit);
    }
}
