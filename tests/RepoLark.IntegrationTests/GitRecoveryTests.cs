using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// Finding commits in Git's logs, bringing them back as a branch, and keeping them before a rewrite.
public class GitRecoveryTests
{
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static GitReader Reader => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string PathOf(RepositoryFixture repo, string name) => Path.Combine(repo.Root, name);

    private static Repository Prepare(RepositoryFixture repo, string format = "sha1", params string[] more)
    {
        repo.Run(["init", "--initial-branch=main", "--object-format=" + format, "--template=", .. more]);
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false") })
            repo.Run("config", key, value);
        Commit(repo, "first");
        return new(repo.Root);
    }

    private static string Commit(RepositoryFixture repo, string name)
    {
        File.WriteAllText(PathOf(repo, name + ".txt"), name + "\n");
        repo.Run("add", "--", name + ".txt");
        repo.Run("commit", "-m", name);
        return repo.Run("rev-parse", "HEAD");
    }

    // A commit that a reset took off the only branch, with staged, changed and untracked files beside it.
    private static string Abandon(RepositoryFixture repo)
    {
        var lost = Commit(repo, "lost");
        repo.Run("reset", "--quiet", "--hard", "HEAD~1");
        File.WriteAllText(PathOf(repo, "staged.txt"), "staged\n");
        repo.Run("add", "--", "staged.txt");
        File.WriteAllText(PathOf(repo, "first.txt"), "changed\n");
        File.WriteAllText(PathOf(repo, "untracked.txt"), "untracked\n");
        return lost;
    }

    // HEAD, the index and every working file, byte for byte.
    private static string State(RepositoryFixture repo) => string.Join('\n',
        File.ReadAllText(PathOf(repo, ".git/HEAD")), repo.Run("rev-parse", "HEAD"), repo.Run("ls-files", "--stage"),
        repo.Run("status", "--porcelain"),
        string.Join('\n', Directory.GetFiles(repo.Root).Order(StringComparer.Ordinal).Select(file =>
            Path.GetFileName(file) + Convert.ToHexString(File.ReadAllBytes(file)))));

    private static void Delete(RepositoryFixture repo, string commit)
    {
        var path = PathOf(repo, $".git/objects/{commit[..2]}/{commit[2..]}");
        File.SetAttributes(path, FileAttributes.Normal);
        File.Delete(path);
    }

    private static Task<RefLogPage> LogAsync(Repository root, string reference = "HEAD", RefLogCursor? from = null) =>
        Reader.LogAsync(root, reference, from, Token);

