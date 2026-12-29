using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Renaming and deleting one branch, and local tags. Everything is checked again right before it is written.
public sealed partial class GitWriter : IRefEditor
{
    private const string Heads = "refs/heads/", TagRefs = "refs/tags/";

    public async Task<RenamedBranch> RenameBranchAsync(Repository trustedRoot, BranchRename request, CancellationToken token)
    {
        // Git would add the branch's settings to these, and it could follow two branches at once.
        if (request.To != request.Name && (await BranchConfigAsync(trustedRoot, request.To, token)).Count > 0)
            throw new RefusedException($"This repository still has settings for an earlier branch named {request.To}. "
                + "Choose another name.");
        return await RenameAsync(trustedRoot, request, token);
    }

    public Task UndoRenameBranchAsync(Repository trustedRoot, RenamedBranch renamed, CancellationToken token) =>
        RenameAsync(trustedRoot, new(renamed.Name, renamed.From, renamed.Tip), token);

    private async Task<RenamedBranch> RenameAsync(Repository repository, BranchRename request, CancellationToken token)
    {
        var (name, to, tip) = request;
        if (!IsCommitId(tip)) throw new InvalidDataException("Not a commit ID.");
        if (to == name) throw new RefusedException($"The branch is named {name} already.");
        var others = (await NamesAsync(repository, Heads, token)).Where(branch => branch != name).ToArray();
        if (BranchNames.Check(to, others) is { } reason) throw new RefusedException(reason);
        await RequireAllowedAsync(repository, to, Heads + to, token);
        await RequireNothingStoppedAsync(repository, token);
        await RequireStartAsync(repository, new(tip, Heads + name), token);
        if (await UnbornInAsync(repository, Heads + to, token) is { } place)
            throw new RefusedException($"{to} is checked out in {place}.");
        await RequireFreeAsync(repository, name, token);

        var folds = await FoldsAsync(repository, Heads + to, token);
        if (folds && RefCase.Clash(to, others) is { } clash) throw new RefusedException(AsOne(to, clash));
        // From here on nothing stops it. Git takes the old name away before it writes the new one.
        token.ThrowIfCancellationRequested();
        if (!folds || !to.Equals(name, StringComparison.OrdinalIgnoreCase))
            return new(name, to, tip) { Problem = await MoveAsync(repository, name, to, tip) };

        // Where Fix and fix are one file, Git finds the new name taken by the branch itself, and would need force.
        // Another name in between does without.
        var between = $"repolark-rename-{Guid.NewGuid():N}";
        var problem = await MoveAsync(repository, name, between, tip);
        try
        {
            problem = await MoveAsync(repository, between, to, tip) ?? problem;
        }
        catch (GitException)
        {
            await MoveAsync(repository, between, name, tip);
            throw;
        }
        return new(name, to, tip) { Problem = problem };
    }

    // Renames once. Returns null, or what Git said when it failed after the branch had its new name.
    private async Task<string?> MoveAsync(Repository repository, string from, string to, string tip)
    {
        var none = CancellationToken.None;
        try
        {
            await RunAsync(repository, [], none, "branch", "-m", "--", from, to);
            return null;
        }
        catch (GitException ex)
        {
            if (await LineAsync(repository, none, "rev-parse", "--quiet", "--verify", Heads + to) != tip
                || await LineAsync(repository, none, "rev-parse", "--quiet", "--verify", Heads + from) != null)
                throw;
            return ex.Detail;
        }
    }

    public Task<DeletedBranch> DeleteBranchAsync(Repository trustedRoot, string baseRef, LocalBranch branch,
        CancellationToken token) => DeleteLocalAsync(trustedRoot, baseRef, branch, null, token);

    public Task<DeletedBranch> DeleteMissingAsync(Repository trustedRoot, string baseRef, string baseTip, LocalBranch branch,
        CancellationToken token) => DeleteLocalAsync(trustedRoot, baseRef, branch, baseTip, token);

    private async Task<DeletedBranch> DeleteLocalAsync(Repository trustedRoot, string baseRef, LocalBranch branch,
        string? reviewedBase, CancellationToken token)
    {
        var name = branch.Name;
        await RequireNothingStoppedAsync(trustedRoot, token);
        await RequireStartAsync(trustedRoot, new(branch.Tip, Heads + name), token);
        if (await CheckedOutAsync(trustedRoot, Heads + name, token) is { } place)
            throw new RefusedException($"{name} is checked out in {place}.");
        if (await LineAsync(trustedRoot, token, "symbolic-ref", "--quiet", Heads + name) is { } other)
            throw new RefusedException($"{name} is only another name for {other}, so it was left as it is.");
        if (baseRef.Split('/', 4) is ["refs", "remotes", _, var main] && main == name)
            throw new RefusedException($"{name} is the default branch.");
        await RequireFreeAsync(trustedRoot, name, token);
        if (reviewedBase != null)
        {
            var report = await new GitReader(Executable).BranchesAsync(trustedRoot, token);
            if (report.Base != baseRef || report.BaseName == name || !report.Branches.Contains(branch)
                || branch is not { Upstream: not null, Ahead: null, Behind: null, Worktree: null }
                || await LineAsync(trustedRoot, token, "rev-parse", "--verify", baseRef) != reviewedBase)
                throw new RefusedException($"Review {name} again. The branch, its upstream or the default branch changed.");
            await KeepAsync(trustedRoot, branch.Tip, RecoveryKind.Branch, token);
            return await RemoveLocalAsync(trustedRoot, branch, token);
        }
        if (!await ContainsAsync(trustedRoot, baseRef, branch.Tip, token))
            throw new RefusedException($"{name} has commits that are not in {baseRef["refs/remotes/".Length..]}.");
        return (await DeleteMergedAsync(trustedRoot, baseRef, [branch], token)).SingleOrDefault()
            ?? throw new RefusedException($"{name} changed just now. Check it, then try again.");
    }

