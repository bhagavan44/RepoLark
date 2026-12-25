using System.ComponentModel;
using System.Runtime.ExceptionServices;
using RepoLark.Core;

namespace RepoLark.Git;

// Making and removing working trees. Git is never forced, and what there is afterwards is always read again.
public sealed partial class GitWriter : IWorktreeEditor
{
    public async Task<AddedWorktree> AddWorktreeAsync(Repository trustedRoot, WorktreeRequest request, CancellationToken token)
    {
        var (folder, branch, commit) = (request.Folder.RootPath, request.Branch, request.Commit);
        if (!Path.IsPathFullyQualified(folder) || folder.Any(char.IsControl) || folder.Contains('\uFFFD')) throw new InvalidDataException("Not a full path.");
        if (!IsCommitId(commit) || request.NewFrom is { } from && from.Commit != commit) throw new InvalidDataException("Not a commit ID.");
        if (request.Follow && request.NewFrom?.CanFollow != true) throw new InvalidDataException("Only a remote branch can be followed.");
        var reference = Heads + branch;
        await RequireAllowedAsync(trustedRoot, branch, reference, token);
        var reader = new GitReader(Executable);
        var trees = await reader.WorktreesAsync(trustedRoot, token);
        if (trees.Any(tree => GitReader.SamePath(tree.Path, folder)))
            throw new RefusedException("Git already lists a worktree at this path. Choose another folder.");
        if (trees.FirstOrDefault(tree => tree.Branch == reference) is { } holder)
            throw new RefusedException($"{branch} is checked out in {holder.Path}.");
        await RequireFreeAsync(trustedRoot, branch, token);
        if (request.NewFrom is { } start) await RequireStartAsync(trustedRoot, start, token);
        else
        {
            var tip = await LineAsync(trustedRoot, token, "rev-parse", "--quiet", "--verify", reference + "^{commit}");
            if (tip != commit)
                throw new RefusedException(tip == null ? $"{branch} is no longer in this repository."
                    : $"{branch} has moved since it was read. Check it, then try again.");
        }
        // Hooks in a folder that Git does not track are not in a new working tree, and Git would run none without saying so.
        var hooks = "core.hooksPath=" + Path.GetFullPath(await LineAsync(trustedRoot, token, "rev-parse", "--git-path", "hooks")
            ?? throw new InvalidDataException(), Root(trustedRoot));
        request.Check?.Invoke(trees);

        // No token from here: stopping Git part way would leave half a working tree behind.
        token.ThrowIfCancellationRequested();
        var none = CancellationToken.None;
        // Making the branch by itself tells for certain that it is new, so a failure can take it away again.
        if (request.NewFrom != null) await RunAsync(trustedRoot, [], none, "branch", "--no-track", branch, commit);
        var madeFolder = false;
        Exception? failure = null;
        try
        {
            if (!Directory.Exists(folder))
            {
                // Not with the folders above it. This also shows that RepoLark can write there.
                Directory.CreateDirectory(folder);
                madeFolder = true;
            }
            await RunAsync(trustedRoot, [], none, "-c", hooks, "-c", "submodule.recurse=false", "-c", "checkout.defaultRemote=",
                "worktree", "add", "--quiet", "--no-guess-remote", "--", folder, branch);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            failure = ex;
        }

        Worktree? made;
        try
        {
            made = (await reader.WorktreesAsync(trustedRoot, none)).FirstOrDefault(tree => GitReader.SamePath(tree.Path, folder));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException)
        {
            throw new WorktreeLeftException($"Whether the worktree was made is not known. Look at {folder}"
                + $"{(request.NewFrom == null ? "" : $" and the branch {branch}")} before you try again.", Said(failure ?? ex));
        }
        if (made == null || made.IsMissing || made.Branch != reference || made.Head == null || made.IsLocked)
        {
            var left = await TakeBackAsync(trustedRoot, request, made, madeFolder);
            if (left != null) throw new WorktreeLeftException($"Git could not finish the worktree. {left}", Said(failure));
            if (failure != null) ExceptionDispatchInfo.Throw(failure);
            throw new GitException("Git did not make the worktree. Nothing was left behind.", "");
        }

        // It is there. Nothing from here on may report it as failed.
        var added = new AddedWorktree(made) { Follows = request.Follow, Problem = failure == null ? null : Said(failure) };
        if (request.Follow)
            try
            {
                await RunAsync(trustedRoot, [], none, "branch", "--quiet", "--set-upstream-to=" + request.NewFrom!.Ref, branch);
            }
            catch (GitException ex)
            {
                added = added with { Follows = false, Problem = added.Problem == null ? ex.Detail : $"{added.Problem}\n{ex.Detail}" };
            }
        try
        {
            return added with { FilesDiffer = await reader.DiffersAsync(request.Folder, commit, none) };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException)
        {
            return added with { FilesDiffer = true };
        }
    }

    private static string Said(Exception? failure) => failure is GitException { Detail: { Length: > 0 } detail } ? detail : failure?.Message ?? "";

