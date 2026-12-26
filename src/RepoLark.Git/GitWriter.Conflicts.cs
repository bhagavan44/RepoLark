using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Resolving conflicted files, and finishing or giving up what stopped on them.
public sealed partial class GitWriter
{
    private const string Submodule = "160000";

    public async Task ResolveAsync(Repository trustedRoot, string path, ConflictSide side, bool replaceEdits,
        CancellationToken token)
    {
        var (state, stages, resolved) = await ConflictedAsync(trustedRoot, path, token);
        if (stages.Values.Any(stage => stage.Mode == Submodule))
            throw new RefusedException("Resolve a submodule with Git.");
        if (!replaceEdits && await EditedAsync(trustedRoot, path, stages, token)) throw new EditedException(path);
        if (resolved) await UnresolveAsync(trustedRoot, path, token);
        // In a rebase the user's commit is the one being applied, which Git calls theirs.
        var stage = (side == ConflictSide.Mine) != (state.Operation == GitOperation.Rebase) ? 2 : 3;
        // Once started, the file is not left half written.
        if (stages.ContainsKey(stage))
        {
            await RunAsync(trustedRoot, [], CancellationToken.None, "checkout-index", "--force", $"--stage={stage}", "--", path);
            await RunAsync(trustedRoot, [], CancellationToken.None, "--literal-pathspecs", "add", "--force", "--", path);
        }
        else await RunAsync(trustedRoot, [], CancellationToken.None, "--literal-pathspecs", "rm", "--force", "--quiet", "--", path);
    }

    public async Task MarkResolvedAsync(Repository trustedRoot, string path, CancellationToken token, bool withMarkers = false)
    {
        var (state, _, resolved) = await ConflictedAsync(trustedRoot, path, token);
        if (resolved) return;
        var file = state.Files.First(file => file.Path == path);
        if (!withMarkers && file.Markers > 0) throw new RefusedException($"{path} still has conflict markers.");
        if (!withMarkers && file.TooLarge) throw new RefusedException($"{path} is too large to look for conflict markers in.");
        await RunAsync(trustedRoot, [], token, "--literal-pathspecs", "add", "--all", "--force", "--", path);
    }

    public async Task ReopenAsync(Repository trustedRoot, string path, CancellationToken token)
    {
        var (_, stages, resolved) = await ConflictedAsync(trustedRoot, path, token);
        if (!resolved) return;
        var edited = await EditedAsync(trustedRoot, path, stages, token);
        if (!edited && stages.ContainsKey(2) && stages.ContainsKey(3))
        {
            // Writes the markers again, as older versions of Git can too.
            await RunAsync(trustedRoot, [], CancellationToken.None, "--literal-pathspecs", "checkout", "-m", "--", path);
        }
        else
        {
            await UnresolveAsync(trustedRoot, path, token);
            if (!edited)
                await RunAsync(trustedRoot, [], CancellationToken.None, "checkout-index", "--force",
                    $"--stage={(stages.ContainsKey(2) ? 2 : 3)}", "--", path);
        }
    }

    public async Task<bool> FinishAsync(Repository trustedRoot, CancellationToken token)
    {
        var state = await StateAsync(trustedRoot, token);
        if (state.Unresolved > 0) throw new RefusedException("Resolve every file first.");
        if (state.Operation == GitOperation.Rebase && await PlanAsync(trustedRoot, token) is { } plan)
            return await ContinueEditAsync(trustedRoot, plan, token);
        // The message Git prepared is used as it is, so no editor opens.
        string[] quiet = ["-c", "core.editor=true"];
        var committed = await CommitAsPickedAsync(trustedRoot, state.Operation, token);
        if (committed && state.Operation == GitOperation.CherryPick && !await QueuedAsync(trustedRoot, token)) return true;
        // After a commit made by hand there is nothing stopped to skip, only the rest of the list to apply.
        var stopped = await LineAsync(trustedRoot, token, "rev-parse", "--quiet", "--verify", "CHERRY_PICK_HEAD") != null;
        string[] command = state.Operation switch
        {
            // Without stripping, Git's list of conflicts would stay in the message.
            GitOperation.Merge => ["commit", "--no-edit", "--cleanup=strip"],
            GitOperation.Rebase => [.. quiet, "rebase", "--continue"],
            // A change that resolved to nothing has to be skipped, not committed.
            GitOperation.CherryPick => [.. quiet, "cherry-pick",
                !stopped || committed || await StagedAsync(trustedRoot, token) ? "--continue" : "--skip"],
            // Like a revert started here, the result is left staged to be reviewed and committed.
            GitOperation.Revert => await QueuedAsync(trustedRoot, token)
                ? [.. quiet, "revert", "--continue"] : ["revert", "--quit"],
            _ => throw new RefusedException("Finish this with Git.")
        };
        try
        {
            await RunAsync(trustedRoot, [], token, command);
        }
        catch (GitException)
        {
            // A rebase or a queue of picks goes on to the next commit, which can conflict in turn.
            if (await new GitReader(Executable).ConflictsAsync(trustedRoot, CancellationToken.None) is { Unresolved: > 0 })
                return false;
            throw;
        }
        return true;
    }

