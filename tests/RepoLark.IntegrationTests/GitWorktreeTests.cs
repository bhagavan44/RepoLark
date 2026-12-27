using System.Security.Cryptography;
using RepoLark.Core;
using RepoLark.Git;
using RepoLark.Infrastructure;
using RepoLark.Tests;

namespace RepoLark.IntegrationTests;

// Making, removing and clearing working trees with a real Git.
public sealed class GitWorktreeTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("RepoLark-worktrees-");
    private static readonly string Git = GitReader.Discover() ?? throw new InvalidOperationException("Git is needed.");
    private static GitReader Reader => new(Git);
    private static GitWriter Writer => new(Git);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Main => Path.Combine(_root.FullName, "orchard");
    private string Common => Path.Combine(Main, ".git");
    private Repository Repository => new(Main);
    // As the app writes paths, also for names with "/" in them.
    private string At(string name) => Path.GetFullPath(Path.Combine(_root.FullName, name));

    public void Dispose()
    {
        // Git objects can be read-only on Windows.
        if (OperatingSystem.IsWindows())
            foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _root.Delete(recursive: true);
    }

    private static string Run(string folder, params string[] arguments) => Run(folder, 0, arguments);

    private static string Run(string folder, int expected, params string[] arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Git) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.Ordinal)).ToArray()) start.Environment.Remove(key);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync(Token);
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == expected, errors.Result);
        return output.TrimEnd('\r', '\n');
    }

    private string Prepare(string format = "sha1")
    {
        Directory.CreateDirectory(Main);
        Run(Main, "init", "--quiet", "--initial-branch=main", "--object-format=" + format);
        foreach (var (key, value) in new[] { ("user.name", "Test"), ("user.email", "test@example.invalid"), ("commit.gpgsign", "false"), ("core.autocrlf", "false") })
            Run(Main, "config", key, value);
        File.WriteAllText(Path.Combine(Main, "readme.txt"), "apples\n");
        File.WriteAllText(Path.Combine(Main, ".gitignore"), "*.log\nbuild/\n");
        Run(Main, "add", "--all");
        Run(Main, "commit", "--quiet", "-m", "Plant");
        Run(Main, "branch", "feature/login");
        return Run(Main, "rev-parse", "HEAD");
    }

    private WorktreeRequest Request(string folder, string branch, string commit, bool create = false) => new(Folder(folder), branch, commit)
    {
        NewFrom = create ? new(commit) : null, Check = trees => WorktreeFolder.Require(folder, Common, trees)
    };

    private Repository Folder(string path) => WorktreeFolder.Open(path, Common);

    private async Task<Worktree> AddAsync(string name, string branch = "feature/login") =>
        (await Writer.AddWorktreeAsync(Repository, Request(At(name), branch, Run(Main, "rev-parse", branch)), Token)).Worktree;

    private async Task<RemovedWorktree> RemoveAsync(string path, bool ignoredToo = false) =>
        await Writer.RemoveWorktreeAsync(Repository, Folder(path), await PreviewAsync(path), ignoredToo, Token);

    private Task<WorktreeRemoval> PreviewAsync(string path) => Writer.PreviewRemoveWorktreeAsync(Repository, Folder(path), Token);

    private string[] Listed() => Run(Main, "worktree", "list", "--porcelain", "-z").Split('\0').Where(line => line.StartsWith("worktree ", StringComparison.Ordinal))
        .Select(line => MacPaths.Short(Path.GetFullPath(line["worktree ".Length..]))).ToArray(); // Git writes "/" on every system.

    // Every file under the folder, byte for byte.
    private static Dictionary<string, string> Files(string folder, params string[] except) => Directory.GetFiles(folder, "*", new EnumerationOptions
            { RecurseSubdirectories = true, AttributesToSkip = 0 })
        .Select(file => Path.GetRelativePath(folder, file)).Where(file => !except.Any(part => file.StartsWith(part, StringComparison.Ordinal)))
        .ToDictionary(file => file, file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, file)))));

    [Fact]
    public async Task TheListTellsWhatEachWorktreeIs()
    {
        var head = Prepare();
        Run(Main, "worktree", "add", "--quiet", At("locked"), "feature/login");
        Run(Main, "worktree", "lock", "--reason", "on a\nstick", At("locked"));
        Run(Main, "worktree", "add", "--quiet", "--detach", At("gone"));
        Run(Main, "worktree", "add", "--quiet", "--detach", At("RepoLark-merge-0123456789abcdef0123456789abcdef"));
        Directory.Delete(At("gone"), recursive: true);

        var trees = (await Reader.WorktreesAsync(new(At("locked")), Token)).ToDictionary(tree => tree.Name);
        Assert.Equal(4, trees.Count);
        Assert.Equal(new(Main) { IsMain = true, Head = head, Branch = "refs/heads/main" }, trees["orchard"]);
        Assert.Equal(new(At("locked")) { IsCurrent = true, IsLocked = true, LockReason = "on a\nstick", Head = head, Branch = "refs/heads/feature/login" }, trees["locked"]);
        Assert.Equal(new(At("gone")) { IsMissing = true, Head = head }, trees["gone"]);
        Assert.True(trees["RepoLark-merge-0123456789abcdef0123456789abcdef"].IsTemporary);
    }

    [Fact]
    public void AListThatIsNotCertainIsRejected()
    {
        const string id = "0123456789012345678901234567890123456789";
        // A full path on this system, as Git writes it.
        var root = OperatingSystem.IsWindows() ? "C:/" : "/";
        var good = $"worktree {root}a\nHEAD {id}\nbranch refs/heads/main\n\nworktree {root}b c\nHEAD {new string('0', 40)}\nbranch refs/heads/new\nlocked\nprunable gone\n\n";
        var trees = GitReader.ParseWorktrees(good, '\n');
        Assert.Equal([new(Path.GetFullPath(root + "a")) { IsMain = true, Head = id, Branch = "refs/heads/main" },
            new(Path.GetFullPath(root + "b c")) { Branch = "refs/heads/new", IsLocked = true, IsMissing = true }], trees);
        Assert.Equal(trees, GitReader.ParseWorktrees(good.Replace('\n', '\0'), '\0'));

        foreach (var bad in new[]
                 {
                     // A path with a line break in it, and one that pretends to be another entry.
                     $"worktree {root}a\nb\nHEAD {id}\ndetached\n\n", $"worktree {root}a\n\nworktree {root}b\nHEAD {id}\ndetached\n\n",
                     $"worktree {root}a\nHEAD {id}\ndetached\nsomething new\n\n", $"worktree a\nHEAD {id}\ndetached\n\n", $"worktree {root}a\nHEAD {id}\ndetached\n", ""
                 })
            Assert.Throws<InvalidDataException>(() => GitReader.ParseWorktrees(bad, '\n'));
    }

    // Git, with a script that runs first and can take over.
    private string Wrapped(string first)
    {
        var path = At("git-" + Guid.NewGuid().ToString("N"));
        ShellScript.Write(path, $"{first}\nexec '{Git}' \"$@\"");
        return path;
    }

    [Fact]
    public async Task AnOlderGitIsReadByLinesAndItsLocksFromItsFiles()
    {
        if (OperatingSystem.IsWindows()) return;
        Prepare();
        await AddAsync("on a stick");
        Run(Main, "worktree", "lock", "--reason", "away", At("on a stick"));
        // Without -z, and without a word about locks.
        var old = Wrapped($"case \"$*\" in *porcelain*-z) exit 129;; *porcelain) '{Git}' \"$@\" | grep -v ^locked; exit;; esac");
        var trees = await new GitReader(old).WorktreesAsync(Repository, Token);
        Assert.Equal(await Reader.WorktreesAsync(Repository, Token), trees);
        Assert.Equal((true, "away"), (trees[1].IsLocked, trees[1].LockReason));
        Run(Main, "worktree", "add", "--quiet", "--detach", At("two\nlines"));
        await Assert.ThrowsAsync<InvalidDataException>(() => new GitReader(old).WorktreesAsync(Repository, Token));
    }

    [Fact]
    public async Task ARemovalThatGitDoesNotFinishIsToldAsItIs()
    {
        if (OperatingSystem.IsWindows()) return;
        Prepare();
        var tree = At("detached");
        Run(Main, "worktree", "add", "--quiet", "--detach", tree);
        Run(tree, "commit", "--quiet", "--allow-empty", "-m", "Loose");
        var preview = await PreviewAsync(tree);
        const string removing = "case \"$*\" in *'worktree remove'*)";
        var refusing = new GitWriter(Wrapped(removing + " echo no >&2; exit 1;; esac"));
        Assert.Equal("no", (await Assert.ThrowsAsync<GitException>(() => refusing.RemoveWorktreeAsync(Repository, Folder(tree), preview, false, Token))).Detail);
        // Nothing left the worktree, so nothing needs to be kept.
        Assert.Empty(await Reader.KeptAsync(Repository, Token));
        Assert.Contains(tree, Listed());

        var halfway = new GitWriter(Wrapped(removing + $" rm -r '{Common}/worktrees/detached'; echo busy >&2; exit 1;; esac"));
        var removed = await halfway.RemoveWorktreeAsync(Repository, Folder(tree), preview, false, Token);
        Assert.Equal((true, "busy", preview.Stranded!.Tip.Id), (removed.FolderLeft, removed.Detail, removed.Kept!.Commit));
    }

    [Theory]
    [InlineData("orchard feature")]
    [InlineData("it's \"quoted\" $(x); & more")]
    [InlineData("-obst garten-ä-果樹園")]
    [InlineData("--force")]
    public async Task AnyFolderNameWorksForBothWays(string name)
    {
        if (OperatingSystem.IsWindows() && name.Contains('"')) return;
        var head = Prepare();
        var added = await Writer.AddWorktreeAsync(Repository, Request(At(name), "feature/login", head), Token);
        Assert.Equal((At(name), "feature/login", head), (added.Worktree.Path, added.Worktree.BranchName, added.Worktree.Head));
        Assert.Equal((null, false), (added.Problem, added.FilesDiffer));
        Assert.Equal("apples\n", File.ReadAllText(Path.Combine(At(name), "readme.txt")));
        Assert.Equal(Common, RepositoryInspector.Locate(At(name))!.CommonDirectory);

        await RemoveAsync(At(name));
        Assert.False(Path.Exists(At(name)));
        Assert.Equal([Main], Listed());
        Assert.Equal(head, Run(Main, "rev-parse", "feature/login"));
    }

    [Fact]
    public async Task ALineBreakInAPathIsListedAndRemovedButNotMade()
    {
        if (OperatingSystem.IsWindows()) return;
        var head = Prepare();
        var path = At("two\nlines");
        await Assert.ThrowsAsync<InvalidDataException>(() => Writer.AddWorktreeAsync(Repository, Request(path, "feature/login", head), Token));
        Run(Main, "worktree", "add", "--quiet", path, "feature/login");
        Assert.Equal(path, (await Reader.WorktreesAsync(Repository, Token))[1].Path);
        await RemoveAsync(path);
        Assert.Equal([Main], Listed());
    }

    [Fact]
    public async Task ANewBranchStartsAtTheReviewedCommitAndCanFollowARemoteOne()
    {
        var head = Prepare();
        Run(Main, "remote", "add", "origin", "https://example.invalid/orchard.git");
        Run(Main, "update-ref", "refs/remotes/origin/review", head);
        var added = await Writer.AddWorktreeAsync(Repository, Request(At("review"), "review", head) with
            { NewFrom = new(head, "refs/remotes/origin/review"), Follow = true }, Token);
        Assert.True(added.Follows);
        Assert.Equal("origin/review", Run(At("review"), "rev-parse", "--abbrev-ref", "@{upstream}"));

        added = await Writer.AddWorktreeAsync(Repository, Request(At("plain"), "plain", head) with { NewFrom = new(head, "refs/remotes/origin/review") }, Token);
        Assert.False(added.Follows);
        Run(Main, 1, "config", "branch.plain.remote");

        // The start moved since it was reviewed.
        Run(Main, "commit", "--quiet", "--allow-empty", "-m", "Water");
        Run(Main, "update-ref", "refs/remotes/origin/review", "main");
        await Assert.ThrowsAsync<RefusedException>(() => Writer.AddWorktreeAsync(Repository, Request(At("late"), "late", head) with
            { NewFrom = new(head, "refs/remotes/origin/review") }, Token));
        Run(Main, 1, "rev-parse", "--quiet", "--verify", "refs/heads/late");
        Assert.False(Path.Exists(At("late")));
    }

    [Fact]
    public async Task OneBranchIsNeverInTwoWorktrees()
    {
        var head = Prepare();
        await AddAsync("first");
        foreach (var branch in new[] { "main", "feature/login" })
        {
            var refused = await Assert.ThrowsAsync<RefusedException>(() => Writer.AddWorktreeAsync(Repository, Request(At("second"), branch, head), Token));
            Assert.StartsWith($"{branch} is checked out in ", refused.Message);
        }
        // A rebase still needs its branch, although nothing is on it.
        Run(At("first"), "commit", "--quiet", "--allow-empty", "-m", "Prune");
        Run(At("first"), "-c", "sequence.editor=sed -i.bak s/pick/edit/", "rebase", "--quiet", "-i", "--keep-empty", "HEAD~1");
        await Assert.ThrowsAsync<RefusedException>(() => Writer.AddWorktreeAsync(Repository,
            Request(At("second"), "feature/login", Run(Main, "rev-parse", "feature/login")), Token));
        Assert.False(Path.Exists(At("second")));
        Assert.Equal([Main, At("first")], Listed());
    }

    [Fact]
    public async Task WhoeverIsSecondInAParallelCreationLeavesNothingBehind()
    {
        var head = Prepare();
        // Another Git takes the branch, or makes one by the same name, after everything was checked.
        var late = Request(At("mine"), "feature/login", head) with { Check = _ => Run(Main, "worktree", "add", "--quiet", At("theirs"), "feature/login") };
        await Assert.ThrowsAsync<GitException>(() => Writer.AddWorktreeAsync(Repository, late, Token));
        Assert.False(Path.Exists(At("mine")));
        late = Request(At("mine"), "new", head, create: true) with { Check = _ => Run(Main, "branch", "new", head) };
        await Assert.ThrowsAsync<GitException>(() => Writer.AddWorktreeAsync(Repository, late, Token));
        Assert.False(Path.Exists(At("mine")));
        // The branch of the other one stays, although it is at the very same commit.
        Assert.Equal(head, Run(Main, "rev-parse", "refs/heads/new"));
        Assert.Equal([Main, At("theirs")], Listed());

        var tries = Enumerable.Range(0, 4).Select(async i =>
        {
            try { return (await Writer.AddWorktreeAsync(Repository, Request(At("try" + i), "race", head, create: true), Token)).Worktree.Path; }
            catch (IOException) { return null; }
        });
        var won = Assert.Single(await Task.WhenAll(tries), path => path != null);
        Assert.Equal([Main, At("theirs"), won!], Listed());
        Assert.Equal([won!], Enumerable.Range(0, 4).Select(i => At("try" + i)).Where(Path.Exists));
    }

    [Fact]
    public async Task AFailureTakesBackTheNewBranchAndFolderOnly()
    {
        if (OperatingSystem.IsWindows()) return;
        var head = Prepare();
        // A filter that fails stops the checkout half way.
        File.WriteAllText(Path.Combine(Main, ".gitattributes"), "readme.txt filter=broken\n");
        Run(Main, "add", "--all");
        Run(Main, "commit", "--quiet", "-m", "Break");
        Run(Main, "config", "filter.broken.smudge", "false");
        Run(Main, "config", "filter.broken.required", "true");
        head = Run(Main, "rev-parse", "HEAD");
        var before = Run(Main, "for-each-ref");
        await Assert.ThrowsAsync<GitException>(() => Writer.AddWorktreeAsync(Repository, Request(At("new"), "new", head, create: true), Token));
        Assert.False(Path.Exists(At("new")));
        Assert.Equal(before, Run(Main, "for-each-ref"));
        Assert.Equal([Main], Listed());

        // Where RepoLark cannot write, Git does not even start.
        Run(Main, "config", "filter.broken.required", "false");
        if (Environment.UserName == "root") return;
        var closed = Directory.CreateDirectory(At("closed")).FullName;
        File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                Writer.AddWorktreeAsync(Repository, Request(Path.Combine(closed, "new"), "new", head, create: true), Token));
        }
        finally { File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        Assert.Equal(before, Run(Main, "for-each-ref"));
    }

    [Fact]
    public async Task ARefusingHookIsToldAndTheWorktreeStays()
    {
        if (OperatingSystem.IsWindows()) return;
        var head = Prepare();
        ShellScript.Write(Path.Combine(Common, "hooks", "post-checkout"), "echo no frost please >&2\necho changed > readme.txt\nexit 3");
        var added = await Writer.AddWorktreeAsync(Repository, Request(At("new"), "new", head, create: true), Token);
        Assert.Contains("no frost please", added.Problem);
        Assert.True(added.FilesDiffer);
        Assert.Equal(head, Run(At("new"), "rev-parse", "refs/heads/new"));

        // Hooks in a folder that is not in the new worktree run all the same.
        File.Delete(Path.Combine(Common, "hooks", "post-checkout"));
        Directory.CreateDirectory(Path.Combine(Main, "build"));
        ShellScript.Write(Path.Combine(Main, "build", "post-checkout"), "echo from build >&2\nexit 1");
        Run(Main, "config", "core.hooksPath", "build");
        Assert.Contains("from build", (await Writer.AddWorktreeAsync(Repository, Request(At("other"), "other", head, create: true), Token)).Problem);
    }

    [Fact]
    public async Task ACancelBeforeGitStartsChangesNothingAndLaterOnesAreTooLate()
    {
        if (OperatingSystem.IsWindows()) return;
        var head = Prepare();
        using var stop = new CancellationTokenSource();
        var request = Request(At("new"), "new", head, create: true) with { Check = _ => stop.Cancel() };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Writer.AddWorktreeAsync(Repository, request, stop.Token));
        Assert.False(Path.Exists(At("new")));
        Run(Main, 1, "rev-parse", "--quiet", "--verify", "refs/heads/new");

        // The hook runs once Git is under way. A stop then would leave a worktree nobody was told about.
        using var late = new CancellationTokenSource();
        var mark = At("running");
        ShellScript.Write(Path.Combine(Common, "hooks", "post-checkout"), $"touch '{mark}'\nsleep 1");
        var adding = Writer.AddWorktreeAsync(Repository, Request(At("new"), "new", head, create: true), late.Token);
        while (!File.Exists(mark) && !adding.IsCompleted) await Task.Delay(10, Token);
        await late.CancelAsync();
        Assert.Equal((At("new"), null), ((await adding).Worktree.Path, (await adding).Problem));
        Assert.Equal("", Run(At("new"), "status", "--porcelain"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await Writer.RemoveWorktreeAsync(Repository, Folder(At("new")), await PreviewAsync(At("new")), false, late.Token));
        Assert.True(File.Exists(Path.Combine(At("new"), "readme.txt")));
    }

    [Fact]
    public async Task OnlyAFolderThatIsFreeAndOutsideIsTaken()
    {
        Prepare();
        await AddAsync("linked");
        var trees = await Reader.WorktreesAsync(Repository, Token);
        string? Problem(string path) => WorktreeFolder.Problem(path, Common, trees);
        Assert.Null(Problem(At("free")));
        Directory.CreateDirectory(At("empty"));
        Assert.Null(Problem(At("empty")));
        Assert.Contains("full path", Problem("free"));
        Assert.Contains("There is no folder", Problem(At("a/b")));
        Assert.Contains("own Git folder", Problem(Path.Combine(Common, "tree")));
        Assert.Contains("inside the worktree", Problem(Path.Combine(Main, "tree")));
        Assert.Contains("inside the worktree", Problem(Path.Combine(At("linked"), "tree")));
        Assert.Contains("already a worktree", Problem(At("linked")));
        Assert.Contains("a character", Problem(At("a\nb")));
        Assert.Contains("too long", Problem(At(new string('a', 300))));
        File.WriteAllText(At("empty/.hidden"), "");
        Assert.Contains("not empty", Problem(At("empty")));
        Assert.Contains("is a file", Problem(At("empty/.hidden")));
        Run(_root.FullName, "init", "--quiet", "other");
        Assert.Contains("inside the repository at", Problem(At("other/tree")));
        Run(_root.FullName, "init", "--quiet", "--bare", "bare.git");
        Assert.Contains("inside the repository at", Problem(At("bare.git/tree")));
        if (OperatingSystem.IsWindows()) return;
        File.CreateSymbolicLink(At("link"), Main);
        Assert.Contains("a link", Problem(At("link")));
        Assert.Contains("inside the worktree", Problem(At("link/tree")));
        File.CreateSymbolicLink(At("dangling"), At("nowhere"));
        Assert.Contains("a link", Problem(At("dangling")));
        // A folder that became a link after the review is not followed.
        Directory.CreateDirectory(At("place"));
        File.CreateSymbolicLink(At("moved"), At("place"));
        Assert.Throws<RepositoryRefusedException>(() => WorktreeFolder.Require(At("moved/tree"), Common, trees));
        Assert.Equal(At("orchard-feature-login"), WorktreeFolder.Propose(trees, Common, "feature/login"));
        Directory.CreateDirectory(At("orchard-feature-login"));
        Assert.Equal(At("orchard-feature-login-2"), WorktreeFolder.Propose(trees, Common, "feature/login"));
    }

    [Fact]
    public async Task RemovingACleanWorktreeLeavesEverythingElseByteForByte()
    {
        Prepare();
        Run(Main, "tag", "v1");
        File.WriteAllText(Path.Combine(Main, "readme.txt"), "stashed\n");
        Run(Main, "stash", "--quiet");
        var kept = At("kept");
        Run(Main, "worktree", "add", "--quiet", "-b", "kept", kept);
        foreach (var place in new[] { Main, kept })
        {
            File.WriteAllText(Path.Combine(place, "readme.txt"), "staged\n");
            Run(place, "add", "--all");
            File.WriteAllText(Path.Combine(place, "readme.txt"), "edited\n");
            File.WriteAllText(Path.Combine(place, "notes.txt"), "mine\n");
        }
        await AddAsync("disposable");
        var id = Path.GetFileName(RepositoryInspector.Locate(At("disposable"))!.GitDirectory);
        var store = await SqliteWorkspaceStore.OpenAsync(At("workspace.db"), Token);
        DraftKey Key(string path) => RepositoryInspector.Locate(path)! is var target ? new(target, DirectoryAge.Of(target.GitDirectory)) : null!;
        var drafts = new[] { Main, kept }.ToDictionary(Key, path => new CommitDraft(Guid.NewGuid(), "Draft of " + path, null, "fix"));
        foreach (var (key, draft) in drafts) await store.SaveDraftAsync(key, draft);
        var refs = Run(Main, "for-each-ref");
        var (main, other) = (Files(Main, Path.Combine(".git", "worktrees", id)), Files(kept));

        var preview = await PreviewAsync(At("disposable"));
        Assert.Equal((null, null, 0), (preview.Blocked, preview.Stranded, preview.Ignored.Count));
        var removed = await RemoveAsync(At("disposable"));
        Assert.Equal(new(null), removed);
        Assert.False(Path.Exists(At("disposable")));
        Assert.Equal([Main, kept], Listed());
        Assert.Equal(main, Files(Main));
        Assert.Equal(other, Files(kept));
        Assert.Equal(refs, Run(Main, "for-each-ref"));
        foreach (var (key, draft) in drafts) Assert.Equal(draft, await store.ReadDraftAsync(key));
        await store.FlushAsync();
    }

    [Fact]
    public async Task WhateverCouldBeLostBlocksTheRemoval()
    {
        Prepare();
        var tree = At("linked");
        await AddAsync("linked");
        async Task BlockedAsync(string why, string? path = null)
        {
            var preview = await PreviewAsync(path ?? tree);
            Assert.Contains(why, preview.Blocked);
            await Assert.ThrowsAsync<RefusedException>(() => Writer.RemoveWorktreeAsync(Repository, Folder(path ?? tree), preview, true, Token));
            Assert.Contains(path ?? tree, Listed());
        }
        await BlockedAsync("main worktree", Main);
        Assert.Contains("you are in", (await Writer.PreviewRemoveWorktreeAsync(new(tree), Folder(tree), Token)).Blocked);

        File.WriteAllText(Path.Combine(tree, "readme.txt"), "edited\n");
        await BlockedAsync("in no commit: readme.txt");
        Run(tree, "add", "--all");
        await BlockedAsync("in no commit: readme.txt");
        Run(tree, "reset", "--quiet", "--hard");
        // The setting that hides new files does not hide them here.
        Run(Main, "config", "status.showUntrackedFiles", "no");
        File.WriteAllText(Path.Combine(tree, "new file.txt"), "new\n");
        await BlockedAsync("in no commit: new file.txt");
        File.Delete(Path.Combine(tree, "new file.txt"));
        Run(tree, "update-index", "--assume-unchanged", "readme.txt");
        await BlockedAsync("told not to look at readme.txt");
        Run(tree, "update-index", "--no-assume-unchanged", "readme.txt");
        Run(Main, "worktree", "lock", tree);
        await BlockedAsync("locked");
        Run(Main, "worktree", "unlock", tree);
        Run(tree, "bisect", "start");
        await BlockedAsync("bisect");
        Run(tree, "bisect", "reset");
        Run(tree, "commit", "--quiet", "--allow-empty", "-m", "Prune");
        Run(tree, "-c", "sequence.editor=sed -i.bak s/pick/edit/", "rebase", "--quiet", "-i", "--keep-empty", "HEAD~1");
        await BlockedAsync("rebase");
        Run(tree, "rebase", "--abort");
        var inner = Path.Combine(tree, "build", "inner");
        Run(Main, "worktree", "add", "--quiet", "--detach", inner);
        await BlockedAsync("is inside this one");
        Run(Main, "worktree", "remove", inner);
        Run(tree, "init", "--quiet", Path.Combine("build", "deep", "repo"));
        await BlockedAsync("another repository in build");
        Directory.Delete(Path.Combine(tree, "build"), recursive: true);
        // Another repository took its place.
        var git = File.ReadAllText(Path.Combine(tree, ".git"));
        File.Delete(Path.Combine(tree, ".git"));
        Run(tree, "init", "--quiet");
        await BlockedAsync("belongs to another repository");
        Directory.Delete(Path.Combine(tree, ".git"), recursive: true);
        File.WriteAllText(Path.Combine(tree, ".git"), git);
        Run(tree, "update-index", "--add", "--cacheinfo", "160000," + Run(Main, "rev-parse", "HEAD") + ",sub");
        Run(tree, "commit", "--quiet", "-m", "Add a submodule");
        Directory.CreateDirectory(Path.Combine(tree, "sub"));
        await BlockedAsync("submodules");
        Run(tree, "reset", "--quiet", "--hard", "HEAD~1");

        await RemoveAsync(tree);
        Assert.Equal([Main], Listed());
    }

    [Fact]
    public async Task IgnoredFilesGoOnlyWhenTheyWereNamed()
    {
        Prepare();
        await AddAsync("linked");
        var tree = At("linked");
        Directory.CreateDirectory(Path.Combine(tree, "build"));
        File.WriteAllText(Path.Combine(tree, "build", "out"), "");
        File.WriteAllText(Path.Combine(tree, "keys.log"), "");
        var preview = await PreviewAsync(tree);
        Assert.Equal((null, "build/ keys.log"), (preview.Blocked, string.Join(' ', preview.Ignored)));
        await Assert.ThrowsAsync<RefusedException>(() => Writer.RemoveWorktreeAsync(Repository, Folder(tree), preview, false, Token));
        // One more than was reviewed.
        File.WriteAllText(Path.Combine(tree, "late.log"), "");
        await Assert.ThrowsAsync<RefusedException>(() => Writer.RemoveWorktreeAsync(Repository, Folder(tree), preview, true, Token));
        Assert.True(File.Exists(Path.Combine(tree, "late.log")));
        await RemoveAsync(tree, ignoredToo: true);
        Assert.False(Path.Exists(tree));
    }

    [Fact]
    public async Task CommitsThatOnlyTheWorktreeLeadsToAreKept()
    {
        var head = Prepare();
        var tree = At("detached");
        Run(Main, "worktree", "add", "--quiet", "--detach", tree);
        Assert.Null((await PreviewAsync(tree)).Stranded);
        foreach (var message in new[] { "One", "Two" }) Run(tree, "commit", "--quiet", "--allow-empty", "-m", message);
        var tip = Run(tree, "rev-parse", "HEAD");
        var preview = await PreviewAsync(tree);
        Assert.Equal((tip, "Two", 2), (preview.Stranded!.Tip.Id, preview.Stranded.Tip.Subject, preview.Stranded.Count));

        var removed = await RemoveAsync(tree);
        Assert.Equal((tip, RecoveryKind.Worktree), (removed.Kept!.Commit, removed.Kept.Kind));
        Run(Main, "reflog", "expire", "--expire=now", "--all");
        Run(Main, "gc", "--quiet", "--prune=now");
        Assert.Equal(tip, Run(Main, "rev-parse", "--verify", removed.Kept.Name + "^{commit}"));
        Assert.Equal(head, Run(Main, "rev-parse", "main"));
    }

    [Fact]
    public async Task OnlyTheReviewedMissingEntriesAreCleared()
    {
        Prepare();
        foreach (var name in new[] { "gone", "later", "locked", "moved", "loose" }) Run(Main, "worktree", "add", "--quiet", "--detach", At(name));
        Run(At("loose"), "commit", "--quiet", "--allow-empty", "-m", "Loose");
        var loose = Run(At("loose"), "rev-parse", "HEAD");
        Run(Main, "worktree", "lock", At("locked"));
        foreach (var name in new[] { "gone", "locked", "loose" }) Directory.Delete(At(name), recursive: true);
        Directory.Move(At("moved"), At("elsewhere"));
        var reviewed = await Writer.MissingWorktreesAsync(Repository, Token);
        Assert.Equal(new[] { "gone", "loose", "moved" }.Select(At), reviewed.Select(entry => entry.Worktree.Path).Order());
        Assert.Equal(loose, reviewed.Single(entry => entry.Stranded != null).Stranded!.Tip.Id);
        // It says where it went, and Git finds it again once it is told.
        Assert.Contains("clear missing entries", (await PreviewAsync(At("moved"))).Blocked);
        Run(At("elsewhere"), "worktree", "repair");
        await Assert.ThrowsAsync<RefusedException>(() => Writer.ClearWorktreesAsync(Repository, reviewed, Token));
        Assert.Equal(6, Listed().Length);

        // One more went missing after the review. It is not touched, and neither is the locked one.
        reviewed = await Writer.MissingWorktreesAsync(Repository, Token);
        Directory.Delete(At("later"), recursive: true);
        var cleared = await Writer.ClearWorktreesAsync(Repository, reviewed, Token);
        Assert.Equal((2, 1, null), (cleared.Cleared.Count, cleared.Kept, cleared.Problem));
        Assert.Equal(new[] { Main, At("elsewhere"), At("later"), At("locked") }.Order(), Listed().Order());
        Assert.Equal(loose, (await Reader.KeptAsync(Repository, Token)).Single().Ref.Commit);

        // A folder that is there again is no missing entry any more.
        reviewed = await Writer.MissingWorktreesAsync(Repository, Token);
        Directory.CreateDirectory(At("later"));
        await Assert.ThrowsAsync<RefusedException>(() => Writer.ClearWorktreesAsync(Repository, reviewed, Token));
    }

    [Fact]
    public async Task ItWorksInSha256AndBesideABareRepository()
    {
        var head = Prepare("sha256");
        Assert.Equal(64, head.Length);
        await AddAsync("linked");
        await RemoveAsync(At("linked"));

        var bare = At("bare.git");
        Run(_root.FullName, "clone", "--quiet", "--bare", Main, bare);
        Run(bare, "worktree", "add", "--quiet", At("one"), "main");
        var trees = await Reader.WorktreesAsync(new(At("one")), Token);
        Assert.Equal((true, true, true), (trees[0].IsBare, trees[0].IsMain, trees[1].IsCurrent));
        Assert.Equal(At("bare-feature-login"), WorktreeFolder.Propose(trees, bare, "feature/login"));
        var folder = WorktreeFolder.Open(At("two"), bare);
        var added = await Writer.AddWorktreeAsync(new(At("one")), new(folder, "feature/login", head)
            { Check = now => WorktreeFolder.Require(At("two"), bare, now) }, Token);
        Assert.Equal(head, added.Worktree.Head);
        await Writer.RemoveWorktreeAsync(new(At("one")), folder, await Writer.PreviewRemoveWorktreeAsync(new(At("one")), folder, Token), false, Token);
        Assert.False(Path.Exists(At("two")));

        // A folder whose .git only points to the bare repository in it can hold the worktrees.
        Directory.CreateDirectory(At("hub"));
        Directory.Move(bare, At("hub/.bare"));
        File.WriteAllText(At("hub/.git"), "gitdir: ./.bare\n");
        Run(At("hub"), "worktree", "add", "--quiet", "-b", "three", At("hub/three"));
        trees = await Reader.WorktreesAsync(new(At("hub/three")), Token);
        Assert.Equal(At("hub/hub-main"), WorktreeFolder.Propose(trees, At("hub/.bare"), "main"));
        Assert.Null(WorktreeFolder.Problem(At("hub/four"), At("hub/.bare"), trees));
        Assert.NotNull(WorktreeFolder.Problem(At("hub/three/four"), At("hub/.bare"), trees));
    }
}
