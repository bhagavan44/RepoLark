using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public class GitAmendTests(GitRepositoryTemplate template) : IClassFixture<GitRepositoryTemplate>
{
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static GitReader Reader => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Repository Prepare(RepositoryFixture repo, string format = "sha1", bool commit = true)
    {
        template.Initialize(repo.Root, () => CreateHistory(repo, format, commit), $"{format}/{commit}");
        return new(repo.Root);
    }

    private static void CreateHistory(RepositoryFixture repo, string format, bool commit)
    {
        repo.Run("init", "--initial-branch=main", "--object-format=" + format, "--template=");
        foreach (var (key, value) in new[] { ("user.name", "Amender"), ("user.email", "amender@example.invalid"), ("commit.gpgSign", "false"),
                     ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks") }) repo.Run("config", key, value);
        if (commit)
        {
            Commit(repo, "First", ("a.txt", "one\n"));
            Commit(repo, "Second\n\nWhy it was made.", ("a.txt", "two\n"), ("b.txt", "b\n"));
        }
    }

    private static string At(RepositoryFixture repo, string path) => Path.Combine(repo.Root, path);

    private static void Commit(RepositoryFixture repo, string message, params (string Path, string Text)[] files)
    {
        foreach (var (path, text) in files) File.WriteAllText(At(repo, path), text);
        repo.Run(["add", "--", .. files.Select(file => file.Path)]);
        repo.Run("commit", "--quiet", "-m", message);
    }

    private static void Stage(RepositoryFixture repo, string path, string text)
    {
        File.WriteAllText(At(repo, path), text);
        repo.Run("add", "--", path);
    }

    private static void Hook(RepositoryFixture repo, string name, string script) =>
        ShellScript.Write(At(repo, ".git/hooks/" + name), script);

    private static string Head(RepositoryFixture repo) => repo.Run("rev-parse", "HEAD");
    private static string Kept(RepositoryFixture repo) => repo.Run("for-each-ref", "--format=%(objectname)", "refs/repolark");

    // Refs, the index, and the files.
    private static string State(RepositoryFixture repo) => string.Join('\n', repo.Run("for-each-ref"), repo.Run("rev-parse", "--symbolic-full-name", "HEAD"),
        repo.Run("ls-files", "-s"), repo.Run("status", "--porcelain", "--untracked-files=all"), File.ReadAllText(At(repo, "a.txt")));

    private static async Task<AmendResult> AmendAsync(Repository root, string message, bool confirmed = false) =>
        await Writer.AmendAsync(root, new(await Writer.PreviewAmendAsync(root, Token), message, confirmed), Token);

    [Theory]
    [InlineData("sha1", false)]
    [InlineData("sha256", false)]
    [InlineData("sha1", true)]
    public async Task ANewMessageAloneKeepsTheTreeParentsAndAuthorAndTheOldCommit(string format, bool detached)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo, format);
        if (detached) repo.Run("switch", "--quiet", "--detach");
        var (old, tree, parent) = (Head(repo), repo.Run("rev-parse", "HEAD^{tree}"), repo.Run("rev-parse", "HEAD~1"));
        var author = repo.Run("log", "-1", "--format=%an %ae %aI");
        // What is not staged stays out of it.
        File.WriteAllText(At(repo, "a.txt"), "later\n");
        var before = State(repo);

        var preview = await Writer.PreviewAmendAsync(root, Token);
        Assert.Equal(before, State(repo));
        Assert.Equal((detached ? null : "refs/heads/main", old, "Second\n\nWhy it was made."), (preview.Branch, preview.Commit.Id, preview.Message));
        Assert.Equal([parent], preview.Commit.Parents);
        Assert.Empty(preview.Staged);
        Assert.Equal(["a.txt M.", "b.txt A."], preview.Files!.Select(file => $"{file.Path} {file.Code}"));
        Assert.False(preview.MayBeShared);

        const string message = "--reset 東京\n\n# Why, once more.\n\nChange-Id: 1";
        var result = await Writer.AmendAsync(root, new(preview, message, false), Token);
        Assert.Equal(Head(repo), result.Commit);
        Assert.NotEqual(old, result.Commit);
        Assert.Equal(message, repo.Run("log", "-1", "--format=%B"));
        Assert.Equal((tree, parent), (repo.Run("rev-parse", "HEAD^{tree}"), repo.Run("log", "-1", "--format=%P")));
        Assert.Equal(author, repo.Run("log", "-1", "--format=%an %ae %aI"));
        Assert.Equal("Amender", repo.Run("log", "-1", "--format=%cn"));
        Assert.False(result.FilesDiffer || result.ParentsDiffer || result.Interrupted);

        Assert.Equal(old, repo.Run("rev-parse", result.Kept!.Name));
        repo.Run("reflog", "expire", "--expire=now", "--expire-unreachable=now", "--all");
        repo.Run("gc", "--quiet", "--prune=now");
        var kept = Assert.Single(await Reader.KeptAsync(root, Token));
        // Off a branch, the branch it was on still has it too.
        Assert.Equal((old, RecoveryKind.Amend, detached ? CommitKeeper.Ref : CommitKeeper.Recovery), (kept.Ref.Commit, kept.Ref.Kind, kept.Keeper));
    }

    [Fact]
    public async Task StagedFilesGoInExactlyAsReviewedAndUndoRestoresEverything()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var (old, parent) = (Head(repo), repo.Run("rev-parse", "HEAD~1"));
        Stage(repo, "a.txt", "three\n");
        Stage(repo, "new file.txt", "new\n");
        repo.Run("rm", "--quiet", "--cached", "b.txt");
        var tree = repo.Run("write-tree");
        File.WriteAllText(At(repo, "a.txt"), "not staged\n");
        // Announced, but not in the index yet.
        File.WriteAllText(At(repo, "later.txt"), "later\n");
        repo.Run("add", "--intent-to-add", "later.txt");
        var before = State(repo);

        var preview = await Writer.PreviewAmendAsync(root, Token);
        Assert.Equal(["a.txt M.", "b.txt D.", "new file.txt A."], preview.Staged.Select(file => $"{file.Path} {file.Code}").Order());
        // b.txt was added by the commit, so it is not in the result at all.
        Assert.Equal(["a.txt M.", "new file.txt A."], preview.Files!.Select(file => $"{file.Path} {file.Code}").Order());
        // The message may stay as it was.
        var result = await Writer.AmendAsync(root, new(preview, preview.Message, false), Token);
        Assert.Equal((tree, parent), (repo.Run("rev-parse", "HEAD^{tree}"), repo.Run("log", "-1", "--format=%P")));
        Assert.Equal(preview.Message, repo.Run("log", "-1", "--format=%B"));
        Assert.Equal("not staged\n", File.ReadAllText(At(repo, "a.txt")));
        Assert.Equal(old, Kept(repo));

        await Writer.UndoCommitAsync(root, result.Undo!, Token);
        Assert.Equal(old, Head(repo));
        Assert.Equal(before, State(repo).Replace(repo.Run("for-each-ref", "refs/repolark") + "\n", ""));
    }

    [Theory]
    [InlineData("moved")]
    [InlineData("pushed")]
    public async Task UndoIsRefusedOnceTheNewCommitIsBuiltOnOrPushed(string since)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var result = await AmendAsync(root, "Better");
        if (since == "moved") Commit(repo, "Third", ("c.txt", "c\n"));
        else repo.Run("update-ref", "refs/remotes/origin/main", "HEAD");
        var before = State(repo);
        var refused = await Assert.ThrowsAsync<UndoRefusedException>(() => Writer.UndoCommitAsync(root, result.Undo!, Token));
        Assert.Contains(since, refused.Message);
        Assert.Equal(before, State(repo));
    }

    [Theory]
    [InlineData("pre-commit")]
    [InlineData("commit-msg")]
    public async Task ARejectingHookChangesNothingAndLeavesNoRef(string hook)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Stage(repo, "a.txt", "three\n");
        Hook(repo, hook, "echo Not like this >&2\nexit 1");
        var before = State(repo);
        var failure = await Assert.ThrowsAsync<GitException>(() => AmendAsync(root, "Better"));
        Assert.Contains("Not like this", failure.Detail);
        Assert.Equal(before, State(repo));
        Assert.Equal("", Kept(repo));
    }

    [Fact]
    public async Task AHookThatStagesMoreIsReportedAndNotOfferedForUndo()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var old = Head(repo);
        Hook(repo, "pre-commit", "echo made > made.txt\ngit add made.txt");
        var result = await AmendAsync(root, "Better");
        Assert.Equal((true, false, null), (result.FilesDiffer, result.ParentsDiffer, result.Undo));
        Assert.Equal(old, repo.Run("rev-parse", result.Kept!.Name));
    }

    [Fact]
    public async Task AHookThatCommitsOnTopIsReported()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Hook(repo, "post-commit", "[ -e .git/once ] && exit 0\ntouch .git/once\ngit commit --quiet --allow-empty -m 'On top'");
        var result = await AmendAsync(root, "Better");
        Assert.True(result.ParentsDiffer);
        Assert.Null(result.Undo);
        Assert.Equal("On top", repo.Run("log", "-1", "--format=%s"));
    }

    private static async Task StopInAsync(RepositoryFixture repo, Func<CancellationToken, Task> amend)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var running = amend(stop.Token);
        for (var i = 0; i < 500 && !File.Exists(At(repo, ".git/waiting")); i++) await Task.Delay(20, Token);
        Assert.True(File.Exists(At(repo, ".git/waiting")));
        await stop.CancelAsync();
        await running;
    }

    [Fact]
    public async Task CancelingBeforeTheCommitIsMadeSaysSoAndLeavesNoRef()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Hook(repo, "commit-msg", "touch .git/waiting\nsleep 30");
        var before = State(repo);
        var preview = await Writer.PreviewAmendAsync(root, Token);
        await StopInAsync(repo, token => Assert.ThrowsAnyAsync<OperationCanceledException>(() => Writer.AmendAsync(root, new(preview, "Better", false), token)));
        Assert.Equal(before, State(repo));
        Assert.Equal("", Kept(repo));
    }

    [Fact]
    public async Task CancelingAfterTheCommitIsMadeStillReportsItAsMade()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var old = Head(repo);
        Hook(repo, "post-commit", "touch .git/waiting\nsleep 30");
        var preview = await Writer.PreviewAmendAsync(root, Token);
        AmendResult? result = null;
        await StopInAsync(repo, async token => result = await Writer.AmendAsync(root, new(preview, "Better", false), token));
        Assert.True(result!.Interrupted);
        Assert.Equal((Head(repo), "Better"), (result.Commit, repo.Run("log", "-1", "--format=%s")));
        Assert.Equal(old, Kept(repo));
        Assert.Equal(old, result.Undo!.Parent);
    }

    [Fact]
    public async Task AFailureThatLeavesSomethingElseOnTheBranchIsUnknownAndKeepsTheOldCommit()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var old = Head(repo);
        // Another program moves the branch while the hook runs, so Git refuses to move it.
        Hook(repo, "commit-msg", "git update-ref refs/heads/main HEAD~1");
        var unknown = await Assert.ThrowsAsync<AmendUnknownException>(() => AmendAsync(root, "Better"));
        Assert.Equal(old, repo.Run("rev-parse", unknown.Kept.Name));
        Assert.NotEqual(old, Head(repo));
    }

    [Theory]
    [InlineData("commit", "moved")]
    [InlineData("branch", "moved")]
    [InlineData("staged", "staged files changed")]
    [InlineData("pushed", "pushed since")]
    public async Task WhatChangedSinceTheReviewIsRefusedAndNothingIsWritten(string changed, string reason)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Stage(repo, "a.txt", "three\n");
        var preview = await Writer.PreviewAmendAsync(root, Token);
        switch (changed)
        {
            case "commit": repo.Run("commit", "--quiet", "-m", "Third"); break;
            case "branch": repo.Run("switch", "--quiet", "-c", "other"); break;
            case "staged": Stage(repo, "a.txt", "four\n"); break;
            default: repo.Run("update-ref", "refs/remotes/origin/main", "HEAD"); break;
        }
        var before = State(repo);
        var refused = await Assert.ThrowsAsync<RefusedException>(() => Writer.AmendAsync(root, new(preview, "Better", true), Token));
        Assert.Contains(reason, refused.Message);
        Assert.Equal(before, State(repo));
        Assert.Equal("", Kept(repo));
    }

    [Fact]
    public async Task ASharedCommitNeedsToBeConfirmedAndTheRemoteBranchStays()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var old = Head(repo);
        repo.Run("update-ref", "refs/remotes/origin/main", old);
        repo.Run("update-ref", "refs/remotes/fork/topic", old);
        repo.Run("update-ref", "refs/remotes/origin/older", "HEAD~1");
        repo.Run("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
        var preview = await Writer.PreviewAmendAsync(root, Token);
        Assert.Equal(["fork/topic", "origin/main"], preview.Remotes);
        await Assert.ThrowsAsync<RefusedException>(() => Writer.AmendAsync(root, new(preview, "Better", false), Token));
        Assert.Equal(old, Head(repo));

        var result = await Writer.AmendAsync(root, new(preview, "Better", true), Token);
        Assert.Equal(old, repo.Run("rev-parse", "origin/main"));
        // Going back is safe: the remote never had the new one.
        await Writer.UndoCommitAsync(root, result.Undo!, Token);
        Assert.Equal(old, Head(repo));
    }

    [Fact]
    public async Task AnUnbornBranchHasNothingToAmend()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo, commit: false);
        Stage(repo, "a.txt", "one\n");
        var refused = await Assert.ThrowsAsync<RefusedException>(() => Writer.PreviewAmendAsync(root, Token));
        Assert.Equal("There is no commit to amend yet.", refused.Message);
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    [InlineData("cherry-pick")]
    [InlineData("revert")]
    [InlineData("bisect")]
    [InlineData("unmerged")]
    public async Task AnythingStoppedPartWayRefusesAnAmend(string operation)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var preview = await Writer.PreviewAmendAsync(root, Token);
        repo.Run("switch", "--quiet", "-c", "side", "HEAD~1");
        Commit(repo, "Side", ("a.txt", "side\n"));
        switch (operation)
        {
            case "merge": repo.RunExpecting(1, "merge", "--quiet", "main"); break;
            case "rebase": repo.RunExpecting(1, "rebase", "--quiet", "main"); break;
            case "cherry-pick": repo.RunExpecting(1, "cherry-pick", "main"); break;
            case "revert": Commit(repo, "More", ("a.txt", "more\n")); repo.RunExpecting(1, "revert", "--no-edit", "HEAD~1"); break;
            case "bisect": repo.Run("bisect", "start"); break;
            default:
                File.WriteAllText(At(repo, "a.txt"), "stashed\n");
                repo.Run("stash", "--quiet");
                Commit(repo, "More", ("a.txt", "more\n"));
                repo.RunExpecting(1, "stash", "pop");
                break;
        }
        await Assert.ThrowsAsync<InterruptedException>(() => Writer.PreviewAmendAsync(root, Token));
        await Assert.ThrowsAsync<InterruptedException>(() => Writer.AmendAsync(root, new(preview, "Better", false), Token));
        Assert.Equal("", Kept(repo));
    }

    [Fact]
    public async Task AMergeCommitKeepsBothParents()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        repo.Run("switch", "--quiet", "-c", "side", "HEAD~1");
        Commit(repo, "Side", ("side.txt", "side\n"));
        repo.Run("switch", "--quiet", "main");
        repo.Run("merge", "--quiet", "--no-ff", "-m", "Merge side", "side");
        var parents = repo.Run("log", "-1", "--format=%P");
        Stage(repo, "b.txt", "better\n");
        var (old, tree) = (Head(repo), repo.Run("write-tree"));

        var preview = await Writer.PreviewAmendAsync(root, Token);
        Assert.Equal(["b.txt M.", "side.txt A."], preview.Files!.Select(file => $"{file.Path} {file.Code}").Order());
        var result = await Writer.AmendAsync(root, new(preview, "Merge side, better", false), Token);
        Assert.Equal((parents, tree), (repo.Run("log", "-1", "--format=%P"), repo.Run("rev-parse", "HEAD^{tree}")));
        Assert.False(result.ParentsDiffer);
        await Writer.UndoCommitAsync(root, result.Undo!, Token);
        Assert.Equal((old, tree), (Head(repo), repo.Run("write-tree")));
    }

    [Fact]
    public async Task TheFirstCommitStaysTheFirst()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo, commit: false);
        Commit(repo, "First", ("a.txt", "one\n"));
        var preview = await Writer.PreviewAmendAsync(root, Token);
        Assert.Equal("a.txt", Assert.Single(preview.Files!).Path);
        await Writer.AmendAsync(root, new(preview, "The first", false), Token);
        Assert.Equal(("1", "The first"), (repo.Run("rev-list", "--count", "HEAD"), repo.Run("log", "-1", "--format=%s")));
    }

    [Fact]
    public async Task ACommitIsNeverEmptiedButOneWithoutChangesMayGetANewMessage()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        repo.Run("rm", "--quiet", "--cached", "b.txt");
        Stage(repo, "a.txt", "one\n");
        var refused = await Assert.ThrowsAsync<RefusedException>(() => AmendAsync(root, "Better"));
        Assert.Contains("nothing would be left", refused.Message);
        Assert.Equal("", Kept(repo));
        repo.Run("reset", "--quiet");
        refused = await Assert.ThrowsAsync<RefusedException>(() => AmendAsync(root, "Second\n\nWhy it was made."));
        Assert.Contains("Nothing would change", refused.Message);

        repo.Run("commit", "--quiet", "--allow-empty", "-m", "Trigger");
        await AmendAsync(root, "Trigger again");
        Assert.Equal("Trigger again", repo.Run("log", "-1", "--format=%s"));
    }

    [Fact]
    public async Task AShallowCloneIsRefusedRatherThanLosingItsParents()
    {
        using var origin = new RepositoryFixture();
        using var repo = new RepositoryFixture();
        Prepare(origin);
        repo.Run("clone", "--quiet", "--depth=1", new Uri(origin.Root).AbsoluteUri, ".");
        var refused = await Assert.ThrowsAsync<RefusedException>(() => Writer.PreviewAmendAsync(new(repo.Root), Token));
        Assert.Contains("real parents", refused.Message);
    }

    [Fact]
    public async Task NothingIsAmendedWhenTheOldCommitCannotBeKept()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        repo.Run("update-ref", "refs/repolark/recovery", "HEAD");
        var before = State(repo);
        await Assert.ThrowsAsync<RecoveryException>(() => AmendAsync(root, "Better"));
        Assert.Equal(before, State(repo));
    }

    [Fact]
    public async Task SigningAppliesAndAFailureToSignChangesNothing()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        repo.Run("config", "commit.gpgSign", "true");
        repo.Run("config", "gpg.format", "openpgp");
        repo.Run("config", "gpg.program", At(repo, "no-such-program"));
        var before = State(repo);
        await Assert.ThrowsAsync<GitException>(() => AmendAsync(root, "Better"));
        Assert.Equal(before, State(repo));
    }
}
