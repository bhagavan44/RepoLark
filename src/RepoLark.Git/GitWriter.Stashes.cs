using System.Text;
using System.Text.RegularExpressions;
using RepoLark.Core;

namespace RepoLark.Git;

// Making a stash the user reviewed and bringing one back. Git's exit code does not say what state it left, so the
// list and the files are read again after each command, whatever it returned.
public sealed partial class GitWriter : IStasher
{
    // The branch's own settings must not make Git reach into submodules.
    private static readonly string[] Stash = ["-c", "submodule.recurse=false", "stash"];

    public Task<StashScope> PreviewStashAsync(Repository trustedRoot, CancellationToken token) =>
        new GitReader(Executable).PreviewStashAsync(trustedRoot, token);

    public Task<StashPreview> PreviewApplyAsync(Repository trustedRoot, StashEntry stash, CancellationToken token) =>
        new GitReader(Executable).PreviewApplyAsync(trustedRoot, stash, token);

    public async Task<StashMade> StashAsync(Repository trustedRoot, StashRequest request, CancellationToken token)
    {
        var none = CancellationToken.None;
        var reader = new GitReader(Executable);
        var root = Root(trustedRoot);
        await RequireNothingStoppedAsync(trustedRoot, token);
        var scope = await reader.PreviewStashAsync(trustedRoot, token);
        if (!scope.Same(request.Reviewed, request.Untracked))
            throw new RefusedException("Your changes are not the ones you were shown. Nothing was stashed. Review them again.");
        if (scope.Blocked(request.Untracked) is { } reason) throw new RefusedException(reason);
        var before = await reader.StashesAsync(root, token);
        var index = await LineAsync(trustedRoot, token, "write-tree");
        // A status can list a file that only its line endings make different, and there is nothing of it to save.
        var real = await NamesAsync(trustedRoot, token, "diff", "--name-only", "--no-ext-diff", "--no-renames", "-z");
        real.UnionWith(await NamesAsync(trustedRoot, token, "diff", "--cached", "--name-only", "--no-ext-diff", "--no-renames", "-z"));
        token.ThrowIfCancellationRequested();

        GitException? failure = null;
        try
        {
            // No token from here: stopped part way, some changes would be in the stash and some not.
            if (scope.Status.Head!.Length == 64 && !request.Untracked) await PushInPartsAsync(trustedRoot, request.Message.Trim());
            else
                await RunAsync(trustedRoot, [], none, [.. Stash, "push", "--quiet", .. request.Untracked ? new[] { "--include-untracked" } : [],
                    "--message=" + request.Message.Trim()]);
        }
        catch (GitException ex)
        {
            failure = ex;
        }

        try
        {
            return await CheckStashAsync(trustedRoot, request, scope, before, index, real, failure);
        }
        // Whatever is reported as failed is taken to have changed nothing.
        catch (Exception ex) when (ex != failure && ex is IOException and not RefusedException or InvalidDataException)
        {
            return new(null) { Unchecked = true, Detail = failure?.Detail ?? (ex as GitException)?.Detail };
        }
    }

