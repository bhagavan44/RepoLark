using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Carrying out a reviewed plan with Git's own interactive rebase. The plan that Git gets has only its fixed words and
// commit IDs in it, and arrives in an environment variable. A new message is a commit of its own without changes that
// Git takes the message from, so no editor, no command line and no temporary file ever has one, and a rebase that
// stopped can go on after a restart with what is in the repository.
public sealed partial class GitWriter : ICommitEditor
{
    private const string PlanVariable = "REPOLARK_TODO";
    // Git runs this through its shell with the file to write as the only argument. It never changes.
    private const string PlanEditor = $"printf %s \"${PlanVariable}\" >\"$1\" && :";
    // Git leaves out the first line of a message that starts like this, and uses the rest as it is.
    private const string NewMessage = "amend! RepoLark\n\n";

    // What could change the plan, open an editor, or touch another branch or a submodule.
    private static readonly string[] EditSettings =
    [
        "-c", "core.editor=true", "-c", "core.commentChar=#", "-c", "commit.cleanup=verbatim", "-c", "submodule.recurse=false",
        "-c", "rebase.autoSquash=false", "-c", "rebase.autoStash=false", "-c", "rebase.updateRefs=false", "-c", "rebase.rebaseMerges=false",
        "-c", "rebase.missingCommitsCheck=error", "-c", "rebase.abbreviateCommands=false", "-c", "rebase.instructionFormat=%s"
    ];

    public Task<EditRange> ReadRangeAsync(Repository trustedRoot, string first, CancellationToken token) =>
        new GitReader(Executable).ReadRangeAsync(trustedRoot, first, token);

    public Task<EditForecast> ForecastAsync(Repository trustedRoot, EditRange range, IReadOnlyList<EditStep> steps, CancellationToken token) =>
        new GitReader(Executable).ForecastAsync(trustedRoot, range, steps, token);

    public async Task<EditResult> EditAsync(Repository trustedRoot, EditRequest request, CancellationToken token)
    {
        var (reviewed, steps, confirmed) = request;
        if (EditRules.Blocked(reviewed, steps) is { } reason) throw new RefusedException(reason);
        var now = await ReadRangeAsync(trustedRoot, reviewed.Commits[0].Id, token);
        if (now.Branch != reviewed.Branch || !now.Commits.Select(commit => commit.Id).SequenceEqual(reviewed.Commits.Select(commit => commit.Id)))
            throw new RefusedException("The branch has moved since you reviewed the commits. Nothing was changed.");
        var plan = EditRules.Plan(now, steps);
        var changed = EditRules.Changed(plan);
        var seen = reviewed.Commits.ToDictionary(commit => commit.Id, commit => commit.Pushed, StringComparer.Ordinal);
        if (changed.Any(commit => commit.Pushed != false && commit.Pushed != seen[commit.Id]))
            throw new RefusedException("Commits were pushed since you reviewed them. Review them again.");
        if (changed.Any(commit => commit.Pushed != false) && !confirmed)
            throw new RefusedException("A remote may have commits that would change. Confirm that first.");
        if ((await ForecastAsync(trustedRoot, now, steps, token)).Blocked is { } impossible) throw new RefusedException(impossible);
        await RequireMovableAsync(trustedRoot, now.Head, now.Base?.Id ?? now.Commits[0].Id, token);

        var todo = new StringBuilder();
        var expected = new List<ExpectedCommit>();
        foreach (var planned in plan)
        {
            var message = planned.Message;
            if (message != planned.Sources[0].Message) message = await HookedAsync(trustedRoot, message, token);
            todo.Append("pick ").Append(planned.Sources[0].Id).Append('\n');
            foreach (var source in planned.Sources.Skip(1)) todo.Append("fixup ").Append(source.Id).Append('\n');
            if (planned.NewMessage) todo.Append("fixup -C ").Append(await HoldAsync(trustedRoot, message, token)).Append('\n');
            expected.Add(new(planned.Sources[0].Id, message));
        }

        var head = now.Head;
        var kept = await KeepAsync(trustedRoot, head, RecoveryKind.Rebase, token);
        var none = CancellationToken.None;
        GitException? failure = null;
        try
        {
            // No token from here: stopping it part way would leave the files half changed.
            await RunAsync(trustedRoot, [], none, null, ["-c", "sequence.editor=" + PlanEditor, .. EditSettings, "rebase", "--interactive", "--quiet",
                "--empty=keep", now.Base?.Id ?? "--root"], (PlanVariable, todo.ToString()));
        }
        catch (GitException ex)
        {
            failure = ex;
        }
        return await Task.Run(() => EditedAsync(trustedRoot,
            new(now.Branch, head, now.Base?.Id ?? "", kept, expected), now.Commits[^1].Tree, failure));
    }

