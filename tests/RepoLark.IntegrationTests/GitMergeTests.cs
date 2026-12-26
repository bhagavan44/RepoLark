using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// Merging a reviewed branch, finishing a merge resolved in another program, and aborting one.
public sealed class GitMergeTests : IDisposable
{
    private readonly RepositoryFixture _repo = new();
    // A new one each time, as after a restart. Nothing is remembered between calls.
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static GitReader Reader => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public GitMergeTests()
    {
        _repo.Initialize();
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks") })
            Git("config", key, value);
    }

    public void Dispose() => _repo.Dispose();

    private Repository Root => new(_repo.Root);
    private string Git(params string[] arguments) => _repo.Run(arguments);
    private string At(string path) => Path.Combine(_repo.Root, path);
    private string Id(string revision) => Git("rev-parse", revision);
    private string[] Parents => Git("rev-list", "--parents", "--max-count=1", "HEAD").Split(' ')[1..];
    private async Task<ConflictState?> State() => await Reader.ConflictsAsync(Root, Token);

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
        File.WriteAllText(At(path), text);
    }

    private void Commit(string message, params (string Path, string? Text)[] files)
    {
        foreach (var (path, text) in files)
            if (text == null) Git("rm", "--quiet", "--", path);
            else
            {
                Write(path, text);
                Git("add", "--", path);
            }
        Git("commit", "--quiet", "-m", message);
    }

    // The user is on main, which has a commit of its own unless it is to be moved forward.
    private void Clean(bool forward = false)
    {
        Commit("Base", ("kept.txt", "kept\n"), ("old.txt", "old\n"));
        Git("switch", "--quiet", "-c", "dev");
        Commit("Theirs", ("src/new.txt", "new\n"), ("old.txt", null));
        Commit("Theirs again", ("kept.txt", "changed\n"));
        Git("switch", "--quiet", "main");
        if (!forward) Commit("Mine", ("mine.txt", "mine\n"));
    }

    // Both change a line, each removes a file the other changed, and dev also adds one.
    private void Conflicted()
    {
        Commit("Base", ("both.txt", "a\nb\nc\n"), ("i-removed.txt", "x\n"), ("they-removed.txt", "y\n"), ("other.txt", "other\n"));
        Git("switch", "--quiet", "-c", "dev");
        Commit("Theirs", ("both.txt", "a\ntheirs\nc\n"), ("i-removed.txt", "x\ntheirs\n"), ("they-removed.txt", null), ("added.txt", "added\n"));
        Git("switch", "--quiet", "main");
        Commit("Mine", ("both.txt", "a\nmine\nc\n"), ("i-removed.txt", null), ("they-removed.txt", "y\nmine\n"));
    }

    private void Hook(string name, string script)
    {
        Directory.CreateDirectory(At(".git/hooks"));
        File.WriteAllText(At(".git/hooks/" + name), "#!/bin/sh\n" + script + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(At(".git/hooks/" + name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private MergeRequest Reviewed(string branch = "refs/heads/dev") => new(new(Id(branch), branch), "main", Id("HEAD"));
    private Task<MergePreview> Preview() => Writer.PreviewMergeAsync(Root, Id("HEAD"), Id("dev"), Token);
    private Task<MergeResult> Merge(MergeRequest? request = null) => Writer.MergeAsync(Root, request ?? Reviewed(), Token);

    // Everything that a refusal, an undo or an abort must leave as it was.
    private string Everything() => string.Join('\n', File.ReadAllText(At(".git/HEAD")), Git("for-each-ref"), Git("ls-files", "--stage"),
        Git("status", "--porcelain=v2", "--ignored"), string.Join('\n', Directory.GetFiles(_repo.Root, "*", SearchOption.AllDirectories)
            .Where(file => !file.StartsWith(At(".git") + Path.DirectorySeparatorChar, StringComparison.Ordinal)).Order()
            .Select(file => $"{file}: {File.ReadAllText(file)}")));

    private async Task Refused<T>(string reason, Func<Task> write) where T : Exception
    {
        var before = Everything();
        Assert.Contains(reason, (await Assert.ThrowsAsync<T>(write)).Message);
        Assert.Equal(before, Everything());
    }

    [Fact]
    public async Task ACleanMergeIsShownFirstAndHasBothParentsAndTheMergedTree()
    {
        Clean();
        var before = Everything();
        var preview = await Preview();
        Assert.Equal(before, Everything());
        Assert.False(preview.FastForward);
        Assert.Equal((Id("main"), "Mine", Id("dev"), "Theirs again"),
            (preview.Ours.Id, preview.Ours.Subject, preview.Theirs.Id, preview.Theirs.Subject));
        Assert.Equal("Base", preview.Comparison.Base!.Subject);
        Assert.Equal(["Theirs again", "Theirs"], preview.Comparison.OnlyTheirs.Select(commit => commit.Subject));
        Assert.Equal([("kept.txt", "M."), ("old.txt", "D."), ("src/new.txt", "A.")], preview.Files!.Select(file => (file.Path, file.Code)));
        Assert.Equal((3, 0), (preview.FileCount, preview.Conflicts!.Count));

        var (ours, theirs) = (Id("main"), Id("dev"));
        var expected = Git("merge-tree", "--write-tree", ours, theirs);
        var result = await Merge();
        Assert.Equal(MergeEnd.Done, result.End);
        Assert.Equal([ours, theirs], Parents);
        Assert.Equal(expected, Id("HEAD^{tree}"));
        Assert.Equal("Merge branch 'dev' into main", Git("log", "-1", "--format=%B").Trim());
        Assert.Equal("", Git("status", "--porcelain"));

        await Writer.UndoMergeAsync(Root, result.Undo!, Token);
        Assert.Equal(before, Everything());
    }

    [Fact]
    public async Task ABranchWithoutCommitsOfItsOwnMovesForwardAndCanGoBack()
    {
        Clean(forward: true);
        // The user's own preferences do not change what was reviewed.
        Git("config", "merge.ff", "false");
        Git("config", "branch.main.mergeOptions", "--squash");
        var before = Everything();
        Assert.True((await Preview()).FastForward);
        var result = await Merge();
        Assert.Equal((MergeEnd.Done, Id("dev")), (result.End, Id("HEAD")));
        await Writer.UndoMergeAsync(Root, result.Undo!, Token);
        Assert.Equal(before, Everything());
    }

    [Fact]
    public async Task MergeOptionsOfTheBranchDoNotTurnTheMergeIntoASquash()
    {
        Clean();
        Git("config", "branch.main.mergeOptions", "--squash --no-commit");
        Git("config", "merge.ff", "only");
        Git("update-ref", "refs/remotes/origin/dev", "dev");
        var tip = Id("dev");
        Assert.Equal(MergeEnd.Done, (await Merge(Reviewed("refs/remotes/origin/dev"))).End);
        Assert.Equal(tip, Parents[1]);
        Assert.Equal("Merge remote-tracking branch 'origin/dev' into main", Git("log", "-1", "--format=%s"));
    }

    [Fact]
    public async Task EitherBranchMovingOrLocalWorkStopsAReviewedMerge()
    {
        Clean();
        var request = Reviewed();
        Git("branch", "--force", "dev", "dev~1");
        await Refused<RefusedException>("dev has moved", () => Merge(request));
        request = Reviewed();
        Commit("Later", ("later.txt", "later\n"));
        await Refused<RefusedException>("main has moved", () => Merge(request));

        Write("mine.txt", "edited\n");
        await Refused<RefusedException>("Commit or discard your changes first.", () => Merge());
        Git("add", "mine.txt");
        await Refused<RefusedException>("Commit or discard your changes first.", () => Merge());
        Git("reset", "--quiet", "--hard");

        request = Reviewed();
        Git("switch", "--quiet", "-c", "elsewhere");
        await Refused<RefusedException>("main is no longer the branch you are on", () => Merge(request));
        Git("switch", "--quiet", "--detach");
        Assert.Contains("main is no longer", (await Assert.ThrowsAsync<RefusedException>(() => Merge(request))).Message);
    }

    [Theory]
    [InlineData("untracked", "src/new.txt")]
    [InlineData("ignored", "src/new.txt")]
    [InlineData("a file for a folder", "src")]
    public async Task FilesThatGitDoesNotTrackAreNamedAndNeverWrittenOver(string why, string named)
    {
        Clean();
        Write(why == "a file for a folder" ? "src" : "src/new.txt", "precious\n");
        // One that is in nobody's way is fine.
        Write("notes.txt", "notes\n");
        if (why == "ignored")
        {
            Directory.CreateDirectory(At(".git/info"));
            File.AppendAllText(At(".git/info/exclude"), "src/\n");
        }
        Assert.Equal([named], (await Preview()).InTheWay);
        await Refused<RefusedException>($"The merge would write over {named}, which Git does not track. Move it first.", () => Merge());
    }

    [Fact]
    public async Task UnrelatedAndMergedBranchesAndUnfinishedWorkAreRefused()
    {
        Conflicted();
        Git("branch", "done", "main~1");
        await Refused<RefusedException>("main already has every commit of done.", () => Merge(Reviewed("refs/heads/done")));
        var lone = Git("commit-tree", "-m", "Alone", Id("HEAD^{tree}"));
        Git("branch", "alone", lone);
        await Refused<RefusedException>("share no commit", () => Merge(Reviewed("refs/heads/alone")));
        Assert.Equal(MergeEnd.Conflicts, (await Merge()).End);
        await Refused<InterruptedException>("Finish or abort the merge first.", () => Merge());
    }

    [Fact]
    public async Task ConflictsResolvedInAnotherProgramAreFinishedAfterARestart()
    {
        Conflicted();
        var (ours, theirs) = (Id("main"), Id("dev"));
        var preview = await Preview();
        Assert.Equal(["both.txt", "i-removed.txt", "they-removed.txt"], preview.Conflicts!.Order());
        Assert.Equal([("both.txt", true), ("i-removed.txt", true), ("they-removed.txt", true), ("added.txt", false)],
            preview.Files!.Select(file => (file.Path, file.Conflict)));
        var result = await Merge();
        Assert.Equal((MergeEnd.Conflicts, null), (result.End, result.Undo));
        Assert.Equal((GitOperation.Merge, "dev", 3), ((await State())!.Operation, (await State())!.Theirs, (await State())!.Unresolved));
        await Assert.ThrowsAsync<RefusedException>(() => Writer.FinishAsync(Root, Token));

        // The user keeps one of the files and lets the other go, both outside RepoLark.
        Write("both.txt", "a\nboth\nc\n");
        Write("i-removed.txt", "kept after all\n");
        File.Delete(At("they-removed.txt"));
        var now = await State();
        Assert.Equal(0, now!.Files[0].Markers);
        Assert.Equal((true, true), (now.Files[2].TheirsDeleted, now.Files[2].Missing));
        foreach (var file in now.Files) await Writer.MarkResolvedAsync(Root, file.Path, Token);

        // One that conflicts again outside RepoLark is noticed right before the commit.
        await Writer.ReopenAsync(Root, "both.txt", Token);
        await Assert.ThrowsAsync<RefusedException>(() => Writer.FinishAsync(Root, Token));
        await Writer.MarkResolvedAsync(Root, "both.txt", Token);
        Assert.True(await Writer.FinishAsync(Root, Token));

        Assert.Equal([ours, theirs], Parents);
        Assert.Equal("Merge branch 'dev' into main", Git("log", "-1", "--format=%B").Trim());
        Assert.Equal("a\nboth\nc", Git("show", "HEAD:both.txt"));
        Assert.Equal("kept after all", Git("show", "HEAD:i-removed.txt"));
        Assert.Equal("added", Git("show", "HEAD:added.txt"));
        Assert.Equal("", Git("ls-tree", "HEAD", "they-removed.txt"));
        Assert.Equal("", Git("status", "--porcelain"));
        Assert.Null(await State());
    }

    [Theory]
    [InlineData("<<<<<<< HEAD\nmine\n")]
    [InlineData("theirs\n>>>>>>> dev\n")]
    public async Task MarkersThatRemainNeedASecondYes(string text)
    {
        Conflicted();
        await Merge();
        Write("both.txt", text);
        Assert.Equal(1, (await State())!.Files[0].Markers);
        await Refused<RefusedException>("both.txt still has conflict markers.", () => Writer.MarkResolvedAsync(Root, "both.txt", Token));
        await Writer.MarkResolvedAsync(Root, "both.txt", Token, withMarkers: true);
        Assert.True((await State())!.Files[0].Resolved);
        Assert.Equal(text.TrimEnd(), Git("show", ":both.txt"));
    }

    [Theory]
    [InlineData("pre-merge-commit")]
    [InlineData("commit-msg")]
    public async Task AHookThatRefusesLeavesAMergeToFinishOrAbort(string hook)
    {
        Clean();
        var before = Everything();
        var (ours, theirs, tree) = (Id("main"), Id("dev"), Git("merge-tree", "--write-tree", "main", "dev"));
        Hook(hook, "echo 'no merges today' >&2; exit 1");
        var result = await Merge();
        Assert.Equal(MergeEnd.Stopped, result.End);
        Assert.Contains("no merges today", result.Detail);
        Assert.Equal((GitOperation.Merge, 0), ((await State())!.Operation, (await State())!.Unresolved));
        Assert.Equal(ours, Id("HEAD"));

        // Nothing of the user's would be lost.
        Assert.True(await Writer.PreviewAbortAsync(Root, Token) is { Blocked: null, LosesNothing: true });
        await Writer.AbortAsync(Root, Token);
        Assert.Equal(before, Everything());

        Assert.Equal(MergeEnd.Stopped, (await Merge()).End);
        File.Delete(At(".git/hooks/" + hook));
        Assert.True(await Writer.FinishAsync(Root, Token));
        Assert.Equal([ours, theirs], Parents);
        Assert.Equal(tree, Id("HEAD^{tree}"));
        Assert.Equal("Merge branch 'dev' into main", Git("log", "-1", "--format=%s"));
    }

    [Fact]
    public async Task HooksRunAndOneThatChangesFilesTakesTheUndoAway()
    {
        Clean();
        Hook("post-merge", "echo hooked >> mine.txt");
        var result = await Merge();
        Assert.Equal((MergeEnd.Done, null), (result.End, result.Undo));
        Assert.Equal("mine\nhooked\n", File.ReadAllText(At("mine.txt")));
    }

    [Fact]
    public async Task UndoingAMergeIsRefusedOnceItWouldLoseSomething()
    {
        Clean();
        var undo = (await Merge()).Undo!;
        Write("old.txt", "made since\n");
        await Refused<UndoRefusedException>("old.txt is now where the undo would put a file", () => Writer.UndoMergeAsync(Root, undo, Token));
        File.Delete(At("old.txt"));
        Write("src/new.txt", "edited\n");
        await Refused<RefusedException>("Commit or discard your changes first.", () => Writer.UndoMergeAsync(Root, undo, Token));
        Git("restore", "src/new.txt");
        Git("update-ref", "refs/remotes/origin/main", "HEAD");
        await Refused<UndoRefusedException>("already been pushed", () => Writer.UndoMergeAsync(Root, undo, Token));
        Git("update-ref", "-d", "refs/remotes/origin/main");
        Commit("Later", ("later.txt", "later\n"));
        await Refused<UndoRefusedException>("The branch has moved", () => Writer.UndoMergeAsync(Root, undo, Token));
    }

    [Fact]
    public async Task AbortingRestoresACleanStartExactlyAndSaysWhatItLoses()
    {
        Conflicted();
        Write("notes.txt", "not tracked\n");
        var before = Everything();
        await Merge();
        Assert.True((await Writer.PreviewAbortAsync(Root, Token)).LosesNothing);
        Write("both.txt", "a\nhalf done\nc\n");
        await Writer.ResolveAsync(Root, "i-removed.txt", ConflictSide.Theirs, false, Token);
        var preview = await Writer.PreviewAbortAsync(Root, Token);
        Assert.Null(preview.Blocked);
        Assert.Equal(["i-removed.txt"], preview.Resolved);
        Assert.Equal(["both.txt"], preview.Edited);
        await Writer.AbortAsync(Root, Token);
        Assert.Equal(before, Everything());
        Assert.Null(await State());
    }

    [Fact]
    public async Task EditsToOtherFilesSurviveAnAbort()
    {
        Conflicted();
        await Merge();
        Write("other.txt", "edited since\n");
        await Writer.AbortAsync(Root, Token);
        Assert.Equal("edited since\n", File.ReadAllText(At("other.txt")));
        Assert.Equal(" M other.txt", Git("status", "--porcelain"));
    }

    [Theory]
    [InlineData("staged", "Aborting would lose what was staged separately in other.txt.")]
    [InlineData("staged on top", "Aborting would lose what was staged separately in added.txt.")]
    [InlineData("new", "Aborting would lose what was staged separately in fresh.txt.")]
    [InlineData("edited on top", "Aborting would lose your unstaged edits in added.txt. Keep a copy")]
    [InlineData("edited after", "Aborting would lose your unstaged edits in both.txt. Select Undo choice for it first")]
    [InlineData("in the way", "Aborting would write over they-removed.txt, which Git does not track now.")]
    public async Task AnAbortThatWouldLoseOtherWorkIsRefused(string work, string reason)
    {
        Conflicted();
        await Merge();
        if (work is "staged" or "staged on top" or "new")
        {
            var path = work == "staged" ? "other.txt" : work == "new" ? "fresh.txt" : "added.txt";
            Write(path, "work\n");
            Git("add", path);
        }
        if (work == "edited on top") Write("added.txt", "work\n");
        if (work == "edited after")
        {
            await Writer.ResolveAsync(Root, "both.txt", ConflictSide.Theirs, false, Token);
            Write("both.txt", "work\n");
        }
        if (work == "in the way")
        {
            await Writer.ResolveAsync(Root, "they-removed.txt", ConflictSide.Theirs, false, Token);
            Write("they-removed.txt", "work\n");
        }
        Assert.StartsWith(reason, (await Writer.PreviewAbortAsync(Root, Token)).Blocked);
        await Refused<RefusedException>(reason, () => Writer.AbortAsync(Root, Token));
    }

    [Fact]
    public async Task AFileRenamedHereAndChangedThereDoesNotStandInTheWayOfAnAbort()
    {
        var lines = string.Concat(Enumerable.Range(1, 30).Select(i => $"line {i}\n"));
        Commit("Base", ("name.txt", lines), ("both.txt", "a\n"));
        Git("switch", "--quiet", "-c", "dev");
        Commit("Theirs", ("name.txt", lines + "more\n"), ("both.txt", "theirs\n"));
        Git("switch", "--quiet", "main");
        Commit("Mine", ("name.txt", null), ("renamed.txt", lines), ("both.txt", "mine\n"));
        var before = Everything();
        await Merge();
        Assert.Contains("renamed.txt", Git("diff", "--cached", "--name-only", "--diff-filter=M"));
        await Writer.AbortAsync(Root, Token);
        Assert.Equal(before, Everything());
    }

    [Fact]
    public async Task ARebaseIsNotAbortedOverOtherEdits()
    {
        Conflicted();
        _repo.RunExpecting(1, "rebase", "dev");
        Write("other.txt", "work\n");
        await Refused<RefusedException>("Aborting would lose your unstaged edits in other.txt.", () => Writer.AbortAsync(Root, Token));
        Git("restore", "other.txt");
        await Writer.AbortAsync(Root, Token);
        Assert.Equal("main", Git("branch", "--show-current"));
    }

    [Fact]
    public async Task TheDefaultPullNeverMakesAMergeCommit()
    {
        Clean(forward: true);
        Git("remote", "add", "origin", At("nowhere"));
        Git("update-ref", "refs/remotes/origin/main", "dev");
        Git("branch", "--quiet", "--set-upstream-to=origin/main", "main");
        foreach (var (key, value) in new[] { ("merge.ff", "false"), ("pull.ff", "false"), ("pull.rebase", "false"),
                     ("branch.main.mergeOptions", "--no-ff") }) Git("config", key, value);
        var sync = new GitRemoteSync(GitReader.Discover()!);
        Assert.Equal(2, await sync.FastForwardAsync(Root, await sync.ReadPullStateAsync(Root, Token), true, Token));
        Assert.Equal(Id("dev"), Id("HEAD"));

        Git("reset", "--quiet", "--hard", "dev~2");
        Commit("Mine", ("mine.txt", "mine\n"));
        var before = Everything();
        Assert.Null(await sync.FastForwardAsync(Root, await sync.ReadPullStateAsync(Root, Token), true, Token));
        Assert.Equal(before, Everything());
    }

    [Fact]
    public async Task AnOlderGitDoesNotGuessAboutConflicts()
    {
        if (OperatingSystem.IsWindows()) return; // Stands in for Git with a shell script.
        Conflicted();
        var (git, old) = (GitReader.Discover()!, At(".git/old-git"));
        File.WriteAllText(old, $"#!/bin/sh\n[ \"$1\" = merge-tree ] && exit 129\nexec '{git}' \"$@\"\n");
        File.SetUnixFileMode(old, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Write("i-removed.txt", "made since\n");
        var writer = new GitWriter(old);
        var preview = await writer.PreviewMergeAsync(Root, Id("HEAD"), Id("dev"), Token);
        Assert.Null(preview.Conflicts);
        Assert.Equal(["added.txt", "both.txt", "i-removed.txt", "they-removed.txt"], preview.Files!.Select(file => file.Path));
        Assert.Equal(["i-removed.txt"], preview.InTheWay);
        File.Delete(At("i-removed.txt"));
        var before = Everything();
        Assert.Equal(MergeEnd.Conflicts, (await writer.MergeAsync(Root, Reviewed(), Token)).End);
        await writer.AbortAsync(Root, Token);
        Assert.Equal(before, Everything());
    }
}