    public async Task<string> CreateTagAsync(Repository trustedRoot, TagRequest request, CancellationToken token)
    {
        var (name, start) = request;
        if (!IsCommitId(start.Commit)) throw new InvalidDataException("Not a commit ID.");
        if (start.Ref?.StartsWith("refs/", StringComparison.Ordinal) == false) throw new InvalidDataException("Not a full ref name.");
        var tags = await NamesAsync(trustedRoot, TagRefs, token);
        if (TagNames.Check(name, tags) is { } reason) throw new RefusedException(reason);
        if (await FoldsAsync(trustedRoot, TagRefs + name, token) && RefCase.Clash(name, tags) is { } clash)
            throw new RefusedException(AsOne(name, clash));
        await RequireStartAsync(trustedRoot, start, token);

        // Git refuses a tag that exists, and the commit is named by its ID, so nothing that happens meanwhile is
        // written over.
        if (string.IsNullOrWhiteSpace(request.Message))
            // Without this, a user who signs tags would be asked for a message in an editor.
            await RunAsync(trustedRoot, [], token, "tag", "--no-sign", name, start.Commit);
        else
            // The message goes in on standard input, so none of it is read as an option. Lines that start with # stay.
            await RunAsync(trustedRoot, Encoding.UTF8.GetBytes(request.Message), token, "tag", "--cleanup=whitespace",
                "--file=-", name, start.Commit);
        return await LineAsync(trustedRoot, CancellationToken.None, "rev-parse", "--verify", TagRefs + name)
            ?? throw new RefusedException($"{name} was made, but is gone again.");
    }

    public async Task DeleteTagAsync(Repository trustedRoot, string name, string holds, CancellationToken token)
    {
        if (!IsCommitId(holds)) throw new InvalidDataException("Not an object ID.");
        var now = await LineAsync(trustedRoot, token, "rev-parse", "--quiet", "--verify", TagRefs + name);
        if (now == null) throw new RefusedException($"There is no tag named {name} any more.");
        if (now != holds) throw new RefusedException($"The tag {name} has changed since it was read, so it was left as it is.");
        if (await LineAsync(trustedRoot, token, "symbolic-ref", "--quiet", TagRefs + name) is { } other)
            throw new RefusedException($"{name} is only another name for {other}, so it was left as it is.");
        // Git deletes it only if it still holds that object.
        await RunAsync(trustedRoot, [], token, "update-ref", "--no-deref", "-d", TagRefs + name, holds);
    }

    public async Task RestoreTagAsync(Repository trustedRoot, string name, string holds, CancellationToken token)
    {
        if (!IsCommitId(holds)) throw new InvalidDataException("Not an object ID.");
        if (await LineAsync(trustedRoot, token, "rev-parse", "--quiet", "--verify", TagRefs + name) != null)
            throw new RefusedException($"A tag named {name} exists again, so it was left as it is.");
        // The empty old value means the ref must not exist.
        await RunAsync(trustedRoot, [], token, "update-ref", TagRefs + name, holds, "");
    }

    private async Task<string[]> NamesAsync(Repository repository, string prefix, CancellationToken token) =>
        Encoding.UTF8.GetString(await OutputAsync(repository, token, "for-each-ref", "--format=%(refname)", prefix.TrimEnd('/')))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')[prefix.Length..]).ToArray();

    // Whether names that differ only in capital letters are one file here. No listed name is the new one, so finding
    // it anyway says so too.
    private async Task<bool> FoldsAsync(Repository repository, string reference, CancellationToken token) =>
        await LineAsync(repository, token, "config", "--type=bool", "core.ignoreCase") == "true"
        || await LineAsync(repository, token, "rev-parse", "--quiet", "--verify", reference) != null;

    private static string AsOne(string name, string other) =>
        $"This computer does not tell {name} and {other} apart. Choose another name.";

    private async Task RequireFreeAsync(Repository repository, string branch, CancellationToken token)
    {
        if ((await AwaitedAsync(repository, token)).Contains(Heads + branch))
            throw new RefusedException($"A rebase or bisect still needs {branch}. Finish it first.");
    }

    // The branches that a rebase or bisect in any working tree will come back to. HEAD is not on them meanwhile, so Git
    // does not list them as checked out.
    private async Task<HashSet<string>> AwaitedAsync(Repository repository, CancellationToken token)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        if (await LineAsync(repository, token, "rev-parse", "--git-common-dir") is not { } common) return found;
        common = Path.GetFullPath(common, Root(repository));
        var linked = Path.Combine(common, "worktrees");
        foreach (var place in Directory.Exists(linked) ? Directory.GetDirectories(linked).Prepend(common) : [common])
        {
            // The last one also lists the other branches that a rebase moves along.
            foreach (var file in new[] { "rebase-merge/head-name", "rebase-apply/head-name", "rebase-merge/update-refs" })
                found.UnionWith(Lines(Path.Combine(place, file)));
            found.UnionWith(Lines(Path.Combine(place, "BISECT_START")).Select(name => Heads + name));
        }
        return found;

        static string[] Lines(string path)
        {
            try
            {
                return File.ReadAllLines(path);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return [];
            }
        }
    }
}
