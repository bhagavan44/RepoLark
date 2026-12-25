using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// Reordering and combining commits with Git itself.
public sealed class GitEditTests : IDisposable
{
    private readonly RepositoryFixture _repo = new();
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private Repository Root => new(_repo.Root);

    public void Dispose() => _repo.Dispose();

    // Base, then One to Four: each adds a file of its own, and Two and Three change the same line of same.txt.
    private void Prepare(string format = "sha1")
    {
        _repo.Run("init", "--initial-branch=main", "--object-format=" + format, "--template=");
        foreach (var (key, value) in new[] { ("commit.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks"),
                     ("user.name", "Committer"), ("user.email", "committer@example.invalid") })
            _repo.Run("config", key, value);
        Commit("Base", ("base.txt", "base\n"), ("same.txt", "0\n"), (".gitignore", "*.log\n"));
        Commit("One", ("one.txt", "1\n"));
        Commit("Two", ("two.txt", "2\n"), ("same.txt", "2\n"));
        Commit("Three", ("three.txt", "3\n"), ("same.txt", "3\n"));
        Commit("Four", ("four.txt", "4\n"));
    }

    private string At(string path) => Path.Combine(_repo.Root, path);

    private void Commit(string subject, params (string Path, string Text)[] files)
    {
        foreach (var (path, text) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
            File.WriteAllText(At(path), text);
            _repo.Run("add", "--force", "--", path);
        }
        _repo.Run("-c", $"author.name={subject} author", "commit", "--quiet", "--allow-empty", "-m", $"{subject}\n\n- # body of {subject}");
        // The fixture sets the author in the environment, so it is changed here.
        _repo.Run("commit", "--quiet", "--amend", "--allow-empty", "--no-edit", $"--author={subject} author <{subject.ToLowerInvariant().Replace(' ', '.')}@example.invalid>");
    }

    private string Id(string revision) => _repo.Run("rev-parse", revision);
    private string Head => Id("HEAD");
    private string Tree(string revision = "HEAD") => Id(revision + "^{tree}");
    private string Kept => _repo.Run("for-each-ref", "--format=%(objectname)", "refs/repolark");
    private string[] Subjects(string range = "HEAD") => _repo.Run("log", "--reverse", "--format=%s", range).Split('\n');
    private string Body(string revision) => _repo.Run("log", "-1", "--format=%B", revision);

    private string Files() => string.Join('\n', new DirectoryInfo(_repo.Root).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
        .Select(file => (Name: Path.GetRelativePath(_repo.Root, file.FullName).Replace('\\', '/'), File: file))
        .Where(file => !file.Name.StartsWith(".git/", StringComparison.Ordinal)).OrderBy(file => file.Name, StringComparer.Ordinal)
        .Select(file => $"{file.Name} {Convert.ToHexString(File.ReadAllBytes(file.File.FullName))} {(OperatingSystem.IsWindows() ? "" : file.File.UnixFileMode)}"));

    // Refs, HEAD, index, status and every file.
    private string Snapshot() => string.Join('\n', _repo.Run("for-each-ref"), _repo.Run("rev-parse", "--symbolic-full-name", "HEAD"), Head,
        _repo.Run("ls-files", "--stage"), _repo.Run("status", "--porcelain=v2", "--branch", "--untracked-files=all", "--ignored"), Files());

    private bool Marker(string name) => Path.Exists(At(".git/" + name));