    // What became of the changes, whatever Git's exit code was.
    private async Task<StashMade> CheckStashAsync(Repository trustedRoot, StashRequest request, StashScope scope,
        StashEntry[] before, string? index, HashSet<string> real, GitException? failure)
    {
        var none = CancellationToken.None;
        var reader = new GitReader(Executable);
        var root = Root(trustedRoot);
        var made = (await reader.StashesAsync(root, none)).FirstOrDefault(entry => entry.Base == scope.Status.Head
            && before.All(other => other.Id != entry.Id));
        var after = new StashScope(await reader.ReadAsync(trustedRoot, none));
        if (made == null)
        {
            if (!after.Status.Files.SequenceEqual(scope.Status.Files)) return new(null) { Detail = failure?.Detail };
            if (failure != null && scope.Status.Head!.Length == 64 && request.Untracked)
                throw new RefusedException("This version of Git cannot stash untracked files in a repository with SHA-256 objects. "
                    + "Nothing was changed. Stash without them.");
            throw failure ?? (IOException)new RefusedException("Git found nothing to stash.");
        }

        static IEnumerable<string> Names(IEnumerable<FileChange> files) =>
            files.SelectMany(file => file.OriginalPath == null ? new[] { file.Path } : [file.Path, file.OriginalPath]);
        var untracked = request.Untracked ? Names(scope.Untracked).ToArray() : [];
        var held = (await reader.StashFilesAsync(trustedRoot, made, none)).Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        var missing = Names(scope.Tracked).Where(real.Contains).Concat(untracked).Where(path => !held.Contains(path)).ToList();
        if (index == null || await LineAsync(trustedRoot, none, "rev-parse", made.Index + "^{tree}") != index)
            missing.AddRange(Names(scope.Tracked.Where(file => file.Staged)));
        var left = Names(after.Tracked).Intersect(Names(scope.Tracked)).Concat(Names(after.Untracked).Intersect(untracked));
        return new(made) { Missing = missing.Distinct().ToArray(), Left = left.Distinct().ToArray(), Detail = failure?.Detail };
    }

    // What "git stash push" does, one step at a time. With SHA-256 objects, Git 2.43 and others make the stash and then
    // fail to put it in the list, but each step works by itself. The files are cleared only once the stash is listed.
    private async Task PushInPartsAsync(Repository repository, string message)
    {
        var none = CancellationToken.None;
        // Every argument after "create" is taken for the message.
        var id = Encoding.ASCII.GetString(await OutputAsync(repository, none, [.. Stash, "create", .. message.Length == 0 ? [] : new[] { message }])).Trim();
        if (!IsCommitId(id)) return;
        await StoreAsync(repository, id, await LineAsync(repository, none, "log", "-1", "--no-show-signature", "--format=%s", id, "--") ?? message);
        await RunAsync(repository, [], none, "-c", "submodule.recurse=false", "reset", "--hard", "--quiet");
    }

    public async Task<StashApplied> ApplyAsync(Repository trustedRoot, StashPreview reviewed, bool pop, CancellationToken token)
    {
        var none = CancellationToken.None;
        var reader = new GitReader(Executable);
        var root = Root(trustedRoot);
        var stash = reviewed.Stash;
        await RequireNothingStoppedAsync(trustedRoot, token);
        var before = await reader.StashesAsync(root, token);
        if (before.All(entry => entry.Id != stash.Id))
            throw new RefusedException("This stash is no longer in the list, so nothing was changed.");
        var preview = await reader.PreviewApplyAsync(trustedRoot, stash, token);
        if (!preview.Same(reviewed))
            throw new RefusedException("Your branch or your files have changed since you were shown what this does. Nothing was changed. Review it again.");
        if (preview.Blocked is { } reason) throw new RefusedException(reason);
        token.ThrowIfCancellationRequested();

        GitException? failure = null;
        try
        {
            // The stash is named by its ID, so it does not matter where in the list it is by now. No token: stopped
            // part way, the files would be left half changed.
            await RunAsync(trustedRoot, [], none, [.. Stash, "apply", "--quiet", .. preview.RestoresStaged ? new[] { "--index" } : [], stash.Id]);
        }
        catch (GitException ex)
        {
            failure = ex;
        }

        try
        {
            return await CheckApplyAsync(trustedRoot, preview, before, pop, failure);
        }
        catch (Exception ex) when (ex != failure && ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new(StashEnd.Unchecked) { Detail = failure?.Detail ?? (ex as GitException)?.Detail };
        }
    }

