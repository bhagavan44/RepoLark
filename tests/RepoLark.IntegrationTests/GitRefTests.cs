using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// Renaming and deleting one branch, and local tags.
public class GitRefTests
{
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static GitReader Reader => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string PathOf(RepositoryFixture repo, string name) => Path.Combine(repo.Root, name);

    private static string Commit(RepositoryFixture repo, string path)
    {
        File.WriteAllText(PathOf(repo, path), path + "\n");
        repo.Run("add", "--", path);
        repo.Run("commit", "-m", path);
        return repo.Run("rev-parse", "HEAD");
    }

    // A clone on main, where "done" is merged and has settings of its own, and "open" has a commit of its own.
    private static Repository Prepare(RepositoryFixture remote, RepositoryFixture local)
    {
        remote.Initialize();
        remote.Run("branch", "topic");
        local.Run("clone", "--quiet", remote.Root, ".");
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("tag.gpgSign", "false"), ("gpg.format", "openpgp"), ("core.autocrlf", "false"),
                     ("core.ignoreCase", "false"), ("core.hooksPath", ".git/hooks") })
            local.Run("config", key, value);
        local.Run("branch", "done");
        local.Run("branch", "--set-upstream-to=origin/topic", "done");
        local.Run("config", "branch.done.pushRemote", "elsewhere");
        local.Run("config", "branch.done.rebase", "true");
        local.Run("config", "branch.done.description", "Old = \"work\"\nin two lines");
        local.Run("switch", "--quiet", "-c", "open");
        Commit(local, "open.txt");
        local.Run("switch", "--quiet", "main");
        return new(local.Root);
    }

    [Fact]
    public async Task MissingUpstreamDeletionChecksTheReviewAndKeepsTheTip()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        local.Run("branch", "--set-upstream-to=origin/topic", "open");
        local.Run("branch", "-dr", "origin/topic");
        var report = await Reader.BranchesAsync(root, Token);
        var branch = report.Branches.Single(b => b.Name == "open");
        var main = local.Run("rev-parse", report.Base!);
        Task<DeletedBranch> Delete() => Writer.DeleteMissingAsync(root, report.Base!, main, branch, Token);
        await RefusedAsync(local, () => Writer.DeleteBranchAsync(root, report.Base!, branch, Token));
        local.Run("fetch", "origin");
        await RefusedAsync(local, Delete);
        local.Run("branch", "-dr", "origin/topic");
        await RefusedAsync(local, () => Writer.DeleteMissingAsync(root, report.Base!, branch.Tip, branch, Token));
        var deleted = await Delete();
        Assert.Empty(local.Run("branch", "--list", "open"));
        Assert.Equal(branch.Tip, local.Run("for-each-ref", "--format=%(objectname)", RecoveryRefs.Folder));
        Assert.Empty(await Writer.RestoreBranchesAsync(root, [deleted], Token));
        Assert.Equal(branch, (await Reader.BranchesAsync(root, Token)).Branches.Single(b => b.Name == "open"));
    }

    // Everything a refusal or an undo must leave as it was.
    private static string State(RepositoryFixture repo) => string.Join('\n',
        repo.Run("for-each-ref", "--format=%(refname) %(objectname) %(symref)"), File.ReadAllText(PathOf(repo, ".git/HEAD")),
        repo.Run("status", "--porcelain"), File.ReadAllText(PathOf(repo, ".git/config")));

    private static string Tip(RepositoryFixture repo, string name) => repo.Run("rev-parse", "refs/heads/" + name);

    private static async Task<string> RefusedAsync(RepositoryFixture repo, Func<Task> write)
    {
        var before = State(repo);
        var refused = await Assert.ThrowsAsync<RefusedException>(write);
        Assert.Equal(before, State(repo));
        return refused.Message;
    }

    [Theory]
    [InlineData("finished")]
    [InlineData("Done")]
    [InlineData("done/again")]
    public async Task ARenameTakesTheSettingsAlongAndUndoPutsEverythingBack(string to)
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        var (before, there) = (State(local), State(remote));
        var tip = Tip(local, "done");

        var renamed = await Writer.RenameBranchAsync(root, new("done", to, tip), Token);
        Assert.Equal(new RenamedBranch("done", to, tip), renamed);
        Assert.Equal(tip, Tip(local, to));
        // Listed, not looked up: where letter case does not count, "done" would find the branch now named "Done".
        Assert.DoesNotContain("refs/heads/done", local.Run("for-each-ref", "--format=%(refname)", "refs/heads").Split('\n'));
        Assert.Equal("refs/remotes/origin/topic", local.Run("for-each-ref", "--format=%(upstream)", "refs/heads/" + to));
        Assert.Equal("elsewhere", local.Run("config", $"branch.{to}.pushRemote"));
        Assert.Equal("true", local.Run("config", $"branch.{to}.rebase"));
        Assert.Equal("Old = \"work\"\nin two lines", local.Run("config", $"branch.{to}.description"));
        local.RunExpecting(1, "config", "--get-regexp", @"^branch\.done\.");
        // A new reader, as after a restart, finds it under the new name and following the same branch.
        Assert.Equal("origin/topic", (await Reader.BranchesAsync(root, Token)).Branches.Single(b => b.Name == to).Upstream);

        await Writer.UndoRenameBranchAsync(root, renamed, Token);
        Assert.Equal(before, State(local));
        Assert.Equal(there, State(remote));
    }

    [Fact]
    public async Task EveryWorkingTreeStaysOnTheBranchThatWasRenamed()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        var tree = local.Root + "-tree";
        local.Run("worktree", "add", "--quiet", tree, "done");
        File.WriteAllText(PathOf(local, "notes.txt"), "mine\n");
        try
        {
            await Writer.RenameBranchAsync(root, new("main", "trunk", Tip(local, "main")), Token);
            await Writer.RenameBranchAsync(root, new("done", "finished", Tip(local, "done")), Token);
            Assert.Equal("refs/heads/trunk", local.Run("symbolic-ref", "HEAD"));
            Assert.Equal("refs/heads/finished", local.Run("-C", tree, "symbolic-ref", "HEAD"));
            Assert.Equal("?? notes.txt", local.Run("status", "--porcelain"));
            Assert.Equal("", local.Run("-C", tree, "status", "--porcelain"));
            Assert.Equal("refs/remotes/origin/main", local.Run("for-each-ref", "--format=%(upstream)", "refs/heads/trunk"));
        }
        finally
        {
            local.Run("worktree", "remove", "--force", tree);
        }
    }

    [Theory]
    [InlineData("open", "already exists")]
    [InlineData("open/more", "beside the branch open")]
    [InlineData("done", "named done already")]
    [InlineData("two words", "does not allow")]
    [InlineData("-f", "does not allow")]
    [InlineData("HEAD", "does not allow")]
    [InlineData("left", "still has settings")]
    public async Task ANameThatCannotBeUsedIsRefused(string to, string reason)
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        // What a branch deleted by other means can leave behind. Git would mix it with the settings of this one.
        local.Run("config", "branch.left.remote", "origin");
        local.Run("config", "branch.left.merge", "refs/heads/main");
        Assert.Contains(reason, await RefusedAsync(local,
            () => Writer.RenameBranchAsync(root, new("done", to, Tip(local, "done")), Token)));
    }

    [Fact]
    public async Task WhereLetterCaseDoesNotCountOnlyTheBranchItselfCanChangeIt()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        local.Run("branch", "fix/one");
        local.Run("config", "core.ignoreCase", "true");
        var tip = Tip(local, "done");
        var before = State(local);

        Assert.Contains("apart", await RefusedAsync(local, () => Writer.RenameBranchAsync(root, new("done", "OPEN", tip), Token)));
        Assert.Contains("apart", await RefusedAsync(local, () => Writer.RenameBranchAsync(root, new("done", "Fix/two", tip), Token)));
        var renamed = await Writer.RenameBranchAsync(root, new("done", "DONE", tip), Token);
        Assert.Equal("DONE\nfix/one\nmain\nopen", local.Run("for-each-ref", "--format=%(refname:short)", "refs/heads"));
        Assert.Equal("elsewhere", local.Run("config", "branch.DONE.pushRemote"));
        await Writer.UndoRenameBranchAsync(root, renamed, Token);
        Assert.Equal(before, State(local));

        // The branch that is checked out stays so through the name in between.
        await Writer.RenameBranchAsync(root, new("main", "Main", Tip(local, "main")), Token);
        Assert.Equal("refs/heads/Main", local.Run("symbolic-ref", "HEAD"));
        Assert.Equal("", local.Run("status", "--porcelain"));
        Assert.Contains("apart", await RefusedAsync(local, async () =>
        {
            var start = new BranchStart(tip);
            await Writer.CreateTagAsync(root, new("V1", start), Token);
            local.Run("tag", "--delete", "V1");
            local.Run("tag", "v1", tip);
            try
            {
                await Writer.CreateTagAsync(root, new("V1", start), Token);
            }
            finally
            {
                local.Run("tag", "--delete", "v1");
            }
        }));
    }

    [Fact]
    public async Task ABranchThatMovedOrIsGoneIsNotRenamedOrDeleted()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        var report = await Reader.BranchesAsync(root, Token);
        var done = report.Branches.Single(b => b.Name == "done");
        local.Run("update-ref", "refs/heads/done", Tip(local, "open"));
        Assert.Contains("has moved", await RefusedAsync(local, () => Writer.RenameBranchAsync(root, new("done", "x", done.Tip), Token)));
        Assert.Contains("has moved", await RefusedAsync(local, () => Writer.DeleteBranchAsync(root, report.Base!, done, Token)));
        local.Run("update-ref", "-d", "refs/heads/done");
        Assert.Contains("no longer", await RefusedAsync(local, () => Writer.RenameBranchAsync(root, new("done", "x", done.Tip), Token)));
        Assert.Contains("no longer", await RefusedAsync(local, () => Writer.DeleteBranchAsync(root, report.Base!, done, Token)));
    }

    [Fact]
    public async Task SettingsThatCannotBeMovedAreReportedAndUndoFindsThem()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        var before = State(local);
        var tip = Tip(local, "done");
        var held = PathOf(local, ".git/config.lock");
        File.WriteAllText(held, "");
        var renamed = await Writer.RenameBranchAsync(root, new("done", "finished", tip), Token);
        Assert.NotEmpty(renamed.Problem!);
        Assert.Equal(tip, Tip(local, "finished"));
        File.Delete(held);
        await Writer.UndoRenameBranchAsync(root, renamed, Token);
        Assert.Equal(before, State(local));

        // A deleted branch is reported as deleted, and finds the settings that stayed when it comes back.
        var report = await Reader.BranchesAsync(root, Token);
        File.WriteAllText(held, "");
        var deleted = await Writer.DeleteBranchAsync(root, report.Base!, report.Branches.Single(b => b.Name == "done"), Token);
        File.Delete(held);
        await Writer.RestoreBranchesAsync(root, [deleted], Token);
        Assert.Equal(before, State(local));
    }

    [Fact]
    public async Task DeletesOneMergedBranchFromThisComputerOnly()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        // Not on HEAD, which does not count: only the remote's default branch does.
        local.Run("switch", "--quiet", "--detach", "open");
        var (refs, there) = (local.Run("for-each-ref"), State(remote));
        var report = await Reader.BranchesAsync(root, Token);

        var deleted = await Writer.DeleteBranchAsync(root, report.Base!, report.Branches.Single(b => b.Name == "done"), Token);
        Assert.Equal("main\nopen", local.Run("for-each-ref", "--format=%(refname:short)", "refs/heads"));
        local.RunExpecting(1, "config", "--get-regexp", @"^branch\.done\.");
        Assert.Equal(there, State(remote));
        Assert.Empty(await Writer.RestoreBranchesAsync(root, [deleted], Token));
        Assert.Equal(refs, local.Run("for-each-ref"));
        Assert.Equal("refs/remotes/origin/topic", local.Run("for-each-ref", "--format=%(upstream)", "refs/heads/done"));
    }

    [Theory]
    [InlineData("open", "commits that are not in origin/main")]
    [InlineData("current", "is checked out in")]
    [InlineData("linked", "is checked out in")]
    [InlineData("main", "is the default branch")]
    [InlineData("alias", "only another name")]
    [InlineData("bisected", "bisect still needs")]
    public async Task ABranchThatIsNotSafeToDeleteIsLeft(string name, string reason)
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        var tree = local.Root + "-tree";
        if (name is "current" or "linked" or "bisected") local.Run("branch", name);
        if (name == "main") local.Run("switch", "--quiet", "done");
        if (name == "current") local.Run("switch", "--quiet", "current");
        if (name == "linked") local.Run("worktree", "add", "--quiet", tree, "linked");
        if (name == "alias") local.Run("symbolic-ref", "refs/heads/alias", "refs/heads/done");
        if (name == "bisected")
        {
            local.Run("worktree", "add", "--quiet", tree, "bisected");
            local.Run("-C", tree, "bisect", "start");
            local.Run("-C", tree, "switch", "--quiet", "--detach");
        }
        try
        {
            var report = await Reader.BranchesAsync(root, Token);
            var branch = report.Branches.Single(b => b.Name == name);
            Assert.Contains(reason, await RefusedAsync(local, () => Writer.DeleteBranchAsync(root, report.Base!, branch, Token)));
            var before = State(local);
            // Clearing out many at once leaves the same ones. The default branch is never in that list.
            if (name != "main") Assert.Empty(await Writer.DeleteMergedAsync(root, report.Base!, [branch], Token));
            if (name == "bisected")
                Assert.Contains(reason, await RefusedAsync(local, () => Writer.RenameBranchAsync(root, new(name, "x", branch.Tip), Token)));
            Assert.Equal(before, State(local));
        }
        finally
        {
            if (Directory.Exists(tree)) local.Run("worktree", "remove", "--force", tree);
        }
    }

    [Fact]
    public async Task ABranchThatARebaseElsewhereWillComeBackToIsLeft()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        // "ours" and main both add a file of the same name, so the rebase stops on it.
        local.Run("switch", "--quiet", "-c", "ours");
        Commit(local, "same.txt");
        local.Run("switch", "--quiet", "main");
        File.WriteAllText(PathOf(local, "same.txt"), "other\n");
        local.Run("add", "--", "same.txt");
        local.Run("commit", "-m", "other");
        local.Run("push", "--quiet", "origin", "ours:refs/heads/into");
        local.Run("fetch", "--quiet");
        var tree = local.Root + "-tree";
        local.Run("worktree", "add", "--quiet", tree, "ours");
        try
        {
            local.RunExpecting(1, "-C", tree, "rebase", "--quiet", "main");
            var ours = (await Reader.BranchesAsync(root, Token)).Branches.Single(b => b.Name == "ours");
            Assert.Contains("rebase", await RefusedAsync(local,
                () => Writer.DeleteBranchAsync(root, "refs/remotes/origin/into", ours with { Worktree = null }, Token)));
            Assert.Contains("rebase", await RefusedAsync(local, () => Writer.RenameBranchAsync(root, new("ours", "x", ours.Tip), Token)));
        }
        finally
        {
            local.Run("worktree", "remove", "--force", tree);
        }
    }

    [Fact]
    public async Task NothingIsRenamedOrDeletedWhileAMergeIsStopped()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        var report = await Reader.BranchesAsync(root, Token);
        var done = report.Branches.Single(b => b.Name == "done");
        local.Run("merge", "--no-commit", "--no-ff", "open");
        var before = State(local);
        await Assert.ThrowsAsync<InterruptedException>(() => Writer.RenameBranchAsync(root, new("done", "x", done.Tip), Token));
        await Assert.ThrowsAsync<InterruptedException>(() => Writer.DeleteBranchAsync(root, report.Base!, done, Token));
        Assert.Equal(before, State(local));
    }

    [Fact]
    public async Task ACanceledRequestChangesNothing()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        var before = State(local);
        var tip = Tip(local, "done");
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Writer.RenameBranchAsync(root, new("done", "x", tip), canceled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Writer.CreateTagAsync(root, new("v1", new(tip)), canceled.Token));
        Assert.Equal(before, State(local));
    }

    [Fact]
    public async Task MakesALightweightTagAlsoWhenTheUserSignsTags()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        local.Run("config", "tag.gpgSign", "true");
        local.Run("config", "gpg.program", PathOf(local, "no-such-program"));
        var (before, there) = (State(local), State(remote));
        var open = Tip(local, "open");

        var holds = await Writer.CreateTagAsync(root, new("v1", new(open, "refs/heads/open")), Token);
        Assert.Equal(open, holds);
        Assert.Equal("commit", local.Run("cat-file", "-t", "refs/tags/v1"));
        var tag = (await Reader.TagAsync(root, "v1", Token))!;
        Assert.Equal(("v1", open, open, "open.txt"), (tag.Name, tag.Object, tag.Target, tag.Commit!.Subject));
        Assert.False(tag.Annotated || tag.Signed);
        Assert.Null(tag.Subject);

        // An annotated one has to be signed, so without a signature there is no tag.
        await Assert.ThrowsAsync<GitException>(() => Writer.CreateTagAsync(root, new("v2", new(open)) { Message = "two" }, Token));
        Assert.Null(await Reader.TagAsync(root, "v2", Token));

        await Writer.DeleteTagAsync(root, "v1", holds, Token);
        Assert.Equal(before, State(local));
        Assert.Equal(there, State(remote));
    }

    [Fact]
    public async Task AnAnnotatedTagKeepsItsMessageAndIsFoundAfterARestart()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        var there = State(remote);
        var tip = Tip(local, "main");
        const string message = "--force is not an option\n\n# Heading\nCafé";

        var holds = await Writer.CreateTagAsync(root, new("release/1.0", new(tip)) { Message = message }, Token);
        Assert.NotEqual(tip, holds);
        Assert.Equal(holds, local.Run("rev-parse", "refs/tags/release/1.0"));
        var written = local.Run("cat-file", "tag", holds);
        Assert.StartsWith($"object {tip}\ntype commit\ntag release/1.0\ntagger Fixture <test@example.invalid> ", written);
        Assert.EndsWith("\n\n" + message, written);

        // Nothing is kept in the app: new readers find the label at the commit and what the tag says.
        var tag = (await Reader.TagAsync(root, "release/1.0", Token))!;
        Assert.Equal((holds, tip, "commit", "Initial fixture"), (tag.Object, tag.Target, tag.TargetType, tag.Commit!.Subject));
        Assert.Equal((true, false, "Fixture", "--force is not an option"), (tag.Annotated, tag.Signed, tag.Tagger, tag.Subject));
        Assert.NotNull(tag.When);
        Assert.Equal(tip, (await Reader.RefsAsync(root, Token)).Commits["refs/tags/release/1.0"]);
        Assert.Contains("Tag release/1.0", (await Reader.HistoryAsync(root, tip, 0, Token)).LabelsById![tip]);

        // Undo brings back that very object, with its date and message.
        await Writer.DeleteTagAsync(root, "release/1.0", holds, Token);
        Assert.DoesNotContain("Tag", (await Reader.HistoryAsync(root, tip, 0, Token)).LabelsById![tip]);
        await Writer.RestoreTagAsync(root, "release/1.0", holds, Token);
        Assert.Equal(written, local.Run("cat-file", "tag", "refs/tags/release/1.0"));
        Assert.Contains("exists again", await RefusedAsync(local, () => Writer.RestoreTagAsync(root, "release/1.0", holds, Token)));
        Assert.Equal(there, State(remote));
    }

    [Fact]
    public async Task AnAnnotatedTagIsSignedWhenTheUserSignsTags()
    {
        if (OperatingSystem.IsWindows()) return; // The stand-in for GPG is a shell script.
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        var program = PathOf(local, ".git/sign");
        ShellScript.Write(program, "cat > /dev/null\necho '-----BEGIN PGP SIGNATURE-----'\necho 'made here'\n"
            + "echo '-----END PGP SIGNATURE-----'\necho '\n[GNUPG:] SIG_CREATED ' >&2\n");
        local.Run("config", "gpg.program", program);
        local.Run("config", "tag.gpgSign", "true");

        await Writer.CreateTagAsync(root, new("v1", new(Tip(local, "main"))) { Message = "one" }, Token);
        var tag = (await Reader.TagAsync(root, "v1", Token))!;
        Assert.Equal((true, true, "one"), (tag.Annotated, tag.Signed, tag.Subject));
    }

    [Theory]
    [InlineData("v1", "already exists")]
    [InlineData("v1/more", "beside the tag v1")]
    [InlineData("-d", "does not allow")]
    [InlineData("two words", "does not allow")]
    public async Task ATagIsNeverMovedAndItsNameHasToBeFree(string name, string reason)
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        local.Run("tag", "v1", "open");
        foreach (var message in new[] { null, "again" })
            Assert.Contains(reason, await RefusedAsync(local, () =>
                Writer.CreateTagAsync(root, new(name, new(Tip(local, "main"))) { Message = message }, Token)));
    }

    [Fact]
    public async Task ATargetOrTagThatMovedIsLeft()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        var tip = Tip(local, "main");
        var open = Tip(local, "open");
        Assert.Contains("has moved", await RefusedAsync(local,
            () => Writer.CreateTagAsync(root, new("v1", new(tip, "refs/heads/open")), Token)));
        Assert.Contains("no longer", await RefusedAsync(local,
            () => Writer.CreateTagAsync(root, new("v1", new(new string('1', 40))), Token)));

        local.Run("tag", "v1", tip);
        local.Run("tag", "--force", "-m", "same commit, new object", "v1", tip);
        Assert.Contains("has changed", await RefusedAsync(local, () => Writer.DeleteTagAsync(root, "v1", tip, Token)));
        local.Run("tag", "--delete", "v1");
        Assert.Contains("no tag named v1", await RefusedAsync(local, () => Writer.DeleteTagAsync(root, "v1", tip, Token)));
        Assert.Null(await Reader.TagAsync(root, "v1", Token));

        // Deleting a tag that only names another one would take that one.
        local.Run("tag", "real", open);
        local.Run("symbolic-ref", "refs/tags/latest", "refs/tags/real");
        Assert.Contains("only another name", await RefusedAsync(local, () => Writer.DeleteTagAsync(root, "latest", open, Token)));
    }

    [Fact]
    public async Task FollowsATagOfATagAndNamesATargetThatIsNoCommit()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        local.Run("tag", "-m", "inner", "inner", "main");
        local.Run("tag", "-m", "outer", "outer", "inner");
        local.Run("tag", "tree", "main^{tree}");

        var outer = (await Reader.TagAsync(root, "outer", Token))!;
        Assert.Equal((Tip(local, "main"), "commit", "outer"), (outer.Target, outer.TargetType, outer.Subject));
        var tree = (await Reader.TagAsync(root, "tree", Token))!;
        Assert.Equal(("tree", null), (tree.TargetType, tree.Commit));
        await Writer.DeleteTagAsync(root, "tree", tree.Object, Token);
        await Writer.RestoreTagAsync(root, "tree", tree.Object, Token);
        Assert.Equal(tree.Object, local.Run("rev-parse", "refs/tags/tree"));
    }
}