    private void Hook(string name, string script)
    {
        Directory.CreateDirectory(At(".git/hooks"));
        File.WriteAllText(At(".git/hooks/" + name), "#!/bin/sh\n" + script + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(At(".git/hooks/" + name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private Task<EditRange> RangeAsync(string first) => Writer.ReadRangeAsync(Root, Id(first), Token);

    // "One +Two Three" by subject, the oldest first. Messages go by the subject of the pick.
    private static EditStep[] Steps(EditRange range, string plan, params (string Subject, string Message)[] messages) => plan.Split(' ').Select(word =>
    {
        var subject = word.TrimStart('+');
        return new EditStep(range.Commits.Single(commit => commit.Commit.Subject == subject).Id, word[0] == '+' ? EditAction.Squash : EditAction.Pick,
            messages.Where(message => message.Subject == subject).Select(message => message.Message).FirstOrDefault());
    }).ToArray();

    private async Task<EditResult> EditAsync(string first, string plan, params (string, string)[] messages)
    {
        var range = await RangeAsync(first);
        return await Writer.EditAsync(Root, new(range, Steps(range, plan, messages), false), Token);
    }

    private async Task<string> RefusedAsync(string first) => (await Assert.ThrowsAnyAsync<RefusedException>(() => RangeAsync(first))).Message;

    [Theory]
    [InlineData("sha1", false)]
    [InlineData("sha256", true)]
    public async Task CommitsAreReorderedAndCombinedAndUndoGoesBack(string format, bool detached)
    {
        Prepare(format);
        if (detached) _repo.Run("switch", "--quiet", "--detach");
        _repo.Run("branch", "stays", "HEAD~1");
        _repo.Run("tag", "-a", "v1", "-m", "tag", "HEAD~3");
        File.WriteAllText(At("notes.txt"), "untracked\n");
        File.WriteAllText(At("build.log"), "ignored\n");
        // Settings that would change the plan or open something.
        foreach (var (key, value) in new[] { ("rebase.autoSquash", "true"), ("rebase.updateRefs", "true"), ("rebase.autoStash", "true"),
                     ("rebase.rebaseMerges", "true"), ("rebase.abbreviateCommands", "true"), ("rebase.instructionFormat", "%an %s"), ("core.commentChar", "p"),
                     ("commit.cleanup", "strip"), ("rebase.missingCommitsCheck", "error"), ("core.editor", "false"), ("sequence.editor", "false") })
            _repo.Run("config", key, value);
        var (old, tree, before) = (Head, Tree(), Snapshot());
        var untouched = Id("HEAD~3");

        var range = await RangeAsync("HEAD~3");
        Assert.Equal(["One", "Two", "Three", "Four"], range.Commits.Select(commit => commit.Commit.Subject));
        Assert.Equal((detached ? null : "refs/heads/main", "Base", old), (range.Branch, range.Base!.Subject, range.Head));
        Assert.Equal([("stays", false, Id("HEAD~1")), ("v1", true, untouched)], range.Refs.Select(found => (found.Name, found.IsTag, found.Commit)).Where(found => found.Name != "main"));
        Assert.All(range.Commits, commit => Assert.Equal((false, false), (commit.Pushed, commit.Signed)));
        var steps = Steps(range, "One Four Two +Three", ("Two", "Both"));
        Assert.Equal((true, false, null, null), await Writer.ForecastAsync(Root, range, steps, Token) is var forecast
            ? (forecast.Known, forecast.FilesDiffer, forecast.Conflict, forecast.Blocked) : default);
        Assert.Equal(before, Snapshot());

        var result = await Writer.EditAsync(Root, new(range, steps, false), Token);
        Assert.Equal((EditEnd.Done, 3, null), (result.End, result.Count, result.Differs));
        Assert.Equal(["Base", "One", "Four", "Both"], Subjects());
        Assert.Equal((tree, untouched), (Tree(), Id("HEAD~2")));
        Assert.Equal("Four\n\n- # body of Four", Body("HEAD~1"));
        Assert.Equal("Four author <four@example.invalid>|Two author <two@example.invalid>", string.Join('|', _repo.Run("log", "--reverse", "-2", "--format=%an <%ae>").Split('\n')));
        Assert.Equal(_repo.Run("log", "-1", "--format=%ad", old), _repo.Run("log", "-1", "--format=%ad", "HEAD~1"));
        Assert.Equal((old, result.Kept.Commit, RecoveryKind.Rebase), (Kept, old, result.Kept.Kind));
        Assert.Equal(untouched, Id("v1^{commit}"));
        Assert.Equal(Id(old + "~1"), Id("stays"));
        Assert.Equal(detached ? "HEAD" : "refs/heads/main", _repo.Run("rev-parse", "--symbolic-full-name", "HEAD"));
        Assert.Equal("untracked\n", File.ReadAllText(At("notes.txt")));

        await Writer.UndoEditAsync(Root, result.Undo!, Token);
        _repo.Run("update-ref", "-d", result.Kept.Name);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task MessagesReachGitAsTheyWereTyped()
    {
        Prepare();
        // No part of it may be run, cut or read as one of Git's own words.
        const string first = "amend! \"q\" 'q' $(touch pwned) `touch pwned` $HOME \\n %s 日本 é\n\n# not a comment\npick 1234\n\n\n-- end; touch pwned";
        const string second = "  indented $'x'";
        var tree = Tree();
        var result = await EditAsync("HEAD~3", "One Two +Three Four", ("Two", first), ("Four", second));
        Assert.Null(result.Differs);
        Assert.Equal((first, second), (Body("HEAD~1"), _repo.Run("log", "-1", "--format=x%B")[1..]));
        Assert.Equal((tree, false), (Tree(), File.Exists(At("pwned"))));
        Assert.Equal("One", _repo.Run("log", "-1", "--format=%s", "HEAD~2"));
        Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "repolark-message-*"));
    }

    [Fact]
    public async Task AFolderWithEveryKindOfCharacterInItsNameWorks()
    {
        Prepare();
        var parent = Directory.CreateTempSubdirectory("RepoLark-");
        try
        {
            var folder = Path.Combine(parent.FullName, OperatingSystem.IsWindows() ? "a b 'c' $HOME `d` é日本" : "a b 'c' \"q\" $HOME `d` $(touch pwned) é日本");
            _repo.Run("clone", "--quiet", ".", folder);
            string InClone(params string[] arguments) => _repo.Run(["-C", folder, .. arguments]);
            InClone("config", "user.name", "Committer");
            InClone("config", "user.email", "committer@example.invalid");
            InClone("remote", "remove", "origin");
            var tree = InClone("rev-parse", "HEAD^{tree}");
            var root = new Repository(folder);
            var range = await Writer.ReadRangeAsync(root, InClone("rev-parse", "HEAD~1"), Token);
            var result = await Writer.EditAsync(root, new(range, Steps(range, "Four Three", ("Four", "Moved")), false), Token);
            Assert.Equal((EditEnd.Done, null), (result.End, result.Differs));
            Assert.Equal(("Three\nMoved", tree), (InClone("log", "-2", "--format=%s"), InClone("rev-parse", "HEAD^{tree}")));
        }
        finally
        {
            foreach (var file in parent.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
            parent.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task TheFirstCommitOfTheRepositoryCanBeEditedToo()
    {
        Prepare();
        var tree = Tree();
        var result = await EditAsync("HEAD~4", "One Base +Four Two Three", ("Base", "Start"));
        Assert.Null(result.Differs);
        Assert.Equal((5 - 1, tree, ""), (result.Count, Tree(), _repo.Run("log", "-1", "--format=%P", "HEAD~3")));
        Assert.Equal(["One", "Start", "Two", "Three"], Subjects());

        // Two changes a file that only comes with Base, and Git would leave an empty commit below it.
        var range = await RangeAsync("HEAD~3");
        var before = Snapshot();
        var steps = Steps(range, "Two One Start Three");
        Assert.Contains("cannot be the first commit of the repository", (await Writer.ForecastAsync(Root, range, steps, Token)).Blocked);
        await Assert.ThrowsAsync<RefusedException>(() => Writer.EditAsync(Root, new(range, steps, false), Token));
        Assert.Equal(before, Snapshot());
    }

    [Theory]
    [InlineData("staged")]
    [InlineData("unstaged")]
    [InlineData("announced")]
    [InlineData("hidden")]
    [InlineData("in the way")]
    public async Task ADirtyRepositoryIsRefusedWithoutTouchingIt(string what)
    {
        Prepare();
        if (what == "in the way")
        {
            Commit("Adds", ("old.log", "old\n"));
            _repo.Run("rm", "--quiet", "old.log");
            _repo.Run("commit", "--quiet", "-m", "Removes");
        }
        var range = await RangeAsync("HEAD~1");
        var steps = range.Commits.Reverse().Select(commit => new EditStep(commit.Id, EditAction.Pick)).ToArray();
        switch (what)
        {
            case "staged": File.WriteAllText(At("one.txt"), "x\n"); _repo.Run("add", "one.txt"); break;
            case "unstaged": File.WriteAllText(At("one.txt"), "x\n"); break;
            case "announced": File.WriteAllText(At("new.txt"), "x\n"); _repo.Run("add", "--intent-to-add", "new.txt"); break;
            case "hidden": _repo.Run("update-index", "--assume-unchanged", "one.txt"); break;
            default: File.WriteAllText(At("old.log"), "mine\n"); break;
        }
        var before = Snapshot();
        var reason = await RefusedAsync("HEAD~1");
        Assert.Contains(what switch { "hidden" => "not to look at", "in the way" => "old.log", _ => "Commit, stash or discard your changes first." }, reason);
        Assert.Equal(reason, (await Assert.ThrowsAnyAsync<RefusedException>(() => Writer.EditAsync(Root, new(range, steps, false), Token))).Message);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task HistoriesThatAreNotAStraightLineAreRefused()
    {
        Prepare();
        _repo.Run("switch", "--quiet", "-c", "side", "HEAD~2");
        Commit("Side", ("side.txt", "s\n"));
        Assert.Contains("not part of the branch", await RefusedAsync("main"));
        _repo.Run("switch", "--quiet", "main");
        _repo.Run("merge", "--quiet", "--no-ff", "-m", "Merged", "side");
        Assert.Contains("is a merge", await RefusedAsync("HEAD"));
        Assert.Contains("is a merge", await RefusedAsync("HEAD~2"));
        Assert.Contains("is a merge", await RefusedAsync("side"));
        Commit("After", ("after.txt", "a\n"));
        Assert.Single((await RangeAsync("HEAD")).Commits);
    }

    [Fact]
    public async Task TooManyCommitsShallowClonesAndReplacedCommitsAreRefused()
    {
        Prepare();
        for (var i = 0; i < EditRange.Limit; i++) _repo.Run("commit", "--quiet", "--allow-empty", "-m", $"C{i}");
        Assert.Contains("more than 100 commits", await RefusedAsync("HEAD~100"));
        Assert.Equal(EditRange.Limit, (await RangeAsync("HEAD~99")).Commits.Count);
        _repo.Run("replace", "--graft", "HEAD~2", "HEAD~5");
        Assert.Contains("real parents", await RefusedAsync("HEAD~2"));
        _repo.Run("replace", "-d", Id("HEAD~2"));
        File.WriteAllText(At(".git/shallow"), Id("HEAD~2") + "\n");
        Assert.Contains("real parents", await RefusedAsync("HEAD~2"));
        Assert.Equal(2, (await RangeAsync("HEAD~1")).Commits.Count);
    }

    [Fact]
    public async Task WhatStandsStillInTheWayOfGitIsNamed()
    {
        Prepare();
        _repo.Run("bisect", "start");
        Assert.Equal("Finish the bisect first.", await RefusedAsync("HEAD~1"));
        _repo.Run("bisect", "reset");
        _repo.Run("switch", "--quiet", "-c", "side", "HEAD~2");
        Commit("Side", ("same.txt", "side\n"));
        _repo.RunExpecting(1, "merge", "main");
        Assert.Equal("Finish or abort the merge first.", await RefusedAsync("HEAD"));
    }

    [Fact]
    public async Task CommitsOnARemoteNeedTheirOwnConfirmation()
    {
        Prepare();
        _repo.Run("update-ref", "refs/remotes/origin/main", "HEAD~1");
        var range = await RangeAsync("HEAD~3");
        Assert.Equal([true, true, true, false], range.Commits.Select(commit => commit.Pushed));
        var steps = Steps(range, "One Two Three Four", ("Three", "Three again"));
        var before = Snapshot();
        Assert.Contains("Confirm that first.", (await Assert.ThrowsAsync<RefusedException>(() => Writer.EditAsync(Root, new(range, steps, false), Token))).Message);
        Assert.Equal(before, Snapshot());
        // Only the last one changes, and no remote has it.
        Assert.Null((await Writer.EditAsync(Root, new(range, Steps(range, "One Two Three Four", ("Four", "Four again")), false), Token)).Differs);

        range = await RangeAsync("HEAD~3");
        steps = Steps(range, "One +Two Three", ("One", "Both")).Append(new(range.Head, EditAction.Pick)).ToArray();
        _repo.Run("update-ref", "refs/remotes/origin/other", "HEAD");
        Assert.Contains("pushed since", (await Assert.ThrowsAsync<RefusedException>(() => Writer.EditAsync(Root, new(range, steps, true), Token))).Message);
        range = await RangeAsync("HEAD~3");
        var result = await Writer.EditAsync(Root, new(range, steps, true), Token);
        Assert.Null(result.Differs);
        // Nothing went to the remote, and once the new commits are there, going back is refused.
        Assert.Equal(range.Head, Id("refs/remotes/origin/other"));
        _repo.Run("update-ref", "refs/remotes/origin/main", "HEAD~1");
        Assert.Contains("already been pushed", (await Assert.ThrowsAsync<UndoRefusedException>(() => Writer.UndoEditAsync(Root, result.Undo!, Token))).Message);
    }

    [Fact]
    public async Task ABranchThatMovedOrAPlanThatIsNotCompleteChangesNothing()
    {
        Prepare();
        var range = await RangeAsync("HEAD~3");
        var before = Snapshot();
        foreach (var plan in new[] { "One Two Three", "+One Two Three Four", "One Two Three Four", "One One Two Three Four" })
            await Assert.ThrowsAsync<RefusedException>(() => Writer.EditAsync(Root, new(range, Steps(range, plan), true), Token));
        Assert.Equal(before, Snapshot());
        Commit("Five", ("five.txt", "5\n"));
        before = Snapshot();
        Assert.Contains("has moved", (await Assert.ThrowsAsync<RefusedException>(() =>
            Writer.EditAsync(Root, new(range, Steps(range, "Two One Three Four"), true), Token))).Message);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task ACommitThatWouldVanishIsBlocked()
    {
        Prepare();
        Commit("Add", ("x.txt", "x\n"));
        _repo.Run("rm", "--quiet", "x.txt");
        _repo.Run("commit", "--quiet", "-m", "Remove");
        var range = await RangeAsync("HEAD~1");
        var before = Snapshot();
        var steps = Steps(range, "Add +Remove");
        Assert.Contains("Nothing would be left of", (await Writer.ForecastAsync(Root, range, steps, Token)).Blocked);
        Assert.Contains("Nothing would be left of", (await Assert.ThrowsAsync<RefusedException>(() => Writer.EditAsync(Root, new(range, steps, false), Token))).Message);
        Assert.Equal(before, Snapshot());
        // One that was empty before stays, wherever it goes.
        _repo.Run("commit", "--quiet", "--allow-empty", "-m", "Empty");
        var result = await EditAsync("HEAD~2", "Empty Add Remove");
        Assert.Equal((null, 3), (result.Differs, result.Count));
    }

    [Theory]
    [InlineData("pre-rebase", "echo not here >&2; exit 1")]
    [InlineData("commit-msg", "echo not here >&2; exit 1")]
    [InlineData("prepare-commit-msg", "echo not here >&2; exit 1")]
    [InlineData("reference-transaction", "grep -q refs/heads/main && { echo not here >&2; exit 1; }; exit 0")]
    public async Task ARefusingHookIsReportedAndEverythingIsPutBack(string hook, string script)
    {
        Prepare();
        Hook(hook, script);
        var before = Snapshot();
        var failure = await Assert.ThrowsAnyAsync<GitException>(() => EditAsync("HEAD~3", "One Two +Three Four", ("Two", "Both")));
        Assert.IsNotType<EditUnknownException>(failure);
        Assert.Contains("not here", failure.Detail);
        Assert.Equal((before, false), (Snapshot(), Marker("rebase-merge")));
    }

    [Fact]
    public async Task HooksRunAndWhatTheyChangeIsSaid()
    {
        Prepare();
        Hook("commit-msg", "printf '\\nChange-Id: 1\\n' >> \"$1\"");
        Hook("post-rewrite", "cat >> .git/rewritten");
        var two = Id("HEAD~2");
        var result = await EditAsync("HEAD~3", "One Two +Three Four", ("Two", "Both"));
        // The hook's message is the one that is expected.
        Assert.Equal((null, "Both\n\nChange-Id: 1"), (result.Differs, Body("HEAD~1")));
        Assert.Contains($"{two} {Id("HEAD~1")}", File.ReadAllText(At(".git/rewritten")));

        File.Delete(At(".git/hooks/commit-msg"));
        Hook("prepare-commit-msg", "echo changed > \"$1\"");
        result = await EditAsync("HEAD~1", "Four Both");
        Assert.Contains("another message than planned", result.Differs);
        Assert.NotNull(result.Undo);
    }

    [Fact]
    public async Task ACommitThatCannotBeKeptStopsTheEdit()
    {
        Prepare();
        // A file where the folder of recovery refs has to be.
        Directory.CreateDirectory(At(".git/refs/repolark"));
        File.WriteAllText(At(".git/refs/repolark/recovery"), Head + "\n");
        var before = Snapshot();
        await Assert.ThrowsAsync<RecoveryException>(() => EditAsync("HEAD~1", "Four Three"));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task SigningIsAnnouncedAsGitIsSetUp()
    {
        Prepare();
        _repo.Run("config", "commit.gpgSign", "true");
        Assert.True((await RangeAsync("HEAD")).Signs);
        // A program that signs whatever it is given.
        if (!OperatingSystem.IsWindows())
        {
            File.WriteAllText(At(".git/sign"), "#!/bin/sh\ncat >/dev/null\nprintf '\\n[GNUPG:] SIG_CREATED ' >&2\nprintf -- '-----BEGIN PGP SIGNATURE-----\\nx\\n-----END PGP SIGNATURE-----\\n'\n");
            File.SetUnixFileMode(At(".git/sign"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            _repo.Run("config", "gpg.program", At(".git/sign"));
            Assert.Null((await EditAsync("HEAD~1", "Four Three")).Differs);
            Assert.All((await RangeAsync("HEAD~1")).Commits, commit => Assert.True(commit.Signed));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AConflictIsForeseenAndAbortingRestoresTheSnapshot(bool detached)
    {
        Prepare();
        if (detached) _repo.Run("switch", "--quiet", "--detach");
        File.WriteAllText(At("notes.txt"), "untracked\n");
        File.WriteAllText(At("build.log"), "ignored\n");
        var (before, old, three) = (Snapshot(), Head, Id("HEAD~1"));
        var range = await RangeAsync("HEAD~3");
        var steps = Steps(range, "One Three Two +Four", ("Two", "New"));
        var forecast = await Writer.ForecastAsync(Root, range, steps, Token);
        Assert.Equal((three, null), (forecast.Conflict!.Id, forecast.Blocked));
        Assert.Equal(["same.txt"], forecast.Files);
        Assert.Equal(EditEnd.Conflicts, (await Writer.EditAsync(Root, new(range, steps, false), Token)).End);

        // A new writer knows no more than what Git keeps, as after a restart.
        var state = await new GitReader(GitReader.Discover()!).ConflictsAsync(Root, Token);
        Assert.Equal((GitOperation.Rebase, "the earlier commits", 2, 4, 1), (state!.Operation, state.Theirs, state.Step, state.Steps, state.Unresolved));
        var stopped = await Writer.StoppedAsync(Root, Token);
        Assert.Equal((detached ? null : "refs/heads/main", old, old), (stopped!.Branch, stopped.Before, stopped.Kept.Commit));
        Assert.Equal(["One\n\n- # body of One", "Three\n\n- # body of Three", "New"], stopped.Expected.Select(commit => commit.Message));

        await Writer.ResolveAsync(Root, "same.txt", ConflictSide.Mine, false, Token);
        Assert.Equal(["same.txt"], (await Writer.PreviewAbortAsync(Root, Token)).Resolved);
        await Writer.AbortAsync(Root, Token);
        Assert.Equal((before, false), (Snapshot(), Marker("rebase-merge")));
        Assert.Null(await Writer.StoppedAsync(Root, Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConflictsAreResolvedOneByOneAndCheckedInTheEnd(bool combined)
    {
        Prepare();
        _repo.Run("config", "core.editor", "false");
        var (old, tree) = (Head, Tree());
        var plan = combined ? "One +Three Two Four" : "One Three Two Four";
        Assert.Equal(EditEnd.Conflicts, (await EditAsync("HEAD~3", plan, ("Two", "# Two again"))).End);
        File.WriteAllText(At("same.txt"), "3\n");
        await Writer.MarkResolvedAsync(Root, "same.txt", Token);
        Assert.False(await Writer.FinishAsync(Root, Token));
        var stopped = await Writer.StoppedAsync(Root, Token);
        File.WriteAllText(At("same.txt"), "3\n3\n");
        await Writer.MarkResolvedAsync(Root, "same.txt", Token);
        Assert.True(await Writer.FinishAsync(Root, Token));

        var result = await Writer.CheckAsync(Root, stopped!, Token);
        Assert.Equal((null, combined ? 3 : 4), (result.Differs, result.Count));
        Assert.Equal(combined ? ["Base", "One", "# Two again", "Four"] : ["Base", "One", "Three", "# Two again", "Four"], Subjects());
        Assert.Equal("One\n\n- # body of One", Body(combined ? "HEAD~2" : "HEAD~3"));
        Assert.NotEqual(tree, Tree());
        await Writer.UndoEditAsync(Root, result.Undo!, Token);
        Assert.Equal((old, old), (Head, Kept));
    }

    [Fact]
    public async Task ACommitThatResolvesToNothingIsKeptEmpty()
    {
        Prepare();
        await EditAsync("HEAD~1", "Four Three");
        Commit("Five", ("same.txt", "5\n"));
        Assert.Equal(EditEnd.Conflicts, (await EditAsync("HEAD~1", "Five Three")).End);
        await Writer.ResolveAsync(Root, "same.txt", ConflictSide.Theirs, false, Token);
        Assert.Equal("", _repo.Run("diff", "--cached", "--name-only"));
        var stopped = await Writer.StoppedAsync(Root, Token);
        if (!await Writer.FinishAsync(Root, Token))
        {
            await Writer.ResolveAsync(Root, "same.txt", ConflictSide.Mine, false, Token);
            Assert.True(await Writer.FinishAsync(Root, Token));
        }
        Assert.Null((await Writer.CheckAsync(Root, stopped!, Token)).Differs);
        Assert.Equal(["Base", "One", "Two", "Four", "Five", "Three"], Subjects());
    }

    [Fact]
    public async Task ACommitMadeByHandOrAHookInTheMiddleIsUnderstood()
    {
        Prepare();
        Assert.Equal(EditEnd.Conflicts, (await EditAsync("HEAD~2", "Three Two Four")).End);
        File.WriteAllText(At("same.txt"), "3\n");
        _repo.Run("add", "same.txt");
        _repo.Run("commit", "--quiet", "--no-edit");
        Assert.False(await Writer.FinishAsync(Root, Token));
        Assert.Equal(["Base", "One", "Three"], Subjects());
        File.WriteAllText(At("same.txt"), "2\n");
        _repo.Run("add", "same.txt");

        // Two is committed, and then the hook refuses Four.
        Hook("prepare-commit-msg", "grep -q Four \"$1\" && { echo not Four >&2; exit 1; }; exit 0");
        Assert.Contains("not Four", (await Assert.ThrowsAsync<GitException>(() => Writer.FinishAsync(Root, Token))).Detail);
        Assert.Equal(["Base", "One", "Three", "Two"], Subjects());
        var again = await Assert.ThrowsAnyAsync<Exception>(() => Writer.FinishAsync(Root, Token));
        if (TriesAgain) Assert.Contains("cannot go on from there", Assert.IsType<RefusedException>(again).Message);
        else Assert.Contains("not Four", Assert.IsType<GitException>(again).Detail);
        Assert.Equal(["Base", "One", "Three", "Two"], Subjects());
        await Writer.AbortAsync(Root, Token);
        Assert.Equal(("Base One Two Three Four", ""), (string.Join(' ', Subjects()), Kept));
    }

    // Whether Git put what a hook refused back on its list, as it did before it took such a stop for a conflict.
    private bool TriesAgain => File.ReadLines(At(".git/rebase-merge/git-rebase-todo")).FirstOrDefault() == File.ReadLines(At(".git/rebase-merge/done")).Last();

    // Up to the last step, which a hook refuses.
    private async Task RefuseLastAsync(string plan, string word, params (string, string)[] messages)
    {
        Prepare();
        Assert.Equal(EditEnd.Conflicts, (await EditAsync("HEAD~2", plan, messages)).End);
        File.WriteAllText(At("same.txt"), "3\n");
        _repo.Run("add", "same.txt");
        Assert.False(await Writer.FinishAsync(Root, Token));
        File.WriteAllText(At("same.txt"), "2\n");
        _repo.Run("add", "same.txt");
        Hook("prepare-commit-msg", $"grep -q {word} \"$1\" && {{ echo not {word} >&2; exit 1; }}; exit 0");
        Assert.Contains("not " + word, (await Assert.ThrowsAsync<GitException>(() => Writer.FinishAsync(Root, Token))).Detail);
        File.Delete(At(".git/hooks/prepare-commit-msg"));
    }

    [Theory]
    [InlineData("Three Two Four", "Base One Three Two Four")]
    [InlineData("Three Two +Four", "Base One Three Two")]
    public async Task ACommitThatAHookRefusedIsMadeOnceItMayBeOrLeftToTheUser(string plan, string after)
    {
        await RefuseLastAsync(plan, "Four");
        var stopped = (await Writer.StoppedAsync(Root, Token))!;
        if (TriesAgain)
        {
            await Assert.ThrowsAsync<RefusedException>(() => Writer.FinishAsync(Root, Token));
            Assert.Equal(["Base", "One", "Three", "Two"], Subjects());
            await Writer.AbortAsync(Root, Token);
            Assert.Equal(("Base One Two Three Four", ""), (string.Join(' ', Subjects()), Kept));
            return;
        }
        Assert.True(await Writer.FinishAsync(Root, Token));
        Assert.Null((await Writer.CheckAsync(Root, stopped, Token)).Differs);
        Assert.Equal((after, "4\n"), (string.Join(' ', Subjects()), File.ReadAllText(At("four.txt"))));
    }

    [Fact]
    public async Task AMessageThatAHookRefusedIsNotLeftOut()
    {
        await RefuseLastAsync("Three Two +Four", "Both", ("Two", "Both"));
        var stopped = Head;
        Assert.Contains("cannot go on from there", (await Assert.ThrowsAsync<RefusedException>(() => Writer.FinishAsync(Root, Token))).Message);
        Assert.Equal(stopped, Head);
        await Writer.AbortAsync(Root, Token);
        Assert.Equal(("Base One Two Three Four", ""), (string.Join(' ', Subjects()), Kept));
    }

    [Fact]
    public async Task AMessageThatGitDeletedIsSaidBeforeGoingOn()
    {
        Prepare();
        var before = Snapshot();
        Assert.Equal(EditEnd.Conflicts, (await EditAsync("HEAD~2", "Three Two Four", ("Four", "New"))).End);
        var id = File.ReadLines(At(".git/rebase-merge/git-rebase-todo")).Single(line => line.StartsWith("fixup -C ", StringComparison.Ordinal))[9..].Split(' ')[0];
        var file = At($".git/objects/{id[..2]}/{id[2..]}");
        File.SetAttributes(file, FileAttributes.Normal);
        File.Delete(file);
        await Writer.ResolveAsync(Root, "same.txt", ConflictSide.Mine, false, Token);
        var stopped = Head;
        Assert.Contains("no longer has the messages", (await Assert.ThrowsAsync<RefusedException>(() => Writer.FinishAsync(Root, Token))).Message);
        Assert.Equal(stopped, Head);
        await Writer.AbortAsync(Root, Token);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task ARebaseFromATerminalIsNotTakenForOne()
    {
        Prepare();
        _repo.RunExpecting(1, "-c", "sequence.editor=sed -i 1d", "rebase", "--interactive", "HEAD~3");
        Assert.Null(await Writer.StoppedAsync(Root, Token));
        await Writer.AbortAsync(Root, Token);
        Assert.Equal("Four", Subjects()[^1]);
    }

    [Fact]
    public async Task UndoIsRefusedWhenItWouldNotRestoreWhatWasThere()
    {
        Prepare();
        var result = await EditAsync("HEAD~1", "Four Three");
        File.WriteAllText(At("one.txt"), "edited\n");
        await Assert.ThrowsAsync<RefusedException>(() => Writer.UndoEditAsync(Root, result.Undo!, Token));
        _repo.Run("commit", "--quiet", "-am", "More");
        await Assert.ThrowsAsync<UndoRefusedException>(() => Writer.UndoEditAsync(Root, result.Undo!, Token));
        Assert.Equal("More", Subjects()[^1]);
    }

    [Theory]
    [InlineData("git version 2.31.9", false)]
    [InlineData("git version 2.32.0.windows.1", true)]
    [InlineData("git version 3.0", true)]
    [InlineData("something", false)]
    public void AnOldGitIsNoticed(string version, bool enough) => Assert.Equal(enough, GitReader.KnowsNewMessages(version));
}