    // What became of the files, whatever Git's exit code was. Only when all of it is there is the stash dropped.
    private async Task<StashApplied> CheckApplyAsync(Repository trustedRoot, StashPreview preview, StashEntry[] before, bool pop, GitException? failure)
    {
        var none = CancellationToken.None;
        var reader = new GitReader(Executable);
        var root = Root(trustedRoot);
        var stash = preview.Stash;
        var missing = stash.Untracked == null ? []
            : (await reader.TrackedAsync(root, stash.Untracked, none)).Where(path => !Path.Exists(Path.Combine(root, path))
                && new FileInfo(Path.Combine(root, path)).LinkTarget == null).Order(StringComparer.Ordinal).ToArray();
        StashApplied Ended(StashEnd end) => new(end) { Missing = missing, Detail = failure?.Detail };
        if ((await reader.StagesAsync(root, none, "-u")).Count > 0) return Ended(StashEnd.Conflicts);
        if (failure != null)
        {
            var now = await reader.ReadAsync(trustedRoot, none);
            if (now.Files.SequenceEqual(preview.Status.Files)) throw failure;
            return Ended(StashEnd.Partial);
        }
        if (missing.Length > 0) return Ended(StashEnd.Partial);

        // Everything is applied. Nothing from here on may report it as failed.
        StashUndo? undo = null;
        try
        {
            // Popped from further down, it could not go back to its place in the list.
            if (!pop || before[0].Id == stash.Id) undo = await UndoOfAsync(trustedRoot, preview);
            if (!pop) return new(StashEnd.Done, undo);
            return await DropAsync(trustedRoot, stash) is { } problem ? new(StashEnd.Kept, undo) { Detail = problem } : new(StashEnd.Done, undo);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return new(pop ? StashEnd.Kept : StashEnd.Done, undo) { Detail = (ex as GitException)?.Detail };
        }
    }

    // Removes that stash and no other. Returns null once it is gone, and otherwise what Git said.
    private async Task<string?> DropAsync(Repository repository, StashEntry stash)
    {
        var none = CancellationToken.None;
        var reader = new GitReader(Executable);
        var root = Root(repository);
        // Git can only drop a position, so it is looked up again at the last moment.
        var before = await reader.StashesAsync(root, none);
        if (before.FirstOrDefault(entry => entry.Id == stash.Id) is not { } entry) return null;
        var said = "";
        try
        {
            said = Encoding.UTF8.GetString(await OutputAsync(repository, none, [.. Stash, "drop", entry.Name]));
        }
        catch (GitException ex)
        {
            return ex.Detail;
        }
        // Another program can have moved the list in that moment. Git says which one it dropped.
        if (ObjectId().Match(said) is not { Success: true } dropped || dropped.Value == stash.Id)
            return (await reader.StashesAsync(root, none)).Count(other => other.Id == stash.Id) < before.Count(other => other.Id == stash.Id)
                ? null : "The stash list changed at the same moment.";
        await StoreAsync(repository, dropped.Value, await LineAsync(repository, none, "log", "-1", "--no-show-signature", "--format=%s", dropped.Value, "--") ?? "");
        return "The stash list changed at the same moment, so RepoLark put back what Git had dropped.";
    }

    [GeneratedRegex(@"\b(?:[0-9a-f]{64}|[0-9a-f]{40})\b")]
    private static partial Regex ObjectId();

    // Puts a stash at the top of the list.
    private async Task StoreAsync(Repository repository, string id, string message)
    {
        await RunAsync(repository, [], CancellationToken.None, [.. Stash, "store", "--quiet", "--message=" + message, id]);
        if ((await new GitReader(Executable).StashesAsync(Root(repository), CancellationToken.None)).All(entry => entry.Id != id))
            throw new GitException("Git command failed.", $"Git did not put the stash {id} back in the list.");
    }