    [Theory]
    [InlineData("sha1")]
    [InlineData("sha256")]
    public async Task AnAbandonedCommitComesBackAsABranchAndNothingElseMoves(string format)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo, format);
        var lost = Abandon(repo);
        var before = State(repo);

        var page = await LogAsync(root);
        Assert.Equal((RefLogState.Read, null), (page.State, page.Next));
        Assert.Equal(["reset: moving to HEAD~1", "commit: lost", "commit (initial): first"], page.Entries.Select(e => e.Recorded));
        Assert.Equal([CommitKeeper.Ref, CommitKeeper.LogOnly, CommitKeeper.Ref], page.Entries.Select(e => e.Keeper));
        Assert.Equal(repo.Run("rev-parse", "HEAD"), page.Head!.Id);
        var entry = page.Entries[1];
        Assert.Equal((lost, "lost"), (entry.Commit, entry.Details!.Subject));
        Assert.Equal(DateTimeOffset.Parse("2025-01-01T00:00:00Z"), entry.When);
        Assert.Equal(["lost.txt"], (await Reader.CommitFilesAsync(root, entry.Details, Token, page.Head.Id)).Select(f => f.Path));

        var created = await Writer.CreateBranchAtAsync(root, new("rescued", new(entry.Commit)), Token);
        Assert.Equal(lost, repo.Run("rev-parse", "refs/heads/rescued"));
        Assert.Equal(before, State(repo));
        Assert.Equal(CommitKeeper.Ref, (await LogAsync(root)).Entries[1].Keeper);

        await Writer.UndoCreateBranchAtAsync(root, created, Token);
        Assert.Equal("refs/heads/main", repo.Run("for-each-ref", "--format=%(refname)"));
        Assert.Equal(before, State(repo));
    }

    [Fact]
    public async Task ATakenNameAndALockedRefChangeNothing()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var lost = Abandon(repo);
        var (before, refs) = (State(repo), repo.Run("for-each-ref"));

        var taken = await Assert.ThrowsAsync<RefusedException>(() => Writer.CreateBranchAtAsync(root, new("main", new(lost)), Token));
        Assert.Contains("already exists", taken.Message);
        var held = PathOf(repo, ".git/refs/heads/rescued.lock");
        File.WriteAllText(held, "");
        var locked = await Assert.ThrowsAsync<GitException>(() => Writer.CreateBranchAtAsync(root, new("rescued", new(lost)), Token));
        Assert.Contains("rescued.lock", locked.Detail);
        Assert.Equal(before, State(repo));
        Assert.Equal(refs, repo.Run("for-each-ref"));

        File.Delete(held);
        await Writer.CreateBranchAtAsync(root, new("rescued", new(lost)), Token);
        Assert.Equal(lost, repo.Run("rev-parse", "refs/heads/rescued"));
    }

    [Fact]
    public async Task ACommitThatGitDeletedIsListedAndCannotBecomeABranch()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var lost = Abandon(repo);
        Delete(repo, lost);

        var entry = (await LogAsync(root)).Entries[1];
        Assert.Equal((lost, CommitKeeper.Gone, null), (entry.Commit, entry.Keeper, entry.Details));
        Assert.Equal("commit: lost", entry.Recorded);
        var refused = await Assert.ThrowsAsync<RefusedException>(() => Writer.CreateBranchAtAsync(root, new("rescued", new(lost)), Token));
        Assert.Contains("no longer in this repository", refused.Message);
        Assert.Equal("refs/heads/main", repo.Run("for-each-ref", "--format=%(refname)"));
    }

    [Fact]
    public async Task ACommitWhoseHistoryIsDamagedIsStillListed()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var middle = Commit(repo, "middle");
        var lost = Commit(repo, "lost");
        repo.Run("reset", "--quiet", "--hard", "HEAD~2");
        Delete(repo, middle);

        var entries = (await LogAsync(root)).Entries;
        Assert.Equal((lost, CommitKeeper.Unknown), (entries[1].Commit, entries[1].Keeper));
        Assert.Equal(CommitKeeper.Gone, entries[2].Keeper);
    }

    [Fact]
    public async Task AMissingAnExpiredAndADisabledLogAreToldApart()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        repo.Run("reflog", "expire", "--expire=now", "--expire-unreachable=now", "--all");
        Assert.Equal((RefLogState.Empty, 0), (await LogAsync(root)) is var expired ? (expired.State, expired.Entries.Count) : default);

        File.Delete(PathOf(repo, ".git/logs/HEAD"));
        Assert.Equal(RefLogState.None, (await LogAsync(root)).State);
        repo.Run("config", "core.logAllRefUpdates", "false");
        var off = await LogAsync(root);
        Assert.Equal(RefLogState.Off, off.State);
        Assert.Equal("first", off.Head!.Subject);
        // An older log is still read after Git was told to stop.
        repo.Run("config", "--unset", "core.logAllRefUpdates");
        Commit(repo, "second");
        repo.Run("config", "core.logAllRefUpdates", "false");
        Assert.Equal(RefLogState.Read, (await LogAsync(root)).State);
    }

    [Fact]
    public async Task ALogFormatThatIsNotKnownIsNotGuessedAt()
    {
        using var repo = new RepositoryFixture();
        // Git can make such a repository since 2.45. Older ones ignore the name in a repository of the first format, so
        // only the setting is tested with them.
        var version = Version.Parse(string.Join('.', repo.Run("version").Split(' ')[2].Split('.').Take(2)));
        var real = version >= new Version(2, 45);
        var root = real ? Prepare(repo, more: "--ref-format=reftable") : Prepare(repo);
        if (!real) repo.Run("config", "extensions.refStorage", "reftable");
        foreach (var reference in new[] { "HEAD", "refs/heads/main" })
        {
            var page = await LogAsync(root, reference);
            Assert.Equal((RefLogState.Unsupported, 0, null), (page.State, page.Entries.Count, page.Next));
            Assert.Equal("first", page.Head!.Subject);
        }
    }

    [Fact]
    public async Task ALongLogComesInPagesThatNewEntriesDoNotShift()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var tip = repo.Run("rev-parse", "HEAD");
        var zero = new string('0', 40);
        // Newer Git drops entries older than 90 days from a log after a commit, once there are 100 of them.
        var start = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds();
        // Some messages are longer than one read.
        File.WriteAllLines(PathOf(repo, ".git/logs/HEAD"), Enumerable.Range(0, 250).Select(i =>
            $"{(i == 0 ? zero : tip)} {tip} Fixture <test@example.invalid> {start + i} +0130\tstep {i} {new string('x', i % 50 == 0 ? 70_000 : 0)}"));

        var first = await LogAsync(root);
        repo.Run("commit", "--quiet", "--allow-empty", "-m", "Meanwhile");
        var second = await LogAsync(root, from: first.Next);
        var third = await LogAsync(root, from: second.Next);
        Assert.Null(third.Next);
        var all = new[] { first, second, third }.SelectMany(page => page.Entries).ToArray();
        Assert.Equal(Enumerable.Range(0, 250).Reverse(), all.Select(entry => int.Parse(entry.Recorded.Split(' ')[1])));
        Assert.Equal([100, 100, 50], new[] { first, second, third }.Select(page => page.Entries.Count));
        Assert.Equal((TimeSpan.FromMinutes(90), start), (all[^1].When!.Value.Offset, all[^1].When!.Value.ToUnixTimeSeconds()));
        Assert.All(all, entry => Assert.True(entry.Recorded.Length < 400));

        repo.Run("reflog", "expire", "--expire=now", "--expire-unreachable=now", "--all");
        await Assert.ThrowsAsync<RefusedException>(() => LogAsync(root, from: first.Next));
    }

    [Fact]
    public async Task ALineThatIsStillWrittenOrCannotBeReadIsPassedOver()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        File.AppendAllText(PathOf(repo, ".git/logs/HEAD"), "not an entry\n" + new string('0', 40) + " abc");
        Assert.Equal(["commit (initial): first"], (await LogAsync(root)).Entries.Select(e => e.Recorded));
    }

    [Fact]
    public async Task EachWorkingTreeHasItsOwnHeadLogAndBranchesShareTheirs()
    {
        using var repo = new RepositoryFixture();
        using var other = new RepositoryFixture();
        var root = Prepare(repo);
        repo.Run("worktree", "add", "--quiet", "-b", "side", other.Root);
        var lost = Commit(other, "lost");
        other.Run("reset", "--quiet", "--hard", "HEAD~1");

        Assert.DoesNotContain((await LogAsync(root)).Entries, entry => entry.Commit == lost);
        Assert.Contains((await LogAsync(new(other.Root))).Entries, entry => entry.Commit == lost && entry.Keeper == CommitKeeper.LogOnly);
        Assert.Contains((await LogAsync(root, "refs/heads/side")).Entries, entry => entry.Commit == lost);
        // A commit that another working tree has checked out without a branch is in use.
        other.Run("checkout", "--quiet", "--detach", lost);
        Assert.Contains((await LogAsync(root, "refs/heads/side")).Entries, entry => entry.Commit == lost && entry.Keeper == CommitKeeper.Ref);

        await Writer.CreateBranchAtAsync(new(other.Root), new("rescued", new(lost)), Token);
        Assert.Equal(lost, repo.Run("rev-parse", "refs/heads/rescued"));
    }

    [Fact]
    public async Task AWorkingTreeOfABareRepositoryCanRecoverToo()
    {
        using var repo = new RepositoryFixture();
        using var bare = new RepositoryFixture();
        using var tree = new RepositoryFixture();
        Prepare(repo);
        bare.Run("clone", "--quiet", "--bare", repo.Root, ".");
        bare.Run("worktree", "add", "--quiet", tree.Root, "main");
        var root = new Repository(tree.Root);
        var lost = Commit(tree, "lost");
        tree.Run("reset", "--quiet", "--hard", "HEAD~1");
        Assert.Contains((await LogAsync(root)).Entries, entry => entry.Commit == lost && entry.Keeper == CommitKeeper.LogOnly);
        await Writer.CreateBranchAtAsync(root, new("rescued", new(lost)), Token);
        Assert.Equal(lost, bare.Run("rev-parse", "refs/heads/rescued"));
    }

    [Fact]
    public async Task ABranchWithoutACommitStillHasTheLogAndItsCommits()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var first = repo.Run("rev-parse", "HEAD");
        repo.Run("switch", "--quiet", "--orphan", "empty");
        var page = await LogAsync(root);
        Assert.Null(page.Head);
        Assert.Contains(page.Entries, entry => entry.Commit == first);
        await Writer.CreateBranchAtAsync(root, new("rescued", new(first)), Token);
        Assert.Equal("ref: refs/heads/empty", File.ReadAllText(PathOf(repo, ".git/HEAD")).Trim());

        // A renamed branch leaves an entry without a commit in between.
        repo.Run("switch", "--quiet", "main");
        repo.Run("branch", "-m", "renamed");
        Assert.All((await LogAsync(root)).Entries, entry => Assert.Contains(entry.Commit, c => c != '0'));
    }

    [Theory]
    [InlineData("clone: from https://user:s3cret@example.com/team/app.git", "clone: from example.com/team/app")]
    [InlineData("pull https://s3cret@example.com/app.git?key=s3cret main: Fast-forward", "pull example.com/app main: Fast-forward")]
    [InlineData("pull https://user:s3/cret@example.com/app.git: Fast-forward", "pull An address that cannot be read: Fast-forward")]
    [InlineData("pull user:s3cret@example.com:app.git: Fast-forward", "pull An address that cannot be read: Fast-forward")]
    [InlineData("pull git@example.com:team/app.git: Fast-forward", "pull example.com/team/app: Fast-forward")]
    [InlineData("pull ext::sh -c s3cret main: Fast-forward", "pull ext::…")]
    [InlineData("pull origin main: Fast-forward", "pull origin main: Fast-forward")]
    [InlineData("commit: Use std::vector and see https://s3cret@example.com/x", "commit: Use std::vector and see https://example.com/x")]
    [InlineData("commit: \u001b[31mred", "commit: red")]
    public async Task AddressesAreShownWithoutSecrets(string recorded, string shown)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var tip = repo.Run("rev-parse", "HEAD");
        File.WriteAllText(PathOf(repo, ".git/logs/HEAD"), $"{tip} {tip} Fixture <test@example.invalid> 1735689600 +0000\t{recorded}\n");
        var entry = Assert.Single((await LogAsync(root)).Entries);
        Assert.Equal(shown, entry.Recorded);
        Assert.DoesNotContain("s3", entry.ToString());
    }

    [Theory]
    [InlineData("refs/remotes/origin/main")]
    [InlineData("refs/heads/../../config")]
    [InlineData("../config")]
    public async Task OnlyHeadAndLocalBranchesHaveALogToRead(string reference)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        await Assert.ThrowsAsync<InvalidDataException>(() => LogAsync(root, reference));
    }

    [Theory]
    [InlineData("sha1")]
    [InlineData("sha256")]
    public async Task AKeptCommitSurvivesCleanupAndIsRemovedOnlyWhenAsked(string format)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo, format);
        var lost = Commit(repo, "lost");
        var before = State(repo);
        var kept = await Writer.KeepAsync(root, lost, RecoveryKind.Amend, Token);
        Assert.Equal(before, State(repo));
        Assert.Equal((lost, RecoveryKind.Amend), (kept.Commit, kept.Kind));
        Assert.Equal(lost, repo.Run("rev-parse", kept.Name));

        repo.Run("commit", "--quiet", "--amend", "-m", "Better");
        repo.Run("update-ref", "refs/repolark/replaced/" + lost, lost);
        repo.Run("reflog", "expire", "--expire=now", "--expire-unreachable=now", "--all");
        repo.Run("gc", "--quiet", "--prune=now");
        var listed = await Reader.KeptAsync(root, Token);
        Assert.Equal([RecoveryKind.Amend, RecoveryKind.Replace], listed.Select(k => k.Ref.Kind));
        Assert.Equal(kept, listed[0].Ref);
        Assert.All(listed, k => Assert.Equal((CommitKeeper.Recovery, "lost"), (k.Keeper, k.Details!.Subject)));

        await Assert.ThrowsAsync<RefusedException>(() =>
            Writer.RemoveKeptAsync(root, kept with { Commit = repo.Run("rev-parse", "HEAD") }, Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => Writer.RemoveKeptAsync(root, new("refs/heads/main", lost, RecoveryKind.Other, null), Token));
        await Writer.RemoveKeptAsync(root, kept, Token);
        await Writer.RemoveKeptAsync(root, listed[1].Ref, Token);
        Assert.Empty(await Reader.KeptAsync(root, Token));
        await Assert.ThrowsAsync<RefusedException>(() => Writer.RemoveKeptAsync(root, kept, Token));
        Assert.Equal("refs/heads/main", repo.Run("for-each-ref", "--format=%(refname)"));
    }

    // A write that stands in for amending, resetting or rebasing.
    private static async Task RewriteAsync(Repository root, RepositoryFixture repo, string commit)
    {
        await Writer.KeepAsync(root, commit, RecoveryKind.Reset, Token);
        repo.Run("reset", "--quiet", "--hard", "HEAD~1");
    }

    [Theory]
    [InlineData("locked")]
    [InlineData("in the way")]
    [InlineData("refused by a hook")]
    [InlineData("gone")]
    public async Task ARewriteIsBlockedWhenTheOldCommitCannotBeKept(string problem)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var tip = Commit(repo, "second");
        var asked = tip;
        switch (problem)
        {
            case "locked":
                Directory.CreateDirectory(PathOf(repo, ".git/refs/repolark"));
                // The name has the time in it, so this takes the folder that its lock would go in.
                File.WriteAllText(PathOf(repo, ".git/refs/repolark/recovery"), "");
                break;
            case "in the way":
                repo.Run("update-ref", "refs/repolark/recovery", tip);
                break;
            case "refused by a hook":
                var hook = PathOf(repo, ".git/hooks/reference-transaction");
                Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
                File.WriteAllText(hook, "#!/bin/sh\necho Not today >&2\n[ \"$1\" != prepared ]\n");
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                break;
            default:
                asked = new('c', 40);
                break;
        }
        var before = State(repo);
        var blocked = await Assert.ThrowsAsync<RecoveryException>(() => RewriteAsync(root, repo, asked));
        Assert.Contains("nothing was changed", blocked.Message);
        Assert.NotEmpty(blocked.Detail);
        Assert.Equal(before, State(repo));
        Assert.Equal(tip, repo.Run("rev-parse", "refs/heads/main"));
        Assert.DoesNotContain("-reset", repo.Run("for-each-ref"));
    }

    [Fact]
    public async Task KeptCommitsAreNoBranchesTagsOrLabelsAndAreNeverPushedOrCloned()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        using var copy = new RepositoryFixture();
        Prepare(remote);
        remote.Run("switch", "--quiet", "--detach");
        local.Run("clone", "--quiet", remote.Root, ".");
        local.Run("config", "user.name", "Fixture");
        local.Run("config", "user.email", "test@example.invalid");
        var root = new Repository(local.Root);
        var tip = Commit(local, "second");

        async Task<string> ShownAsync()
        {
            var refs = await Reader.RefsAsync(root, Token);
            var history = await Reader.HistoryAsync(root, tip, 0, Token);
            var branches = await Reader.BranchesAsync(root, Token);
            return string.Join('\n', [.. refs.Branches, .. refs.Tags, .. refs.RemoteBranches.Select(b => b.ToString()),
                .. refs.Commits.Select(c => c.ToString()), .. history.LabelsById!.Select(l => l.ToString()),
                .. branches.Branches.Select(b => b.ToString())]);
        }
        var before = await ShownAsync();
        var kept = await Writer.KeepAsync(root, tip, RecoveryKind.Rebase, Token);
        Assert.Equal(before, await ShownAsync());

        var sync = new GitRemoteSync(GitReader.Discover()!);
        await sync.PushAsync(root, interactive: false, null, Token);
        Assert.Equal(tip, remote.Run("rev-parse", "refs/heads/main"));
        Assert.Equal("refs/heads/main", remote.Run("for-each-ref", "--format=%(refname)"));
        // A fetch that prunes leaves them alone.
        await sync.FetchAsync(root, prune: true, interactive: false, null, Token);
        Assert.Equal(tip, local.Run("rev-parse", kept.Name));
        copy.Run("clone", "--quiet", local.Root, ".");
        Assert.DoesNotContain("repolark", copy.Run("for-each-ref"));
    }
}