    // What the user's commit-msg hook makes of a message that was written here. Git does not run that hook on the
    // messages of combined commits, and asking before anything is changed leaves nothing to clean up.
    private async Task<string> HookedAsync(Repository repository, string message, CancellationToken token)
    {
        // Only the user can read it, and it is gone right after.
        var folder = Directory.CreateTempSubdirectory("repolark-message-");
        try
        {
            var file = Path.Combine(folder.FullName, "COMMIT_EDITMSG");
            await File.WriteAllTextAsync(file, message + "\n", token);
            try
            {
                await RunAsync(repository, [], token, "hook", "run", "--ignore-missing", "commit-msg", "--", file);
            }
            catch (GitException ex) when (ex.Detail.Contains("'hook' is not a git command", StringComparison.Ordinal))
            {
                // Before Git 2.36.
                if (await LineAsync(repository, token, "rev-parse", "--git-path", "hooks/commit-msg") is { } hook
                    && File.Exists(Path.GetFullPath(hook, Root(repository))))
                    throw new RefusedException("This repository checks messages with a commit-msg hook, which needs Git 2.36 or newer here. Nothing was changed.");
            }
            catch (GitException ex)
            {
                throw new MessageRefusedException(ex.Detail) { ExitCode = ex.ExitCode };
            }
            message = EditRules.Clean(await File.ReadAllTextAsync(file, token));
            return message.Length > 0 ? message : throw new RefusedException("The commit-msg hook left a message empty. Nothing was changed.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // A commit without changes that only holds a message. Git deletes it some weeks later, as nothing names it.
    private async Task<string> HoldAsync(Repository repository, string message, CancellationToken token)
    {
        using var made = new MemoryStream();
        await RunAsync(repository, Encoding.UTF8.GetBytes(NewMessage + message + "\n"), token, made,
            ["-c", "i18n.commitEncoding=UTF-8", "commit-tree", "HEAD^{tree}", "-p", "HEAD"]);
        var id = Encoding.ASCII.GetString(made.ToArray()).Trim();
        return IsCommitId(id) ? id : throw new InvalidDataException();
    }

    // Reads what there is now, whatever Git said.
    private async Task<EditResult> EditedAsync(Repository repository, StoppedEdit edit, string tree, GitException? failure)
    {
        var none = CancellationToken.None;
        var detail = failure?.Detail ?? "";
        try
        {
            var reader = new GitReader(Executable);
            var root = Root(repository);
            if ((await reader.OperationAsync(root, none)).Operation == GitOperation.Rebase)
            {
                if ((await reader.StagesAsync(root, none, "-u")).Count > 0) return new(EditEnd.Conflicts, edit.Kept) { Detail = detail };
                // A hook or something else got in the way. All was clean before, so going back loses nothing.
                await RunAsync(repository, [], none, "-c", "submodule.recurse=false", "rebase", "--abort");
            }
            if (await LineAsync(repository, none, "rev-parse", "--quiet", "--verify", "HEAD") == edit.Before
                && await LineAsync(repository, none, "symbolic-ref", "--quiet", "HEAD") == edit.Branch && !await DirtyAsync(repository, none))
            {
                await ForgetKeptAsync(repository, edit.Kept);
                ExceptionDispatchInfo.Throw(failure ?? new GitException("Git left the commits as they were.", ""));
            }
        }
        catch (Exception ex) when (ex != failure && ex is IOException or Win32Exception or UnauthorizedAccessException or InvalidDataException)
        {
            throw new EditUnknownException(edit.Kept, $"{detail}\n{(ex as GitException)?.Detail}".Trim());
        }
        var result = await CheckAsync(repository, edit, tree, none);
        return detail.Length == 0 ? result : result with { Detail = detail };
    }

    // The branch still has the commit, so nothing needs to keep it.
    private async Task ForgetKeptAsync(Repository repository, RecoveryRef kept)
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

    public Task<EditResult> CheckAsync(Repository trustedRoot, StoppedEdit edit, CancellationToken token) =>
        CheckAsync(trustedRoot, edit, null, token);

    // Tree is what the last commit has to hold. After conflicts nobody can say.
    private async Task<EditResult> CheckAsync(Repository repository, StoppedEdit edit, string? tree, CancellationToken token)
    {
        try
        {
            var reader = new GitReader(Executable);
            var root = Root(repository);
            var head = await LineAsync(repository, token, "rev-parse", "--quiet", "--verify", "HEAD") ?? throw new InvalidDataException();
            if (head == edit.Before || await LineAsync(repository, token, "symbolic-ref", "--quiet", "HEAD") != edit.Branch)
                throw new EditUnknownException(edit.Kept, "");
            // Every commit on the way, whatever was planned. More than expected is enough to know that it differs.
            var made = Encoding.ASCII.GetString(await OutputAsync(repository, token, ["rev-list", "--reverse", "--topo-order", head,
                    .. edit.Onto.Length == 0 ? [] : new[] { "^" + edit.Onto }, "--"]))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();
            var expected = edit.Expected;
            var known = await reader.DescribedAsync(root, made.Take(expected.Count).Concat(expected.Select(commit => commit.Source))
                .Append(head).Distinct().ToArray(), token);

            var differs = new List<string>();
            if (made.Length != expected.Count)
                differs.Add($"There {(made.Length == 1 ? "is 1 commit" : $"are {made.Length:N0} commits")} instead of {expected.Count:N0}.");
            else
            {
                if (made.Where((id, i) => !known[id].Parents.SequenceEqual(i > 0 ? [made[i - 1]] : edit.Onto.Length == 0 ? [] : [edit.Onto])).Any())
                    differs.Add("The commits do not follow each other as planned.");
                if (made.Where((id, i) => known[id].Identity != known[expected[i].Source].Identity).Any())
                    differs.Add("A commit has another author than planned.");
                if (made.Where((id, i) => EditRules.Clean(known[id].Message) != EditRules.Clean(expected[i].Message)).ToArray() is [var first, ..] others)
                    differs.Add($"{(others.Length == 1 ? $"{first[..8]} has" : $"{others.Length:N0} commits have")} another message than planned, as when a hook changes it.");
            }
            if (tree != null && known[head].Tree != tree) differs.Add("The files are not what they were before.");

            var fresh = made.Where((id, i) => i >= expected.Count || id != expected[i].Source).FirstOrDefault();
            var clean = !await DirtyAsync(repository, token);
            if (!clean) differs.Add("Git lists changes to files.");
            return new(EditEnd.Done, edit.Kept)
            {
                Count = made.Length,
                Differs = differs.Count == 0 ? null : string.Join(' ', differs),
                Undo = clean && fresh != null ? new(edit.Branch, edit.Before, head, fresh) : null
            };
        }
        catch (Exception ex) when (ex is not EditUnknownException && ex is IOException or Win32Exception or UnauthorizedAccessException or InvalidDataException)
        {
            throw new EditUnknownException(edit.Kept, (ex as GitException)?.Detail ?? "");
        }
    }

    // Git writes down the plan, how far it is and where it started. Together with the recovery ref that says whether it
    // was RepoLark that started it.
    public async Task<StoppedEdit?> StoppedAsync(Repository trustedRoot, CancellationToken token) =>
        (await PlanAsync(trustedRoot, token))?.Edit;

    // What is done and what is left, each as a word and a commit. A line that Git will try again is only left.
    private sealed record StoppedPlan(StoppedEdit Edit, IReadOnlyList<(string Word, string Commit)> Done,
        IReadOnlyList<(string Word, string Commit)> Left, bool Again);

    private async Task<StoppedPlan?> PlanAsync(Repository repository, CancellationToken token)
    {
        var root = Root(repository);
        var reader = new GitReader(Executable);
        var (operation, paths) = await reader.OperationAsync(root, token);
        var folder = paths["rebase-merge"];
        string? Line(string name) => Path.Combine(folder, name) is var path && File.Exists(path) ? File.ReadLines(path).FirstOrDefault()?.Trim() : null;
        if (operation != GitOperation.Rebase || !File.Exists(Path.Combine(folder, "interactive"))
            || Line("orig-head") is not { } before || Line("onto") is not { } onto || !IsCommitId(before) || !IsCommitId(onto)) return null;
        var kept = (await LineAsync(repository, token, "for-each-ref", "--format=%(refname)", "--sort=-refname", "--points-at=" + before, RecoveryRefs.Folder.TrimEnd('/')))
            ?.Split('\n').Select(name => RecoveryRefs.Read(name.Trim(), before)).FirstOrDefault(found => found is { Kind: RecoveryKind.Rebase });
        if (kept == null) return null;

        if (Lines("done") is not { } done || Lines("git-rebase-todo") is not { } left) return null;
        var again = done.Count > 0 && left.Count > 0 && done[^1] == left[0];
        if (again) done.RemoveAt(done.Count - 1);
        var expected = new List<ExpectedCommit>();
        foreach (var (word, commit) in done.Concat(left))
        {
            if (word != "pick" && expected.Count == 0) return null;
            if (word == "fixup") continue;
            // Git can have deleted a message that nothing names.
            if (word != "pick" && !await HasAsync(repository, commit, token)) continue;
            var message = (await reader.DescribedAsync(root, [commit], token))[commit].Message;
            if (word == "pick") expected.Add(new(commit, message));
            else expected[^1] = expected[^1] with { Message = message.StartsWith(NewMessage, StringComparison.Ordinal) ? message[NewMessage.Length..] : message };
        }
        var branch = Line("head-name");
        return new(new(branch?.StartsWith(Heads, StringComparison.Ordinal) == true ? branch : null, before,
            File.Exists(Path.Combine(folder, "squash-onto")) ? "" : onto, kept, expected), done, left, again);

        // Null when someone put other lines in.
        List<(string Word, string Commit)>? Lines(string name)
        {
            var path = Path.Combine(folder, name);
            if (!File.Exists(path)) return [];
            var lines = new List<(string, string)>();
            foreach (var line in File.ReadLines(path).Where(line => line.Length > 0 && line[0] != '#'))
            {
                var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var word = words is ["fixup", "-C", ..] ? "fixup -C" : words[0];
                var commit = words.ElementAtOrDefault(word == "fixup -C" ? 2 : 1);
                if (word is not ("pick" or "fixup" or "fixup -C") || commit == null || !IsCommitId(commit)) return null;
                lines.Add((word, commit));
            }
            return lines;
        }
    }

    private async Task<bool> HasAsync(Repository repository, string commit, CancellationToken token) =>
        await LineAsync(repository, token, "rev-parse", "--quiet", "--verify", commit + "^{commit}") == commit;

    // Goes on after conflicts were resolved. Returns false when a later commit conflicts too.
    private async Task<bool> ContinueEditAsync(Repository repository, StoppedPlan plan, CancellationToken token)
    {
        // Older Git tries again what a hook refused. Newer Git takes it as done, which is well for changes, as they are still
        // staged. A message would be left out without a word: it brings no changes, so no conflict can have stopped it.
        if (plan.Again || plan.Done.LastOrDefault().Word == "fixup -C")
            throw new RefusedException("Something other than a conflict stopped Git, as when a hook refuses a commit, and it cannot go on from there by itself. "
                + $"Abort to go back to {plan.Edit.Before[..8]}, or finish the rebase in a terminal.");
        foreach (var (_, commit) in plan.Left.Where(line => line.Word == "fixup -C"))
            if (!await HasAsync(repository, commit, token))
                throw new RefusedException($"Git no longer has the messages you wrote for this, so it cannot go on. Abort to go back to {plan.Edit.Before[..8]}, then start again.");
        if (plan.Done.LastOrDefault() is ("pick", var picked))
        {
            // Git would clean the message as if it had been typed, and leave out a commit that resolved to nothing.
            var made = int.Parse(await LineAsync(repository, token, ["rev-list", "--count", "HEAD",
                .. plan.Edit.Onto.Length == 0 ? [] : new[] { "^" + plan.Edit.Onto }, "--"]) ?? "0", System.Globalization.CultureInfo.InvariantCulture);
            // Unless it was committed by hand.
            if (made < plan.Done.Count(line => line.Word == "pick"))
                await RunAsync(repository, [], token, "commit", "--quiet", "--allow-empty", "--allow-empty-message", "--cleanup=verbatim", "-C", picked);
        }
        try
        {
            await RunAsync(repository, [], token, [.. EditSettings, "rebase", "--continue"]);
        }
        catch (GitException)
        {
            if (await new GitReader(Executable).ConflictsAsync(repository, CancellationToken.None) is { Unresolved: > 0 }) return false;
            throw;
        }
        return true;
    }

    public async Task UndoEditAsync(Repository trustedRoot, EditUndo undo, CancellationToken token)
    {
        await RequireNothingStoppedAsync(trustedRoot, token);
        if (await LineAsync(trustedRoot, token, "symbolic-ref", "--quiet", "HEAD") != undo.Branch
            || await LineAsync(trustedRoot, token, "rev-parse", "--quiet", "--verify", "HEAD") != undo.After)
            throw new UndoRefusedException("The branch has moved since the commits were edited, so it was left as it is.");
        if (await RemotesWithAsync(trustedRoot, undo.First, token) != "")
            throw new UndoRefusedException("The new commits have already been pushed, so the branch was left as it is.");
        await UndoResetAsync(trustedRoot, new(ResetMode.Hard, undo.Branch, undo.Before, undo.After, ""), token);
    }
}
