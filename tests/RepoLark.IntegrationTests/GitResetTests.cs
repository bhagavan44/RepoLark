using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public class GitResetTests(GitRepositoryTemplate template) : IClassFixture<GitRepositoryTemplate>
{
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // Three commits: a.txt changes in each, b.txt comes with the second and c.txt with the third.
    private Repository Prepare(RepositoryFixture repo, string format = "sha1", string crlf = "false")
    {
        template.Initialize(repo.Root, () => CreateHistory(repo, format, crlf), $"{format}/{crlf}");
        return new(repo.Root);
    }

    private static void CreateHistory(RepositoryFixture repo, string format, string crlf)
    {
        repo.Run("init", "--initial-branch=main", "--object-format=" + format, "--template=");
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"), ("commit.gpgSign", "false"),
                     ("core.autocrlf", crlf), ("core.safecrlf", "false"), ("core.hooksPath", ".git/hooks") })
            repo.Run("config", key, value);
        Commit(repo, "First", ("a.txt", "one\n"), ("same.txt", "same\n"), ("mine.txt", "mine\n"), ("dir/deep.txt", "deep\n"), (".gitignore", "*.log\n"));
        Commit(repo, "Second", ("a.txt", "two\n"), ("b.txt", "b\n"));
        Commit(repo, "Third", ("a.txt", "three\n"), ("c.txt", "c\n"));
    }

    private static string At(RepositoryFixture repo, string path) => Path.Combine(repo.Root, path);

    private static void Write(RepositoryFixture repo, string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(repo, path))!);
        File.WriteAllText(At(repo, path), text);
    }

    private static void Stage(RepositoryFixture repo, string path, string text)
    {
        Write(repo, path, text);
        repo.Run("add", "--", path);
    }

    private static void Commit(RepositoryFixture repo, string message, params (string Path, string Text)[] files)
    {
        foreach (var (path, text) in files) Write(repo, path, text);
        repo.Run(["add", "--", .. files.Select(file => file.Path)]);
        repo.Run("commit", "--quiet", "-m", message);
    }

    private static string Id(RepositoryFixture repo, string revision) => repo.Run("rev-parse", revision);
    private static string Head(RepositoryFixture repo) => Id(repo, "HEAD");
    private static string Kept(RepositoryFixture repo) => repo.Run("for-each-ref", "--format=%(objectname)", "refs/repolark");
    private static string Index(RepositoryFixture repo) => repo.Run("ls-files", "--stage");

    // Every file outside .git with its bytes, link target and mode.
    private static string Files(RepositoryFixture repo) => string.Join('\n', new DirectoryInfo(repo.Root)
        .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
        .Select(file => (Name: Path.GetRelativePath(repo.Root, file.FullName).Replace('\\', '/'), File: file))
        .Where(file => !file.Name.StartsWith(".git/", StringComparison.Ordinal)).OrderBy(file => file.Name, StringComparer.Ordinal)
        .Select(file => $"{file.Name} {file.File.LinkTarget ?? Convert.ToHexString(File.ReadAllBytes(file.File.FullName))} "
            + (OperatingSystem.IsWindows() || file.File.LinkTarget != null ? "" : file.File.UnixFileMode)));

    private static string State(RepositoryFixture repo) => string.Join('\n', repo.Run("for-each-ref"), repo.Run("rev-parse", "--symbolic-full-name", "HEAD"),
        Head(repo), Index(repo), repo.Run("status", "--porcelain", "--untracked-files=all", "--ignored"), Files(repo));

    private static async Task<ResetResult> ResetAsync(Repository root, string target, ResetMode mode, bool confirmed = false) =>
        await Writer.ResetAsync(root, new(await Writer.PreviewResetAsync(root, target, Token), mode, confirmed), Token);

    private static string[] Named(IEnumerable<FileChange> files) => files.Select(file => $"{file.Path} {file.Code}").Order(StringComparer.Ordinal).ToArray();

    [Theory]
    [InlineData(ResetMode.Soft, "sha1", false)]
    [InlineData(ResetMode.Mixed, "sha1", false)]
    [InlineData(ResetMode.Hard, "sha1", false)]
    [InlineData(ResetMode.Soft, "sha256", true)]
    [InlineData(ResetMode.Mixed, "sha256", true)]
    [InlineData(ResetMode.Hard, "sha256", true)]
    public async Task EachModeMovesTheBranchAndOnlyWhatItSaidAndUndoRestoresAll(ResetMode mode, string format, bool detached)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo, format);
        repo.Run("branch", "other");
        repo.Run("tag", "v1", "HEAD~1");
        if (detached) repo.Run("switch", "--quiet", "--detach");
        Write(repo, "notes.txt", "untracked\r\n");
        Write(repo, "build.log", "ignored\n");
        Write(repo, "dir/local.log", "ignored too\n");
        var (old, target, index, files) = (Head(repo), Id(repo, "HEAD~2"), Index(repo), Files(repo));
        var before = State(repo);

        var preview = await Writer.PreviewResetAsync(root, target, Token);
        Assert.Equal(before, State(repo));
        Assert.Equal((detached ? null : "refs/heads/main", old, target), (preview.Branch, preview.Head.Id, preview.Target.Id));
        Assert.Equal((2, 0, 0), (preview.Commits.Ahead, preview.Commits.Behind, preview.Pushed));
        Assert.Equal(["Third", "Second"], preview.Commits.OnlyOurs.Select(commit => commit.Subject));
        Assert.Equal(["a.txt M.", "b.txt A.", "c.txt A."], Named(preview.StagedAfter!.First));
        Assert.Equal(["a.txt M.", "b.txt A.", "c.txt A."], Named(preview.UnstagedAfter!.First));
        Assert.Equal(["a.txt M.", "b.txt D.", "c.txt D."], Named(preview.Written!.First));
        Assert.True(preview.Clean && !preview.Loses);
        Assert.Equal(ResetMode.Soft, ResetRules.Suggested(preview));

        var result = await Writer.ResetAsync(root, new(preview, mode, false), Token);
        Assert.Equal((target, old), (Head(repo), repo.Run("rev-parse", result.Kept.Name)));
        Assert.Equal(detached ? "HEAD" : "refs/heads/main", repo.Run("rev-parse", "--symbolic-full-name", "HEAD"));
        // No other ref moves.
        Assert.Equal((old, Id(repo, "v1")), (Id(repo, "other"), Id(repo, result.Kept.Name + "~1")));
        if (mode == ResetMode.Soft) Assert.Equal(index, Index(repo));
        else Assert.Equal("", repo.Run("diff", "--cached", "--name-only", target));
        Assert.Equal(mode switch
        {
            ResetMode.Soft => "a.txt,b.txt,c.txt",
            _ => ""
        }, repo.Run("diff", "--cached", "--name-only").Replace("\n", ","));
        if (mode != ResetMode.Hard) Assert.Equal(files, Files(repo));
        else
        {
            Assert.Equal("", repo.Run("diff", target));
            Assert.Equal("one\n", File.ReadAllText(At(repo, "a.txt")));
            Assert.False(File.Exists(At(repo, "b.txt")) || File.Exists(At(repo, "c.txt")));
            Assert.Equal(("untracked\r\n", "ignored\n", "ignored too\n"), (File.ReadAllText(At(repo, "notes.txt")),
                File.ReadAllText(At(repo, "build.log")), File.ReadAllText(At(repo, "dir/local.log"))));
        }
        Assert.False(result.FilesDiffer || result.Interrupted);

        await Writer.UndoResetAsync(root, result.Undo!, Token);
        Assert.Equal(before, State(repo).Replace(repo.Run("for-each-ref", "refs/repolark") + "\n", ""));
    }

    [Theory]
    [InlineData(ResetMode.Soft)]
    [InlineData(ResetMode.Mixed)]
    [InlineData(ResetMode.Hard)]
    public async Task LocalChangesOfEveryKindSurviveOrAreNamedAsLost(ResetMode mode)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Stage(repo, "mine.txt", "staged\n");
        Write(repo, "mine.txt", "staged and edited\n");
        Write(repo, "same.txt", "edited\n");
        Stage(repo, "new.txt", "new\n");
        Write(repo, "announced.txt", "announced\n");
        repo.Run("add", "--intent-to-add", "announced.txt");
        Write(repo, "untracked file.txt", "untracked\n");
        Write(repo, "a.log", "ignored\n");
        File.Delete(At(repo, "dir/deep.txt"));
        var (old, target, index, files) = (Head(repo), Id(repo, "HEAD~1"), Index(repo), Files(repo));

        var preview = await Writer.PreviewResetAsync(root, target, Token);
        Assert.Equal(["mine.txt M.", "new.txt A."], Named(preview.LostStaged));
        Assert.Equal(["announced.txt A.", "dir/deep.txt D.", "mine.txt M.", "same.txt M."], Named(preview.LostUnstaged));
        Assert.Empty(preview.InTheWay);
        Assert.False(preview.Clean);
        if (mode == ResetMode.Hard)
        {
            var before = State(repo);
            var refused = await Assert.ThrowsAsync<RefusedException>(() => Writer.ResetAsync(root, new(preview, mode, false), Token));
            Assert.Contains("Confirm that first", refused.Message);
            Assert.Equal(before, State(repo));
        }

        var result = await Writer.ResetAsync(root, new(preview, mode, true), Token);
        Assert.Equal((target, old), (Head(repo), Kept(repo)));
        if (mode == ResetMode.Hard)
        {
            Assert.Equal("", repo.Run("status", "--porcelain", "--untracked-files=no"));
            Assert.Equal(("mine\n", "same\n", "deep\n"), (File.ReadAllText(At(repo, "mine.txt")), File.ReadAllText(At(repo, "same.txt")),
                File.ReadAllText(At(repo, "dir/deep.txt"))));
            Assert.False(File.Exists(At(repo, "new.txt")) || File.Exists(At(repo, "announced.txt")));
            Assert.Equal(("untracked\n", "ignored\n"), (File.ReadAllText(At(repo, "untracked file.txt")), File.ReadAllText(At(repo, "a.log"))));
            Assert.Null(result.Undo);
            return;
        }
        Assert.Equal(files, Files(repo));
        if (mode == ResetMode.Soft)
        {
            Assert.Equal(index, Index(repo));
            await Writer.UndoResetAsync(root, result.Undo!, Token);
            Assert.Equal((old, index, files), (Head(repo), Index(repo), Files(repo)));
        }
        else
        {
            Assert.Equal("", repo.Run("diff", "--cached", "--name-only"));
            // What was staged cannot be told apart any more.
            Assert.Null(result.Undo);
        }
    }

    [Fact]
    public async Task ThePriorCommitIsRecoveredOnItsOwnAfterAHardReset()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var (old, tree) = (Head(repo), Id(repo, "HEAD^{tree}"));
        var result = await ResetAsync(root, Id(repo, "HEAD~2"), ResetMode.Hard);
        repo.Run("reflog", "expire", "--expire=now", "--expire-unreachable=now", "--all");
        repo.Run("update-ref", "-d", "ORIG_HEAD");
        repo.Run("gc", "--quiet", "--prune=now");
        var kept = Assert.Single(await new GitReader(GitReader.Discover()!).KeptAsync(root, Token));
        Assert.Equal((old, RecoveryKind.Reset, CommitKeeper.Recovery), (kept.Ref.Commit, kept.Ref.Kind, kept.Keeper));
        repo.Run("branch", "back", result.Kept.Name);
        repo.Run("switch", "--quiet", "back");
        Assert.Equal((old, tree), (Head(repo), Id(repo, "HEAD^{tree}")));
        Assert.Equal("three\n", File.ReadAllText(At(repo, "a.txt")));
    }

    [Theory]
    [InlineData("true")]
    [InlineData("input")]
    public async Task LineEndingsOfUnrelatedFilesStayAsTheyAre(string crlf)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo, crlf: crlf);
        // Unchanged, but with a new date. Git would write it again with the line endings it is set to.
        File.SetLastWriteTimeUtc(At(repo, "mine.txt"), new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Write(repo, "loose.txt", "a\r\nb\n");
        foreach (var mode in Enum.GetValues<ResetMode>())
        {
            var preview = await Writer.PreviewResetAsync(root, Id(repo, "HEAD~1"), Token);
            Assert.True(preview.Clean && !preview.Loses);
            var result = await Writer.ResetAsync(root, new(preview, mode, false), Token);
            Assert.False(result.FilesDiffer);
            Assert.Equal(("mine\n", "a\r\nb\n"), (File.ReadAllText(At(repo, "mine.txt")), File.ReadAllText(At(repo, "loose.txt"))));
            await Writer.UndoResetAsync(root, result.Undo!, Token);
            Assert.Equal("mine\n", File.ReadAllText(At(repo, "mine.txt")));
        }

        // Other line endings than Git wrote down: it lists the file as changed, though its diff is empty.
        Write(repo, "same.txt", "same\r\n");
        foreach (var mode in new[] { ResetMode.Soft, ResetMode.Mixed })
        {
            await ResetAsync(root, Id(repo, "HEAD~1"), mode);
            Assert.Equal("same\r\n", File.ReadAllText(At(repo, "same.txt")));
        }
        Assert.Contains("same.txt M.", Named((await Writer.PreviewResetAsync(root, Head(repo), Token)).LostUnstaged));
    }

    [Fact]
    public async Task ExecutableBitsAndLinksAreKeptOrPutBack()
    {
        if (OperatingSystem.IsWindows()) return;
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        const UnixFileMode run = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Write(repo, "run.sh", "echo\n");
        File.SetUnixFileMode(At(repo, "run.sh"), run);
        File.CreateSymbolicLink(At(repo, "link"), "same.txt");
        repo.Run("add", "--all");
        repo.Run("commit", "--quiet", "-m", "Fourth");
        Commit(repo, "Fifth", ("a.txt", "five\n"));
        Write(repo, "tool", "untracked\n");
        File.SetUnixFileMode(At(repo, "tool"), run);
        File.CreateSymbolicLink(At(repo, "loose"), "nowhere");
        foreach (var mode in Enum.GetValues<ResetMode>())
        {
            var files = Files(repo);
            var result = await ResetAsync(root, Id(repo, "HEAD~1"), mode);
            foreach (var line in files.Split('\n').Where(line => !line.StartsWith("a.txt", StringComparison.Ordinal))) Assert.Contains(line, Files(repo));
            await Writer.UndoResetAsync(root, result.Undo!, Token);
        }

        // Only the mode, and only what the link points at.
        File.SetUnixFileMode(At(repo, "run.sh"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Delete(At(repo, "link"));
        File.CreateSymbolicLink(At(repo, "link"), "a.txt");
        var preview = await Writer.PreviewResetAsync(root, Id(repo, "HEAD~1"), Token);
        Assert.Equal(["link M.", "run.sh M."], Named(preview.LostUnstaged));
        await Writer.ResetAsync(root, new(preview, ResetMode.Hard, true), Token);
        Assert.Equal(("same.txt", true), (new FileInfo(At(repo, "link")).LinkTarget, File.GetUnixFileMode(At(repo, "run.sh")).HasFlag(UnixFileMode.UserExecute)));
        Assert.Equal("nowhere", new FileInfo(At(repo, "loose")).LinkTarget);
    }

    [Theory]
    [InlineData("untracked", "b.txt")]
    [InlineData("ignored", "kept.log")]
    [InlineData("folder", "b.txt/inside.log")]
    [InlineData("parent", "dir")]
    [InlineData("replaced", "same.txt/inside.txt")]
    [InlineData("link", "dir")]
    public async Task AHardResetNeverWritesOverWhatGitDoesNotTrack(string kind, string named)
    {
        if (kind == "link" && OperatingSystem.IsWindows()) return;
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Write(repo, "kept.log", "committed\n");
        repo.Run("add", "--force", "kept.log");
        repo.Run("commit", "--quiet", "-m", "Fourth");
        var target = Head(repo);
        repo.Run("rm", "--quiet", "b.txt", "kept.log", "dir/deep.txt");
        repo.Run("commit", "--quiet", "-m", "Fifth");
        switch (kind)
        {
            case "untracked": Write(repo, "b.txt", "mine now\n"); break;
            case "ignored": Write(repo, "kept.log", "mine now\n"); break;
            case "folder": Write(repo, "b.txt/inside.log", "mine now\n"); break;
            case "parent": Write(repo, "dir", "mine now\n"); break;
            case "replaced":
                File.Delete(At(repo, "same.txt"));
                Write(repo, "same.txt/inside.txt", "mine now\n");
                break;
            default:
                Directory.CreateDirectory(At(repo, "elsewhere"));
                Directory.CreateSymbolicLink(At(repo, "dir"), "elsewhere");
                break;
        }
        var before = State(repo);
        var preview = await Writer.PreviewResetAsync(root, target, Token);
        Assert.Equal([named], preview.InTheWay);
        Assert.Contains(named, ResetRules.Blocked(preview, ResetMode.Hard));
        var refused = await Assert.ThrowsAsync<RefusedException>(() => Writer.ResetAsync(root, new(preview, ResetMode.Hard, true), Token));
        Assert.Contains(named, refused.Message);
        Assert.Equal(before, State(repo));
        // The others write to no file.
        var files = Files(repo);
        await ResetAsync(root, target, ResetMode.Mixed);
        Assert.Equal(files, Files(repo));
    }

    [Fact]
    public async Task AFileTakenOutOfTheIndexOnlyIsInTheWayOfAHardReset()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        repo.Run("rm", "--quiet", "--cached", "same.txt");
        Write(repo, "same.txt", "still here\n");
        var preview = await Writer.PreviewResetAsync(root, Head(repo), Token);
        Assert.Equal(["same.txt"], preview.InTheWay);
        Assert.Equal(["same.txt M."], Named(preview.UnstagedAfter!.First));
        await Writer.ResetAsync(root, new(preview, ResetMode.Mixed, false), Token);
        Assert.Equal((" M same.txt", "still here\n"), (repo.Run("status", "--porcelain"), File.ReadAllText(At(repo, "same.txt"))));
    }

    [Theory]
    [InlineData("--assume-unchanged")]
    [InlineData("--skip-worktree")]
    public async Task ChangesThatGitIsToldNotToSeeBlockAHardReset(string flag)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        repo.Run("update-index", flag, "same.txt");
        Write(repo, "same.txt", "hidden\n");
        var preview = await Writer.PreviewResetAsync(root, Id(repo, "HEAD~1"), Token);
        Assert.Contains("same.txt", ResetRules.Blocked(preview, ResetMode.Hard));
        await Assert.ThrowsAsync<RefusedException>(() => Writer.ResetAsync(root, new(preview, ResetMode.Hard, true), Token));
        Assert.Equal("hidden\n", File.ReadAllText(At(repo, "same.txt")));
        Assert.Null(ResetRules.Blocked(preview, ResetMode.Soft));
        Assert.Null((await Writer.ResetAsync(root, new(preview, ResetMode.Mixed, false), Token)).Undo);
        Assert.Equal("hidden\n", File.ReadAllText(At(repo, "same.txt")));
    }

    [Fact]
    public async Task ASubmoduleThatWouldChangeBlocksAHardReset()
    {
        using var inner = new RepositoryFixture();
        inner.Initialize();
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        repo.Run("-c", "protocol.file.allow=always", "submodule", "--quiet", "add", inner.Root, "lib");
        repo.Run("commit", "--quiet", "-m", "Add lib");
        var preview = await Writer.PreviewResetAsync(root, Id(repo, "HEAD~1"), Token);
        Assert.Contains("lib", ResetRules.Blocked(preview, ResetMode.Hard));
        await Assert.ThrowsAsync<RefusedException>(() => Writer.ResetAsync(root, new(preview, ResetMode.Hard, true), Token));

        // One that stays the same is no reason, until something in it is changed.
        Commit(repo, "Later", ("a.txt", "later\n"));
        Assert.Null(ResetRules.Blocked(await Writer.PreviewResetAsync(root, Id(repo, "HEAD~1"), Token), ResetMode.Hard));
        Write(repo, "lib/hello world.txt", "changed\n");
        Assert.Contains("lib", ResetRules.Blocked(await Writer.PreviewResetAsync(root, Id(repo, "HEAD~1"), Token), ResetMode.Hard));
    }

    [Fact]
    public async Task APartialCloneWithoutTheFilesBlocksAHardReset()
    {
        using var origin = new RepositoryFixture();
        using var repo = new RepositoryFixture();
        Prepare(origin);
        origin.Run("config", "uploadpack.allowFilter", "true");
        repo.Run("clone", "--quiet", "--filter=blob:none", new Uri(origin.Root).AbsoluteUri, ".");
        var root = new Repository(repo.Root);
        var preview = await Writer.PreviewResetAsync(root, Id(repo, "HEAD~2"), Token);
        Assert.NotNull(ResetRules.Blocked(preview, ResetMode.Hard));
        Assert.Equal(2, preview.Pushed);
        await Writer.ResetAsync(root, new(preview, ResetMode.Soft, false), Token);
        Assert.Equal(preview.Target.Id, Head(repo));
    }

    [Theory]
    [InlineData(ResetMode.Soft)]
    [InlineData(ResetMode.Mixed)]
    [InlineData(ResetMode.Hard)]
    public async Task ALockedBranchIsNoticedBeforeAnythingChanges(ResetMode mode)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var target = Id(repo, "HEAD~2");
        File.WriteAllText(At(repo, ".git/refs/heads/main.lock"), "");
        var before = State(repo);
        var failure = await Assert.ThrowsAsync<GitException>(() => ResetAsync(root, target, mode));
        Assert.Contains("main.lock", failure.Detail);
        Assert.Equal(before, State(repo));
    }

    [Fact]
    public async Task ALockedIndexChangesNothingAndLeavesNoRef()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        File.WriteAllText(At(repo, ".git/index.lock"), "");
        var before = State(repo);
        var failure = await Assert.ThrowsAsync<GitException>(() => ResetAsync(root, Id(repo, "HEAD~2"), ResetMode.Hard));
        Assert.Contains("index.lock", failure.Detail);
        Assert.Equal((before, ""), (State(repo), Kept(repo)));
    }

    [Fact]
    public async Task AResetThatStopsPartWayIsReportedAndKeepsTheCommit()
    {
        if (OperatingSystem.IsWindows()) return;
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var old = Head(repo);
        // The hook runs once the index is written, and locks the branch before Git moves it.
        ShellScript.Write(At(repo, ".git/hooks/post-index-change"), "[ \"$1\" = 1 ] && touch .git/refs/heads/main.lock\n");
        var unknown = await Assert.ThrowsAsync<ResetUnknownException>(() => ResetAsync(root, Id(repo, "HEAD~2"), ResetMode.Hard));
        Assert.False(unknown.Moved);
        Assert.Contains("main.lock", unknown.Detail);
        Assert.Equal((old, old), (Head(repo), repo.Run("rev-parse", unknown.Kept.Name)));
        Assert.Equal("one\n", File.ReadAllText(At(repo, "a.txt")));
    }

    [Theory]
    [InlineData("commit", ResetMode.Soft, "moved")]
    [InlineData("branch", ResetMode.Mixed, "moved")]
    [InlineData("staged", ResetMode.Soft, "staged files changed")]
    [InlineData("edited", ResetMode.Hard, "files changed")]
    [InlineData("again", ResetMode.Hard, "files changed")]
    public async Task WhatChangedSinceTheReviewIsRefusedAndNothingIsWritten(string changed, ResetMode mode, string reason)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Stage(repo, "mine.txt", "staged\n");
        Write(repo, "same.txt", "edited\n");
        var preview = await Writer.PreviewResetAsync(root, Id(repo, "HEAD~1"), Token);
        switch (changed)
        {
            case "commit": repo.Run("commit", "--quiet", "-m", "Fourth"); break;
            case "branch": repo.Run("switch", "--quiet", "-c", "other"); break;
            case "staged": Stage(repo, "mine.txt", "staged again\n"); break;
            case "edited": Write(repo, "dir/deep.txt", "edited\n"); break;
            // Git lists the file just as before.
            default: Write(repo, "same.txt", "again!\n"); break;
        }
        var before = State(repo);
        var refused = await Assert.ThrowsAsync<RefusedException>(() => Writer.ResetAsync(root, new(preview, mode, true), Token));
        Assert.Contains(reason, refused.Message);
        Assert.Equal(before, State(repo));
    }

    [Fact]
    public async Task CancelingBeforeGitStartsChangesNothing()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var preview = await Writer.PreviewResetAsync(root, Id(repo, "HEAD~1"), Token);
        var before = State(repo);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Writer.ResetAsync(root, new(preview, ResetMode.Hard, true), new(true)));
        Assert.Equal(before, State(repo));
    }

    [Fact]
    public async Task ACancelWhileGitRunsLetsItFinish()
    {
        if (OperatingSystem.IsWindows()) return;
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var preview = await Writer.PreviewResetAsync(root, Id(repo, "HEAD~2"), Token);
        ShellScript.Write(At(repo, ".git/hooks/post-index-change"), "[ \"$1\" = 1 ] || exit 0\ntouch .git/waiting\nsleep 1\n");
        using var stop = new CancellationTokenSource();
        var running = Writer.ResetAsync(root, new(preview, ResetMode.Hard, false), stop.Token);
        for (var i = 0; i < 500 && !File.Exists(At(repo, ".git/waiting")); i++) await Task.Delay(20, Token);
        await stop.CancelAsync();
        var result = await running;
        Assert.Equal((preview.Target.Id, preview.Head.Id), (Head(repo), result.Kept.Commit));
        Assert.Equal("", repo.Run("status", "--porcelain"));
    }

    [Fact]
    public async Task NothingIsResetWhenTheCommitCannotBeKept()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        repo.Run("update-ref", "refs/repolark/recovery", "HEAD");
        var before = State(repo);
        await Assert.ThrowsAsync<RecoveryException>(() => ResetAsync(root, Id(repo, "HEAD~1"), ResetMode.Hard));
        Assert.Equal(before, State(repo));
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("bisect")]
    [InlineData("unmerged")]
    public async Task AnythingStoppedPartWayRefusesAReset(string operation)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var preview = await Writer.PreviewResetAsync(root, Id(repo, "HEAD~1"), Token);
        repo.Run("switch", "--quiet", "-c", "side", "HEAD~1");
        Commit(repo, "Side", ("a.txt", "side\n"));
        switch (operation)
        {
            case "merge": repo.RunExpecting(1, "merge", "--quiet", "main"); break;
            case "bisect": repo.Run("bisect", "start"); break;
            default:
                Write(repo, "a.txt", "stashed\n");
                repo.Run("stash", "--quiet");
                Commit(repo, "More", ("a.txt", "more\n"));
                repo.RunExpecting(1, "stash", "pop");
                break;
        }
        await Assert.ThrowsAsync<InterruptedException>(() => Writer.PreviewResetAsync(root, preview.Target.Id, Token));
        await Assert.ThrowsAsync<InterruptedException>(() => Writer.ResetAsync(root, new(preview, ResetMode.Soft, false), Token));
        Assert.Equal("", Kept(repo));
    }

    [Fact]
    public async Task AnUnbornBranchAndAnUnknownCommitAreRefused()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var refused = await Assert.ThrowsAsync<RefusedException>(() => Writer.PreviewResetAsync(root, new string('1', 40), Token));
        Assert.Contains("no longer has", refused.Message);
        // A tree or a file is no commit either.
        await Assert.ThrowsAsync<RefusedException>(() => Writer.PreviewResetAsync(root, Id(repo, "HEAD^{tree}"), Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => Writer.PreviewResetAsync(root, "HEAD~1", Token));
        var target = Head(repo);
        repo.Run("switch", "--quiet", "--orphan", "fresh");
        refused = await Assert.ThrowsAsync<RefusedException>(() => Writer.PreviewResetAsync(root, target, Token));
        Assert.Contains("no commit to reset", refused.Message);
    }

    [Fact]
    public async Task TheCommitTheBranchIsAtTakesBackLocalChangesOnly()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var head = Head(repo);
        var preview = await Writer.PreviewResetAsync(root, head, Token);
        Assert.All(Enum.GetValues<ResetMode>(), mode => Assert.Contains("nothing would change", ResetRules.Blocked(preview, mode)));
        await Assert.ThrowsAsync<RefusedException>(() => Writer.ResetAsync(root, new(preview, ResetMode.Hard, true), Token));

        Stage(repo, "mine.txt", "staged\n");
        preview = await Writer.PreviewResetAsync(root, head, Token);
        Assert.Equal(ResetMode.Mixed, ResetRules.Suggested(preview));
        await Writer.ResetAsync(root, new(preview, ResetMode.Mixed, false), Token);
        Assert.Equal((" M mine.txt", head), (repo.Run("status", "--porcelain"), Head(repo)));
        preview = await Writer.PreviewResetAsync(root, head, Token);
        Assert.Equal(["mine.txt M."], Named(preview.LostUnstaged));
        // Only a hard reset would do anything, but it is never what is suggested.
        Assert.Equal(ResetMode.Soft, ResetRules.Suggested(preview));
        await Writer.ResetAsync(root, new(preview, ResetMode.Hard, true), Token);
        Assert.Equal("", repo.Run("status", "--porcelain"));
    }

    [Fact]
    public async Task GoingForwardAgainLosesNothingThatTheTargetHas()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var old = Head(repo);
        await ResetAsync(root, Id(repo, "HEAD~2"), ResetMode.Soft);
        var preview = await Writer.PreviewResetAsync(root, old, Token);
        Assert.Equal((0, 2), (preview.Commits.Ahead, preview.Commits.Behind));
        Assert.Equal(3, preview.Staged.Count);
        Assert.False(preview.Loses);
        var result = await Writer.ResetAsync(root, new(preview, ResetMode.Hard, false), Token);
        Assert.Equal((old, ""), (Head(repo), repo.Run("status", "--porcelain")));
        // What was staged before is not there any more, so this is not taken back in one step.
        Assert.Null(result.Undo);
    }

    [Fact]
    public async Task CommitsOnARemoteAreCountedAndTheRemoteBranchStays()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        repo.Run("update-ref", "refs/remotes/origin/main", "HEAD~1");
        var preview = await Writer.PreviewResetAsync(root, Id(repo, "HEAD~2"), Token);
        Assert.Equal((2, 1), (preview.Commits.Ahead, preview.Pushed));
        await Writer.ResetAsync(root, new(preview, ResetMode.Mixed, false), Token);
        Assert.Equal(preview.Commits.OnlyOurs[1].Id, Id(repo, "origin/main"));
    }

    [Theory]
    [InlineData(ResetMode.Soft, "commit")]
    [InlineData(ResetMode.Soft, "staged")]
    [InlineData(ResetMode.Mixed, "staged")]
    [InlineData(ResetMode.Hard, "edited")]
    [InlineData(ResetMode.Hard, "untracked")]
    public async Task UndoIsRefusedWhenItWouldNotRestoreWhatWasThere(ResetMode mode, string since)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var result = await ResetAsync(root, Id(repo, "HEAD~2"), mode);
        if (since == "commit") repo.Run("commit", "--quiet", "--allow-empty", "-m", "Later");
        else if (since == "staged") Stage(repo, "mine.txt", "later\n");
        else Write(repo, since == "edited" ? "same.txt" : "b.txt", "later\n");
        var before = State(repo);
        await Assert.ThrowsAnyAsync<RefusedException>(() => Writer.UndoResetAsync(root, result.Undo!, Token));
        Assert.Equal(before, State(repo));
    }

    [Fact]
    public async Task LongListsAreCutAndCounted()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        for (var i = 0; i < ResetFiles.Limit + 5; i++) Write(repo, $"many/{i}.txt", $"{i}\n");
        repo.Run("add", "--all");
        repo.Run("commit", "--quiet", "-m", "Many");
        var preview = await Writer.PreviewResetAsync(root, Id(repo, "HEAD~1"), Token);
        Assert.Equal((ResetFiles.Limit, ResetFiles.Limit + 5), (preview.Written!.First.Count, preview.Written.Count));
    }

    // A stash, an amend and a reset each remember what they left, and refuse to go back from anything else.
    [Fact]
    public async Task UndoOfAStashAnAmendAndAResetRefuseWhatAnotherLeft()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var writer = Writer;
        var reader = new GitReader(GitReader.Discover()!);
        async Task Refused(Func<Task> undo)
        {
            var before = State(repo);
            await Assert.ThrowsAnyAsync<RefusedException>(undo);
            Assert.Equal(before, State(repo));
        }
        async Task<StashApplied> ApplyAsync() => await writer.ApplyAsync(root,
            await writer.PreviewApplyAsync(root, (await reader.RefsAsync(root, Token)).StashEntries[0], Token), pop: false, Token);

        Write(repo, "same.txt", "stashed\n");
        Stage(repo, "new.txt", "new\n");
        repo.Run("stash", "--quiet");

        // A reset, then a stash on top of it.
        var reset = await ResetAsync(root, Id(repo, "HEAD~1"), ResetMode.Hard);
        var applied = await ApplyAsync();
        Assert.Equal(StashEnd.Done, applied.End);
        await Refused(() => writer.UndoResetAsync(root, reset.Undo!, Token));
        // A reset that moves the branch, then one that only empties the index and one that takes the files back.
        var soft = await ResetAsync(root, Id(repo, "HEAD~1"), ResetMode.Soft);
        await Refused(() => writer.UndoApplyAsync(root, applied.Undo!, Token));
        await writer.UndoResetAsync(root, soft.Undo!, Token);
        await ResetAsync(root, Head(repo), ResetMode.Mixed);
        await Refused(() => writer.UndoApplyAsync(root, applied.Undo!, Token));
        repo.Run("clean", "--quiet", "--force", "new.txt");
        await ResetAsync(root, Head(repo), ResetMode.Hard, confirmed: true);
        await Refused(() => writer.UndoApplyAsync(root, applied.Undo!, Token));

        // An amend, then a reset, and the other way round.
        var amended = await writer.AmendAsync(root, new(await writer.PreviewAmendAsync(root, Token), "Amended", false), Token);
        var back = await ResetAsync(root, Id(repo, "HEAD~1"), ResetMode.Soft);
        await Refused(() => writer.UndoCommitAsync(root, amended.Undo!, Token));
        await writer.AmendAsync(root, new(await writer.PreviewAmendAsync(root, Token), "Amended too", false), Token);
        await Refused(() => writer.UndoResetAsync(root, back.Undo!, Token));
        // A review from before any of this is no good either.
        var stale = await writer.PreviewResetAsync(root, Id(repo, "HEAD~0"), Token);
        await writer.AmendAsync(root, new(await writer.PreviewAmendAsync(root, Token), "Once more", false), Token);
        await Refused(() => writer.ResetAsync(root, new(stale, ResetMode.Hard, true), Token));
    }
}