    // Commits a picked commit with its own message and author. Left to Git, a message is cleaned as if it
    // had been typed, which drops lines starting with # and so can empty it.
    private async Task<bool> CommitAsPickedAsync(Repository repository, GitOperation operation, CancellationToken token)
    {
        var file = operation switch
        {
            GitOperation.CherryPick => "CHERRY_PICK_HEAD",
            GitOperation.Rebase => "rebase-merge/stopped-sha",
            _ => null
        };
        if (file == null || !await StagedAsync(repository, token)) return false;
        async Task<string?> PathAsync(string name) => await LineAsync(repository, token, "rev-parse", "--git-path", name)
            is { } path ? Path.GetFullPath(path, Root(repository)) : null;
        // Squashing and rewording build their own messages, so only a plain pick is committed here.
        if (operation == GitOperation.Rebase && (await PathAsync("rebase-merge/done") is not { } done || !File.Exists(done)
                || File.ReadLines(done).LastOrDefault(line => line.Length > 0)?.StartsWith("pick ", StringComparison.Ordinal) != true))
            return false;
        if (await PathAsync(file) is not { } source || !File.Exists(source)) return false;
        var id = File.ReadAllText(source).Trim();
        if (id.Length == 0 || !id.All(char.IsAsciiHexDigit)) return false;
        await RunAsync(repository, [], token, "commit", "--quiet", "--allow-empty-message", "-C", id);
        return true;
    }

    private async Task<bool> StagedAsync(Repository repository, CancellationToken token) =>
        (await OutputAsync(repository, token, "diff", "--cached", "--name-only", "-z")).Length > 0;

    public async Task AbortAsync(Repository trustedRoot, CancellationToken token)
    {
        var preview = await PreviewAbortAsync(trustedRoot, token);
        if (preview.Blocked is { } reason) throw new RefusedException(reason);
        var command = preview.Operation switch
        {
            GitOperation.Merge => "merge",
            GitOperation.Rebase => "rebase",
            GitOperation.CherryPick => "cherry-pick",
            GitOperation.Revert => "revert",
            _ => throw new RefusedException("There is nothing to abort here.")
        };
        var edit = preview.Operation == GitOperation.Rebase ? await StoppedAsync(trustedRoot, token) : null;
        // Stopping an abort part way would leave the working tree half restored.
        await RunAsync(trustedRoot, [], CancellationToken.None, command, "--abort");
        if (edit != null && await LineAsync(trustedRoot, CancellationToken.None, "rev-parse", "--quiet", "--verify", "HEAD") == edit.Before)
            await ForgetKeptAsync(trustedRoot, edit.Kept);
    }

    // Checked right before a commit or checkout, as another program can stop part way at any time. A checkout
    // would silently drop a cherry-pick or revert, and a commit would conclude a merge.
    private async Task RequireNothingStoppedAsync(Repository repository, CancellationToken token, bool commit = false)
    {
        var reader = new GitReader(Executable);
        var root = Root(repository);
        var (operation, _) = await reader.OperationAsync(root, token);
        var unmerged = (await reader.StagesAsync(root, token, "-u")).Count > 0;
        var reason = commit ? OperationRules.BlocksCommit(operation, unmerged) : OperationRules.Blocked(operation, unmerged);
        if (reason != null) throw new InterruptedException(reason);
    }