    // Null when the working tree had changes of its own, or there is too much to check again.
    private async Task<StashUndo?> UndoOfAsync(Repository repository, StashPreview preview)
    {
        if (new StashScope(preview.Status).Tracked.Count > 0 || preview.FileCount is 0 or > StashPreview.Limit) return null;
        try
        {
            // What was staged and then taken back shows only in the index.
            var staged = !preview.RestoresStaged ? [] : (await new GitReader(Executable).RawAsync(Root(repository),
                CancellationToken.None, "diff-tree", "-r", preview.Stash.Base!, preview.Stash.Index!)).Keys.ToArray();
            return new(preview.Stash, preview.Status.Branch, preview.Status.Head!,
                await StampsAsync(repository, preview.Files.Select(file => file.Path).Concat(staged), CancellationToken.None));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task<PathStamp[]> StampsAsync(Repository repository, IEnumerable<string> paths, CancellationToken token)
    {
        var root = Root(repository);
        var index = await new GitReader(Executable).StagesAsync(root, token, "--stage");
        long size = 0;
        var stamps = new List<PathStamp>();
        foreach (var path in paths.Distinct())
        {
            Check([path]);
            var info = new FileInfo(Resolve(root, path));
            if (info.LinkTarget == null && info.Exists && (size += info.Length) > CopyLimit) throw new IOException("Too much to check.");
            var content = info.LinkTarget != null ? "link " + info.LinkTarget
                : info.Exists ? Hash(await File.ReadAllBytesAsync(info.FullName, token)) : null;
            stamps.Add(new(path, content, index.TryGetValue(path, out var sides)
                ? string.Join(' ', sides.Select(side => $"{side.Key} {side.Value.Mode} {side.Value.Id}")) : null));
        }
        return [.. stamps];
    }

    public async Task UndoApplyAsync(Repository trustedRoot, StashUndo undo, CancellationToken token)
    {
        var none = CancellationToken.None;
        var reader = new GitReader(Executable);
        var root = Root(trustedRoot);
        await RequireNothingStoppedAsync(trustedRoot, token);
        var status = await reader.ReadAsync(trustedRoot, token);
        if ((status.Branch, status.Head) != (undo.Branch, undo.Head))
            throw new UndoRefusedException("The branch has moved since the stash was applied, so nothing was undone.");
        PathStamp[] now;
        try
        {
            now = await StampsAsync(trustedRoot, undo.After.Select(stamp => stamp.Path), token);
        }
        catch (Exception ex) when (ex is IOException and not GitException or InvalidDataException)
        {
            throw new UndoRefusedException("The files have changed since the stash was applied, so nothing was undone.");
        }
        if (undo.After.Except(now).FirstOrDefault() is { } changed)
            throw new UndoRefusedException($"{changed.Path} has changed since the stash was applied, so nothing was undone.");
        var known = await reader.TrackedAsync(root, undo.Head, token);
        token.ThrowIfCancellationRequested();

        // First of all, so that the changes are never only in the files that go.
        if ((await reader.StashesAsync(root, none)).All(entry => entry.Id != undo.Stash.Id))
            await StoreAsync(trustedRoot, undo.Stash.Id, undo.Stash.Message);
        FileChange[] Files(bool old) => undo.After.Where(stamp => known.Contains(stamp.Path) == old).Select(stamp => new FileChange(stamp.Path, "M.")).ToArray();
        // New files go before the old ones return, as one can have taken the name of a folder.
        await PathsAsync(trustedRoot, Files(old: false), 0, none, "rm", "--cached", "--force", "--quiet", "--ignore-unmatch");
        foreach (var file in Files(old: false))
        {
            var full = Resolve(root, file.Path);
            File.Delete(full);
            for (var folder = Path.GetDirectoryName(full)!; folder.Length > root.Length && Directory.Exists(folder)
                && !Directory.EnumerateFileSystemEntries(folder).Any(); folder = Path.GetDirectoryName(folder)!) Directory.Delete(folder);
        }
        await PathsAsync(trustedRoot, Files(old: true), 0, none, "restore", "--source=HEAD", "--staged", "--worktree");
    }

    private async Task<HashSet<string>> NamesAsync(Repository repository, CancellationToken token, params string[] command) =>
        Encoding.UTF8.GetString(await OutputAsync(repository, token, command)).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);
}