    // Takes away only what this call made for certain. Returns what is still there, or null.
    private async Task<string?> TakeBackAsync(Repository repository, WorktreeRequest request, Worktree? made, bool madeFolder)
    {
        var none = CancellationToken.None;
        var (folder, branch) = (request.Folder.RootPath, request.Branch);
        var left = new List<string>();
        if (made != null) left.Add($"Git lists {folder}, but it is not complete.");
        else
            try
            {
                // Only when it is empty. Files there can be from a hook, or from someone else.
                if (madeFolder && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
                if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) left.Add($"There are files left in {folder}.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                left.Add($"The folder {folder} is still there.");
            }
        if (request.NewFrom == null) return Told();
        try
        {
            var reference = Heads + branch;
            // Git deletes it only while it is where it started, and no working tree may be on it.
            if (made == null && await CheckedOutAsync(repository, reference, none) == null)
                await RunAsync(repository, [], none, "update-ref", "-d", reference, request.Commit);
            else left.Add($"The new branch {branch} is still there.");
        }
        catch (GitException)
        {
            left.Add($"The new branch {branch} is still there.");
        }
        return Told();

        string? Told() => left.Count == 0 ? null : string.Join(" ", left);
    }

    public Task<WorktreeRemoval> PreviewRemoveWorktreeAsync(Repository trustedRoot, Repository folder, CancellationToken token) =>
        new GitReader(Executable).PreviewRemovalAsync(trustedRoot, folder, token);

    public async Task<RemovedWorktree> RemoveWorktreeAsync(Repository trustedRoot, Repository folder, WorktreeRemoval reviewed, bool ignoredToo,
        CancellationToken token)
    {
        var now = await PreviewRemoveWorktreeAsync(trustedRoot, folder, token);
        if (now.Blocked is { } reason) throw new RefusedException(reason);
        if (!now.SameAs(reviewed)) throw new RefusedException("The worktree changed since you reviewed it. Review it again.");
        if (now.Ignored.Count > 0 && !ignoredToo) throw new RefusedException("This would delete files that Git ignores. Confirm that first.");
        var path = now.Worktree.Path;
        var kept = now.Stranded is { } stranded ? await KeepAsync(trustedRoot, stranded.Tip.Id, RecoveryKind.Worktree, token) : null;
        GitException? failure = null;
        try
        {
            // No token from here: stopping it part way would leave half of the files. Git looks for changes itself once
            // more, and the user's settings must not hide any from it.
            await RunAsync(trustedRoot, [], CancellationToken.None, "-c", "core.fsmonitor=false", "-c", "status.showUntrackedFiles=all",
                "worktree", "remove", "--", path);
        }
        catch (GitException ex)
        {
            failure = ex;
        }
        bool listed, there;
        try
        {
            listed = (await new GitReader(Executable).WorktreesAsync(trustedRoot, CancellationToken.None)).Any(tree => GitReader.SamePath(tree.Path, path));
            there = Path.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException)
        {
            throw new WorktreeLeftException($"Whether the worktree was removed is not known. Look at {path} before you try again.", Said(failure ?? ex));
        }
        if (!listed) return new(kept) { FolderLeft = there, Detail = failure?.Detail };
        if (!there || failure == null)
            throw new WorktreeLeftException($"Git still lists {path}, and could not remove it completely. Look at the folder before you try again.", Said(failure));
        // The worktree still leads to the commit, so nothing needs to keep it.
        if (kept != null) await LetGoAsync(trustedRoot, kept);
        ExceptionDispatchInfo.Throw(failure);
        return null!;
    }

    private async Task LetGoAsync(Repository repository, RecoveryRef kept)
    {
        try
        {
            await RemoveKeptAsync(repository, kept, CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException)
        {
            // One more ref does no harm, and the user can remove it.
        }
    }

    public async Task<IReadOnlyList<MissingWorktree>> MissingWorktreesAsync(Repository trustedRoot, CancellationToken token)
    {
        var reader = new GitReader(Executable);
        var trees = await reader.WorktreesAsync(trustedRoot, token);
        var missing = new List<MissingWorktree>();
        foreach (var tree in trees.Where(tree => IsClearable(tree, trees)))
            missing.Add(new(tree) { Stranded = await reader.StrandedAsync(Root(trustedRoot), tree, token) });
        return missing;
    }

    // Git takes a folder that is there for a working tree with files, so only one that is gone is an entry by itself.
    private static bool IsClearable(Worktree tree, IReadOnlyList<Worktree> all) =>
        tree is { IsMissing: true, IsMain: false, IsLocked: false, IsTemporary: false } && !Path.Exists(tree.Path)
        && all.Count(other => GitReader.SamePath(other.Path, tree.Path)) == 1;

    public async Task<ClearedWorktrees> ClearWorktreesAsync(Repository trustedRoot, IReadOnlyList<MissingWorktree> reviewed, CancellationToken token)
    {
        var now = await MissingWorktreesAsync(trustedRoot, token);
        foreach (var entry in reviewed)
            if (now.FirstOrDefault(other => other.Worktree == entry.Worktree) is not { } same || same.Stranded?.Tip.Id != entry.Stranded?.Tip.Id)
                throw new RefusedException($"The entry for {entry.Worktree.Path} changed since you reviewed it. Review the list again.");
        var cleared = new List<Worktree>();
        var kept = 0;
        foreach (var (tree, stranded) in reviewed.Select(entry => (entry.Worktree, entry.Stranded)))
            try
            {
                token.ThrowIfCancellationRequested();
                if (stranded != null)
                {
                    await KeepAsync(trustedRoot, stranded.Tip.Id, RecoveryKind.Worktree, token);
                    kept++;
                }
                // It can come back, as with a drive that is connected again.
                if (Path.Exists(tree.Path)) throw new RefusedException($"{tree.Path} is back.");
                // Exactly this entry. Git refuses when it is locked, and "worktree prune" would take others with it.
                await RunAsync(trustedRoot, [], CancellationToken.None, "worktree", "remove", "--", tree.Path);
                cleared.Add(tree);
            }
            catch (OperationCanceledException) when (cleared.Count > 0)
            {
                return new(cleared, kept) { Problem = "Canceled." };
            }
            catch (IOException ex) when (cleared.Count > 0)
            {
                return new(cleared, kept) { Problem = $"The entry for {tree.Path} could not be cleared.", Detail = Said(ex) };
            }
        return new(cleared, kept);
    }
}