    private async Task<ConflictState> StateAsync(Repository repository, CancellationToken token) =>
        await new GitReader(Executable).ConflictsAsync(repository, token)
            ?? throw new RefusedException("Nothing is waiting to be resolved.");

    // The sides Git holds for a file that has, or had, a conflict.
    private async Task<(ConflictState State, Dictionary<int, (string Mode, string Id)> Stages, bool Resolved)>
        ConflictedAsync(Repository repository, string path, CancellationToken token)
    {
        Check([path]);
        var state = await StateAsync(repository, token);
        var file = state.Files.FirstOrDefault(f => f.Path == path)
            ?? throw new RefusedException($"{path} has no conflict now.");
        var reader = new GitReader(Executable);
        var stages = await reader.StagesAsync(Root(repository), token, file.Resolved ? "--resolve-undo" : "-u", path);
        return (state, stages.GetValueOrDefault(path) ?? [], file.Resolved);
    }

    private async Task UnresolveAsync(Repository repository, string path, CancellationToken token)
    {
        await RunAsync(repository, [], token, "update-index", "--unresolve", "--", path);
        if (!(await new GitReader(Executable).StagesAsync(Root(repository), token, "-u", path)).ContainsKey(path))
            throw new RefusedException("This version of Git cannot take that choice back. Abort and start again.");
    }

    // Whether the file holds something no side and no plain merge of them produced.
    private async Task<bool> EditedAsync(Repository repository, string path,
        Dictionary<int, (string Mode, string Id)> stages, CancellationToken token)
    {
        var full = Path.Combine(Root(repository), path);
        // A missing file has nothing in it to lose.
        if (!File.Exists(full)) return false;
        var now = await LineAsync(repository, token, "hash-object", $"--path={path}", "--", path);
        if (stages.Where(pair => pair.Key > 1).Any(pair => pair.Value.Id == now)) return false;
        if (!stages.TryGetValue(2, out var ours) || !stages.TryGetValue(3, out var theirs)) return true;

        var folder = Directory.CreateTempSubdirectory("repolark-merge-");
        try
        {
            async Task<string> Copy(string name, string? id)
            {
                var file = Path.Combine(folder.FullName, name);
                var content = id == null ? [] : await OutputAsync(repository, token, "cat-file", "--filters", $"--path={path}", id);
                await File.WriteAllBytesAsync(file, content, token);
                return file;
            }

            string[] files =
            [
                await Copy("ours", ours.Id),
                await Copy("base", stages.TryGetValue(1, out var common) ? common.Id : null),
                await Copy("theirs", theirs.Id)
            ];
            var merged = await MergedAsync(repository, files, token);
            // Marker lines name their sides, which differ between commands. Line endings can differ too.
            static string Plain(string text) => string.Join('\n', text.Split('\n').Select(line => line.TrimEnd('\r'))
                .Select(line => line.Length >= 7 && (line.StartsWith("<<<<<<<", StringComparison.Ordinal)
                    || line.StartsWith(">>>>>>>", StringComparison.Ordinal) || line.StartsWith("|||||||", StringComparison.Ordinal))
                    ? line[..7] : line));
            return merged == null || Plain(merged) != Plain(await File.ReadAllTextAsync(full, token));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // What a merge of the three files gives, markers and all. Null when Git cannot merge them.
    private async Task<string?> MergedAsync(Repository repository, string[] files, CancellationToken token)
    {
        using var output = new MemoryStream();
        try
        {
            await RunAsync(repository, [], token, output, ["merge-file", "--stdout", .. files]);
        }
        catch (GitException) when (output.Length > 0)
        {
            // The exit code counts the conflicts.
        }
        catch (GitException)
        {
            return null;
        }
        return Encoding.UTF8.GetString(output.ToArray());
    }

    private async Task<bool> QueuedAsync(Repository repository, CancellationToken token)
    {
        var todo = await LineAsync(repository, token, "rev-parse", "--git-path", "sequencer/todo");
        return todo != null && File.Exists(Path.GetFullPath(todo, Root(repository)))
            && File.ReadLines(Path.GetFullPath(todo, Root(repository))).Count(line => line.Length > 0 && line[0] != '#') > 1;
    }
}
