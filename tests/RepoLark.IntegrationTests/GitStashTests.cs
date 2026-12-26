using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// Making stashes, and applying and popping the one that was reviewed.
public sealed class GitStashTests : IDisposable
{
    private readonly RepositoryFixture _repo = new();
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static GitReader Reader => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public GitStashTests()
    {
        _repo.Initialize();
        Configure();
        foreach (var name in new[] { "a.txt", "b.txt", "c.txt" }) Write(name, "1\n2\n3\n4\n5\n");
        Write(".gitignore", "*.log\n");
        Git("add", "--all");
        Git("commit", "--quiet", "-m", "Base");
    }

    public void Dispose() => _repo.Dispose();

    private Repository Root => new(_repo.Root);
    private string Git(params string[] arguments) => _repo.Run(arguments);
    private string At(string path) => Path.Combine(_repo.Root, path);
    private string Read(string path) => File.ReadAllText(At(path));
    private string Id(string revision) => Git("rev-parse", revision);
    private string List() => Git("stash", "list", "--format=%H");

    private void Configure()
    {
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks") })
            Git("config", key, value);
    }

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
        File.WriteAllText(At(path), text);
    }

    private void Commit(string message, params (string Path, string Text)[] files)
    {
        foreach (var (path, text) in files)
        {
            Write(path, text);
            Git("add", "--", path);
        }
        Git("commit", "--quiet", "-m", message);
    }

    private async Task<IReadOnlyList<StashEntry>> Stashes() => (await Reader.RefsAsync(Root, Token)).StashEntries;
    private async Task<StashPreview> Preview(StashEntry? stash = null) =>
        await Writer.PreviewApplyAsync(Root, stash ?? (await Stashes())[0], Token);
    private async Task<StashApplied> Apply(bool pop = false, StashEntry? stash = null) =>
        await Writer.ApplyAsync(Root, await Preview(stash), pop, Token);
    private async Task<StashMade> Make(string message = "", bool untracked = false, GitWriter? writer = null) =>
        await (writer ?? Writer).StashAsync(Root, new(await Writer.PreviewStashAsync(Root, Token), untracked, message), Token);

    // Everything that a refusal, a preview or an undo must leave as it was.
    private string Everything() => string.Join('\n', Git("for-each-ref"), List(), Git("ls-files", "--stage"),
        Git("status", "--porcelain=v2", "--branch", "--ignored", "--untracked-files=all"), string.Join('\n', Directory
            .GetFiles(_repo.Root, "*", SearchOption.AllDirectories)
            .Where(file => !file.StartsWith(At(".git") + Path.DirectorySeparatorChar, StringComparison.Ordinal)).Order()
            .Select(file => $"{file}: {File.ReadAllText(file)}")));

    private async Task Refused(string reason, Func<Task> write)
    {
        var before = Everything();
        Assert.Contains(reason, (await Assert.ThrowsAnyAsync<RefusedException>(write)).Message);
        Assert.Equal(before, Everything());
    }

    // Git, with something of its own done around the commands that match.
    private GitWriter Wrapped(string script)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses a shell script in place of Git.");
        var path = At(".git/wrapped-git");
        WriteProgram(path, $"#!/bin/sh\ngit={GitReader.Discover()}\n{script}\nexec $git \"$@\"\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new(path);
    }

    // Linux cannot start a script while it is open for writing. A process that another test starts while this one
    // writes holds it open too, for a moment, so the shell writes it instead.
    private static void WriteProgram(string path, string text)
    {
        var start = new System.Diagnostics.ProcessStartInfo("/bin/sh") { RedirectStandardInput = true };
        foreach (var argument in new[] { "-c", "cat > \"$1\"", "sh", path }) start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start)!;
        process.StandardInput.Write(text);
        process.StandardInput.Close();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private void Mixed()
    {
        Write("a.txt", "staged\n2\n3\n4\n5\n");
        Write("new.txt", "new\n");
        Git("add", "a.txt", "new.txt");
        Write("a.txt", "staged\n2\n3\n4\nedited\n");
        File.Delete(At("b.txt"));
        Write("notes/extra.txt", "extra\n");
        Write("build.log", "log\n");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StagedUnstagedAndChosenUntrackedChangesGoInAndComeBackAsTheyWere(bool untracked)
    {
        Mixed();
        var before = Everything();
        var scope = await Writer.PreviewStashAsync(Root, Token);
        Assert.Equal(["a.txt", "b.txt", "new.txt"], scope.Tracked.Select(file => file.Path));
        Assert.Equal("notes/extra.txt", Assert.Single(scope.Untracked).Path);
        Assert.Equal(before, Everything());

        var made = await Writer.StashAsync(Root, new(scope, untracked, " --all \"quoted\" "), Token);
        Assert.True(made.Done);
        var stash = Assert.Single(await Stashes());
        Assert.Equal(made.Stash, stash);
        Assert.Equal((0, "On main: --all \"quoted\"", "--all \"quoted\"", "main", Id("HEAD")),
            (stash.Position, stash.Message, stash.Title, stash.Branch, stash.Base));
        Assert.Equal(untracked ? "" : "?? notes/", Git("status", "--porcelain"));
        Assert.Equal((untracked, "log\n"), (!File.Exists(At("notes/extra.txt")), Read("build.log")));

        var files = await Reader.StashFilesAsync(Root, stash, Token);
        Assert.Equal([("a.txt", "MM"), ("b.txt", ".D"), ("new.txt", "A."), .. untracked ? [("notes/extra.txt", "??")] : Array.Empty<(string, string)>()],
            files.Select(file => (file.Path, file.Code)));
        var (staged, unstaged) = await Reader.StashDiffAsync(Root, stash, files[0], Token);
        Assert.Contains("+staged", staged);
        Assert.DoesNotContain("+edited", staged);
        Assert.Contains("+edited", unstaged);
        if (untracked) Assert.Contains("+extra", (await Reader.StashDiffAsync(Root, stash, files[^1], Token)).Unstaged);

        var preview = await Preview();
        Assert.Equal((2, true, untracked ? 4 : 3), (preview.Staged, preview.RestoresStaged, preview.FileCount));
        Assert.Empty(preview.Conflicts!);
        var applied = await Writer.ApplyAsync(Root, preview, pop: true, Token);
        Assert.Equal(StashEnd.Done, applied.End);
        Assert.Equal(before, Everything());
    }

    [Fact]
    public async Task ApplyKeepsTheEntryAndIsUndoneExactly()
    {
        Mixed();
        await Make(untracked: true);
        Assert.StartsWith("WIP on main: ", (await Stashes())[0].Title);
        var before = Everything();
        var applied = await Apply();
        Assert.Equal((StashEnd.Done, Id("stash@{0}")), (applied.End, List()));
        Assert.NotNull(applied.Undo);
        await Writer.UndoApplyAsync(Root, applied.Undo, Token);
        Assert.Equal(before, Everything());
        Assert.False(Directory.Exists(At("notes")));

        // Popped, the stash goes back as well.
        applied = await Apply(pop: true);
        Assert.Equal("", List());
        await Writer.UndoApplyAsync(Root, applied.Undo!, Token);
        Assert.Equal(before, Everything());

        applied = await Apply();
        Write("a.txt", "more work\n");
        await Refused("a.txt has changed since", () => Writer.UndoApplyAsync(Root, applied.Undo!, Token));
        Git("commit", "--quiet", "-am", "Kept");
        await Refused("The branch has moved", () => Writer.UndoApplyAsync(Root, applied.Undo!, Token));
    }

    [Fact]
    public async Task DuplicateMessagesAndAReorderedListNeverPopAnotherStash()
    {
        foreach (var name in new[] { "a.txt", "b.txt", "c.txt" })
        {
            Write(name, $"stashed {name}\n");
            await Make("Same words");
        }
        var stashes = await Stashes();
        Assert.Equal([0, 1, 2], stashes.Select(stash => stash.Position));
        Assert.All(stashes, stash => Assert.Equal("Same words", stash.Title));
        var (newest, middle, oldest) = (stashes[0], stashes[1], stashes[2]);

        // Reviewed at 1, and at 2 by the time it is popped.
        var reviewed = await Preview(middle);
        Write("c.txt", "another\n");
        Git("stash", "push", "--quiet", "-m", "Same words");
        var added = Id("stash@{0}");
        var popped = await Writer.ApplyAsync(Root, reviewed, pop: true, Token);
        Assert.Equal(StashEnd.Done, popped.End);
        Assert.Null(popped.Undo); // It was not the first, so it could not go back to its place.
        Assert.Equal("stashed b.txt\n", Read("b.txt"));
        Assert.Equal([added, newest.Id, oldest.Id], List().Split('\n'));

        // Other work in other files stays, and is not mixed up with an undo.
        Assert.Equal((StashEnd.Done, null), (await Apply(stash: oldest) is var applied ? applied.End : default, applied.Undo));
        Assert.Equal((" M a.txt\n M b.txt").Trim(), Git("status", "--porcelain").Trim());

        reviewed = await Preview(newest);
        Git("stash", "drop", "--quiet", "stash@{1}");
        await Refused("no longer in the list", () => Writer.ApplyAsync(Root, reviewed, pop: true, Token));
    }

    [Fact]
    public async Task APopThatConflictsKeepsTheStashAndHasNothingToAbort()
    {
        Write("a.txt", "stashed\n2\n3\n4\n5\n");
        Write("b.txt", "clean\n");
        Git("add", "b.txt");
        Write("extra.txt", "extra\n");
        await Make("Mine", untracked: true);
        Commit("Theirs", ("a.txt", "committed\n2\n3\n4\n5\n"));
        var stash = (await Stashes())[0];
        var preview = await Preview();
        Assert.Equal(["a.txt"], preview.Conflicts!);
        Assert.Equal([("a.txt", "UU"), ("b.txt", "M."), ("extra.txt", "??")], preview.Files.Select(file => (file.Path, file.Code)));
        Assert.Equal("the files with conflicts have to be resolved first", preview.StagedProblem);
        Assert.Null(preview.Blocked);

        var popped = await Writer.ApplyAsync(Root, preview, pop: true, Token);
        Assert.Equal((StashEnd.Conflicts, 0), (popped.End, popped.Missing.Count));
        Assert.Null(popped.Undo);
        Assert.Equal(stash.Id, List());
        Assert.Equal("extra\n", Read("extra.txt"));
        var state = await Reader.ConflictsAsync(Root, Token);
        Assert.Equal((GitOperation.None, 1), (state!.Operation, state.Unresolved));
        await Refused("Resolve the conflicts first.", () => Writer.ApplyAsync(Root, preview, pop: true, Token));
        await Refused("Resolve the conflicts first.", () => Make());

        await Writer.ResolveAsync(Root, "a.txt", ConflictSide.Theirs, replaceEdits: false, Token);
        Assert.Equal("stashed\n2\n3\n4\n5\n", Read("a.txt"));
        Assert.Null(await Reader.ConflictsAsync(Root, Token));
        Assert.Equal(stash.Id, List());
    }

    [Fact]
    public async Task LocalChangesAndFilesInTheWayBlockItAndLoseNothing()
    {
        Write("a.txt", "stashed\n");
        Write("fresh.log", "from the stash\n");
        Git("add", "--force", "fresh.log");
        Write("extra.txt", "extra\n");
        await Make(untracked: true);

        Write("a.txt", "local\n");
        var preview = await Preview();
        Assert.Equal(["a.txt"], preview.Edited);
        await Refused("You have uncommitted changes in a.txt", () => Writer.ApplyAsync(Root, preview, pop: true, Token));
        Git("restore", "a.txt");

        // Git itself would write over the ignored one without a word.
        Write("fresh.log", "precious\n");
        Write("extra.txt", "precious\n");
        await Refused("changed since", () => Writer.ApplyAsync(Root, preview, pop: true, Token));
        preview = await Preview();
        Assert.Equal(["extra.txt", "fresh.log"], preview.InTheWay);
        await Refused("The stash would write over extra.txt, fresh.log", () => Writer.ApplyAsync(Root, preview, pop: true, Token));
        File.Delete(At("fresh.log"));
        File.Delete(At("extra.txt"));

        preview = await Preview();
        Commit("Moved", ("c.txt", "moved\n"));
        await Refused("changed since", () => Writer.ApplyAsync(Root, preview, pop: false, Token));
    }

    [Fact]
    public async Task StagedChangesThatCannotBeStagedAgainComeBackAnyway()
    {
        Write("a.txt", "staged\n2\n3\n4\n5\n");
        Git("add", "a.txt");
        await Make("Staged");
        // Git would take this out of the index and then fail.
        Write("c.txt", "mine\n");
        Git("add", "c.txt");
        var preview = await Preview();
        Assert.Equal((1, "you have staged other changes", null), (preview.Staged, preview.StagedProblem, preview.Blocked));
        Assert.Equal(StashEnd.Done, (await Writer.ApplyAsync(Root, preview, pop: false, Token)).End);
        Assert.Equal(" M a.txt\nM  c.txt", Git("status", "--porcelain"));

        // Staged on the way in, and changed next to it since.
        Git("commit", "--quiet", "-m", "Mine");
        Git("restore", "a.txt");
        Write("a.txt", "staged\nboth\n3\n4\n5\n");
        Git("commit", "--quiet", "-am", "Has it already, with more");
        Write("a.txt", "staged\nboth\n3\n4\nstashed\n");
        Git("add", "a.txt");
        await Make("Later");
        Commit("Between", ("a.txt", "staged\nboth\nx\n4\n5\n"));
        preview = await Preview();
        // A merge of the whole file works, but not Git's way of staging part of it again.
        Assert.Equal(("lines in or beside them have changed since", 0, false),
            (preview.StagedProblem, preview.Conflicts!.Count, preview.RestoresStaged));
    }

    [Fact]
    public async Task WhatWasStagedAndTakenBackCanStillBlockOnlyTheStaging()
    {
        // The index has a line that the file does not, so only the staged part meets the later commit.
        Write("a.txt", "staged\n2\n3\n4\n5\n");
        Git("add", "a.txt");
        Write("a.txt", "1\n2\n3\n4\n5\n");
        Write("b.txt", "stashed\n");
        await Make();
        Assert.Equal([("a.txt", "MM"), ("b.txt", ".M")],
            (await Reader.StashFilesAsync(Root, (await Stashes())[0], Token)).Select(file => (file.Path, file.Code)));
        var before = Everything();
        var applied = await Apply();
        Assert.Equal("MM a.txt\n M b.txt", Git("status", "--porcelain"));
        await Writer.UndoApplyAsync(Root, applied.Undo!, Token);
        Assert.Equal(before, Everything());

        Commit("Theirs", ("a.txt", "committed\n2\n3\n4\n5\n"));
        var preview = await Preview();
        Assert.Equal((1, "lines in or beside them have changed since"), (preview.Staged, preview.StagedProblem));
        Assert.Empty(preview.Conflicts!);
        Assert.Equal(StashEnd.Done, (await Writer.ApplyAsync(Root, preview, pop: true, Token)).End);
        Assert.Equal("M b.txt", Git("status", "--porcelain").Trim());
    }

    [Fact]
    public async Task WhatCannotBeStashedSafelyIsRefusedWithTheReason()
    {
        await Refused("There is nothing to stash.", () => Make(untracked: true));
        Write("extra.txt", "extra\n");
        await Refused("Include them", () => Make());

        // Another repository inside this one stays, and does not make an empty stash.
        File.Delete(At("extra.txt"));
        Directory.CreateDirectory(At("nested"));
        Git("-C", "nested", "init", "--quiet", "--template=");
        await Refused("inside this one", () => Make(untracked: true));

        Write("named.txt", "named\n");
        Git("add", "--intent-to-add", "named.txt");
        await Refused("Git cannot stash named.txt", () => Make());
        Git("rm", "--quiet", "--cached", "named.txt");

        // Git would delete the folder's file to bring back the one that had its name.
        Git("rm", "--quiet", "a.txt");
        Write("a.txt/precious.log", "precious\n");
        await Refused("a.txt/precious.log is still here", () => Make());
        Directory.Delete(At("a.txt"), recursive: true);
        Git("restore", "--staged", "--worktree", "a.txt");

        var scope = await Writer.PreviewStashAsync(Root, Token);
        Write("b.txt", "new since\n");
        await Refused("not the ones you were shown", () => Writer.StashAsync(Root, new(scope, false, ""), Token));

        Git("add", "b.txt");
        File.WriteAllText(At(".git/MERGE_HEAD"), Id("HEAD") + "\n");
        await Refused("Finish or abort the merge first.", () => Make());
        File.Delete(At(".git/MERGE_HEAD"));
        Git("reset", "--quiet", "--hard");
        Git("switch", "--quiet", "--orphan", "empty");
        Write("first.txt", "first\n");
        await Refused("There is no commit yet", () => Make(untracked: true));
    }

    [Fact]
    public async Task AStashThatGitCouldNotFinishSaysWhatIsWhere()
    {
        Write("a.txt", "stashed\n");
        // The stash is stored, and then the files cannot be cleared.
        var writer = Wrapped("""
            case "$*" in *"stash push"*) $git "$@"; $git stash apply --quiet; echo "disk is full" >&2; exit 1;; esac
            """);
        var made = await Make("Half", writer: writer);
        Assert.Equal((List(), 0, "disk is full"), (made.Stash!.Id, made.Missing.Count, made.Detail));
        Assert.Equal((false, "a.txt"), (made.Done, Assert.Single(made.Left)));
        Git("restore", "a.txt");

        // Nothing was stored, and nothing changed.
        Write("b.txt", "kept\n");
        var before = Everything();
        await Assert.ThrowsAsync<GitException>(() => Make(writer: Wrapped("""case "$*" in *"stash push"*) echo "no" >&2; exit 1;; esac""")));
        Assert.Equal(before, Everything());

        // Nothing was stored, but a file is gone.
        made = await Make(writer: Wrapped("""case "$*" in *"stash push"*) rm a.txt; exit 1;; esac"""));
        Assert.Null(made.Stash);
        Git("restore", "a.txt");

        // Saved without the untracked file that was asked for.
        Write("extra.txt", "extra\n");
        made = await Make(untracked: true, writer: Wrapped("""case "$*" in *"stash push"*) exec $git stash push --quiet;; esac"""));
        Assert.Equal((false, "extra.txt", "extra.txt"), (made.Done, Assert.Single(made.Missing), Assert.Single(made.Left)));
    }

    [Fact]
    public async Task APopThatFailsPartWayKeepsTheStash()
    {
        Write("a.txt", "stashed\n");
        Write("extra.txt", "extra\n");
        await Make(untracked: true);
        var preview = await Preview();
        var popped = await Wrapped("""case "$*" in *"stash apply"*) $git "$@"; rm extra.txt; echo "no room" >&2; exit 1;; esac""")
            .ApplyAsync(Root, preview, pop: true, Token);
        Assert.Equal((StashEnd.Partial, "extra.txt", "no room"), (popped.End, Assert.Single(popped.Missing), popped.Detail));
        Assert.Equal(preview.Stash.Id, List());
        Git("restore", "a.txt");

        await Assert.ThrowsAsync<GitException>(() => Wrapped("""case "$*" in *"stash apply"*) exit 1;; esac""")
            .ApplyAsync(Root, preview, pop: true, Token));
        Assert.Equal(preview.Stash.Id, List());

        popped = await Wrapped("""case "$*" in *"stash drop"*) echo "locked" >&2; exit 1;; esac""").ApplyAsync(Root, preview, pop: true, Token);
        Assert.Equal((StashEnd.Kept, "locked", preview.Stash.Id), (popped.End, popped.Detail, List()));
    }

    [Fact]
    public async Task WhatCannotBeCheckedAfterwardsIsNotCalledUnchanged()
    {
        Write("a.txt", "stashed\n");
        // Git works, and from then on no longer lists the stashes.
        const string deaf = """
            case "$*" in *"stash list"*) [ -e .git/ran ] && exit 1;; *"stash push"*|*"stash apply"*) $git "$@"; touch .git/ran; exit 0;; *"ls-files"*) [ -e .git/ran ] && exit 1;; esac
            """;
        Assert.True((await Make(writer: Wrapped(deaf))).Unchecked);
        File.Delete(At(".git/ran"));
        var id = List();
        var popped = await Wrapped(deaf).ApplyAsync(Root, await Preview(), pop: true, Token);
        Assert.Equal((StashEnd.Unchecked, id, "stashed\n"), (popped.End, List(), Read("a.txt")));
    }

    [Fact]
    public async Task AStashDroppedInThePlaceOfAnotherIsPutBack()
    {
        Write("a.txt", "stashed\n");
        await Make("Mine");
        var mine = List();
        // Another program makes a stash between the last look at the list and the drop.
        var writer = Wrapped("""
            case "$*" in *"stash drop"*) echo theirs > c.txt; $git -c user.name=x -c user.email=x@example.invalid stash push --quiet -m Theirs -- c.txt; $git rev-parse stash@{0} > .git/theirs;; esac
            """);
        var popped = await writer.ApplyAsync(Root, await Preview(), pop: true, Token);
        Assert.Equal(StashEnd.Kept, popped.End);
        Assert.Contains("put back", popped.Detail);
        Assert.Equal([Read(".git/theirs").Trim(), mine], List().Split('\n'));
        Assert.Equal("stash@{0}: On main: Theirs", Git("stash", "list").Split('\n')[0]);
    }

    [Fact]
    public async Task SubmodulesStayAndLinkedWorktreesShareTheList()
    {
        Directory.CreateDirectory(At("sub"));
        Git("-C", "sub", "init", "--quiet", "--template=", "--object-format=" + Git("rev-parse", "--show-object-format"));
        Git("-C", "sub", "-c", "user.name=x", "-c", "user.email=x@example.invalid", "commit", "--quiet", "--allow-empty", "-m", "One");
        Git("-c", "advice.addEmbeddedRepo=false", "add", "sub");
        Git("commit", "--quiet", "-m", "Submodule");
        Git("-C", "sub", "-c", "user.name=x", "-c", "user.email=x@example.invalid", "commit", "--quiet", "--allow-empty", "-m", "Two");
        var at = Git("-C", "sub", "rev-parse", "HEAD");
        await Refused("Git does not stash changes to submodules", () => Make());
        Write("a.txt", "stashed\n");
        Assert.Equal(["sub"], (await Writer.PreviewStashAsync(Root, Token)).Left);
        Assert.True((await Make("Beside a submodule")).Done);
        Assert.Equal(at, Git("-C", "sub", "rev-parse", "HEAD"));
        Assert.Equal("M sub", Git("status", "--porcelain").Trim());

        Git("worktree", "add", "--quiet", "-b", "other", ".git/linked");
        var linked = new Repository(At(".git/linked"));
        var stash = Assert.Single((await Reader.RefsAsync(linked, Token)).StashEntries);
        var preview = await Writer.PreviewApplyAsync(linked, stash, Token);
        Assert.Equal("other", preview.Status.Branch);
        Assert.Equal(StashEnd.Done, (await Writer.ApplyAsync(linked, preview, pop: true, Token)).End);
        Assert.Equal(("", "stashed\n"), (List(), Read(".git/linked/a.txt")));
        Assert.Equal("1\n2\n3\n4\n5\n", Read("a.txt"));
    }

    [Fact]
    public async Task OtherObjectFormatsDetachedHeadsAndForeignEntriesAreRead()
    {
        // Git objects can be read-only on Windows.
        foreach (var file in Directory.EnumerateFiles(At(".git"), "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(At(".git"), recursive: true);
        Git("init", "--quiet", "--initial-branch=main", "--object-format=sha256", "--template=");
        Configure();
        Git("add", "--all");
        Git("commit", "--quiet", "-m", "Base");
        Git("switch", "--quiet", "--detach");
        Write("a.txt", "stashed\n");
        Write("b.txt", "staged\n");
        Git("add", "b.txt");
        Write("extra.txt", "extra\n");
        var before = Everything();
        // Some versions of Git cannot do this, and then leave everything alone.
        try
        {
            Assert.True((await Make("With all", untracked: true)).Done);
            Assert.Equal(StashEnd.Done, (await Apply(pop: true)).End);
        }
        catch (RefusedException ex)
        {
            Assert.Contains("SHA-256", ex.Message);
        }
        Assert.Equal(before, Everything());
        var made = await Make("--Detached: with a colon");
        Assert.True(made.Done);
        Assert.Equal("?? extra.txt", Git("status", "--porcelain"));
        Assert.Equal((64, null, "--Detached: with a colon"), (made.Stash!.Id.Length, made.Stash.Branch, made.Stash.Title));

        // Anything can be put in the list by hand.
        Git("update-ref", "-m", "By hand", "refs/stash", Id("HEAD"));
        var stashes = await Stashes();
        Assert.Equal((2, null), (stashes.Count, stashes[0].Index));
        await Refused("not made by git stash", () => Preview(stashes[0]));
        var popped = await Apply(pop: true, stashes[1]);
        Assert.Equal((StashEnd.Done, Id("HEAD")), (popped.End, List()));
        Assert.Equal(" M a.txt\nM  b.txt\n?? extra.txt", Git("status", "--porcelain"));
    }
}
