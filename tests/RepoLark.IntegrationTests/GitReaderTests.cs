using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public class GitReaderTests
{
    [Fact]
    public async Task HistoryLabelsBranchesAndTagsByTargetAndSkipsSymbolicAliases()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        var first = repo.Run("rev-parse", "HEAD");
        repo.Run("tag", "-a", "v1", "-m", "Release");
        repo.Run("branch", "topic/東京");
        repo.Run("commit", "--allow-empty", "-m", "Next");
        var head = repo.Run("rev-parse", "HEAD");
        repo.Run("tag", "preview");
        repo.Run("update-ref", "refs/remotes/origin/main", head);
        repo.Run("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
        var page = await Git.HistoryAsync(new(repo.Root), head, 0, TestContext.Current.CancellationToken);
        Assert.NotNull(page.LabelsById);
        Assert.Equal("Branch topic/東京 · Tag v1", page.LabelsById[first]);
        Assert.Equal("Branch main · Remote origin/main · Tag preview", page.LabelsById[head]);
    }

    [Fact]
    public async Task SummaryReportsSyncRemoteHostAndLastCommit()
    {
        using var repo = new RepositoryFixture();
        repo.Run("init", "--initial-branch=main", "--object-format=sha1", "--template=");
        var token = TestContext.Current.CancellationToken;
        var root = new Core.Repository(repo.Root);
        var unborn = await Git.SummaryAsync(root, token);
        Assert.Equal((null, null, null, null), (unborn.LastCommit, unborn.RemoteHost, unborn.Status.Upstream, unborn.Status.Ahead));

        repo.Run("commit", "--allow-empty", "-m", "Shared");
        var shared = repo.Run("rev-parse", "HEAD");
        repo.Run("commit", "--allow-empty", "-m", "Theirs");
        repo.Run("remote", "add", "origin", "https://example.invalid/web.git");
        repo.Run("remote", "add", "team/fork", "https://user:secret@gitlab.com/acme/web.git");
        repo.Run("update-ref", "refs/remotes/team/fork/main", "HEAD");
        Assert.Equal("example.invalid", (await Git.SummaryAsync(root, token)).RemoteHost);
        repo.Run("branch", "--set-upstream-to=team/fork/main");
        repo.Run("reset", "--soft", shared);
        repo.Run("commit", "--allow-empty", "-m", "Mine 1");
        repo.Run("commit", "--allow-empty", "-m", "Mine 2");
        var summary = await Git.SummaryAsync(root, token);
        Assert.Equal(("team/fork/main", 2, 1), (summary.Status.Upstream, summary.Status.Ahead, summary.Status.Behind));
        Assert.Equal("gitlab.com", summary.RemoteHost);
        var time = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(time, summary.LastCommit);
        Assert.Equal(time, (await Git.HistoryAsync(root, summary.Status.Head!, 0, token)).Commits[0].When);

        repo.Run("update-ref", "-d", "refs/remotes/team/fork/main");
        var gone = (await Git.SummaryAsync(root, token)).Status;
        Assert.Equal(("team/fork/main", null, null), (gone.Upstream, gone.Ahead, gone.Behind));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => Git.SummaryAsync(new(Path.Combine(repo.Root, "missing")), token));
    }

    [Fact]
    public async Task CommitFilesCompareToFirstParentAndPreservePaths()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        var token = TestContext.Current.CancellationToken;
        var root = new Core.Repository(repo.Root);
        repo.Run("checkout", "-b", "topic");
        repo.Run("mv", "--", "hello world.txt", "-東京 file.txt");
        repo.Run("commit", "-m", "Rename");
        repo.Run("checkout", "main");
        repo.Run("commit", "--allow-empty", "-m", "Empty");
        repo.Run("merge", "--no-ff", "topic", "-m", "Merge");
        var page = await Git.HistoryAsync(root, repo.Run("rev-parse", "HEAD"), 0, token);
        var merge = page.Commits[0];
        var renamed = Assert.Single(await Git.CommitFilesAsync(root, merge, token));
        Assert.Equal("Renamed", renamed.Action);
        Assert.Equal("hello world.txt → -東京 file.txt", renamed.DisplayPath);
        Assert.Contains("rename from hello world.txt", await Git.CommitDiffAsync(root, merge, renamed, token));
        var initial = page.Commits[^1];
        var reverse = Assert.Single(await Git.CommitFilesAsync(root, initial, token, merge.Id));
        Assert.Equal("-東京 file.txt → hello world.txt", reverse.DisplayPath);
        Assert.Contains("rename to hello world.txt", await Git.CommitDiffAsync(root, initial, reverse, token, merge.Id));
        Assert.Contains("+first", await Git.CommitDiffAsync(root, initial, reverse with { OriginalPath = null }, token));
        Assert.Empty(await Git.CommitFilesAsync(root, merge, token, merge.Parents[1]));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Git.CommitFilesAsync(root, initial, token, "--help"));
        var empty = page.Commits.Single(c => c.Subject == "Empty");
        Assert.Empty(await Git.CommitFilesAsync(root, empty, token));
        Assert.Equal("Added", Assert.Single(await Git.CommitFilesAsync(root, page.Commits[^1], token)).Action);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Git.CommitFilesAsync(root, merge with { Parents = ["--help"] }, token));
    }

    [Fact]
    public async Task DiffUsesLiteralPathsAndLimitsLargePatches()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        var token = TestContext.Current.CancellationToken;
        var root = new Core.Repository(repo.Root);
        File.WriteAllText(Path.Combine(repo.Root, "[a]"), "literal\n");
        File.WriteAllText(Path.Combine(repo.Root, "a"), "unrelated\n");
        File.WriteAllBytes(Path.Combine(repo.Root, "binary"), [0, 1, 2]);
        File.WriteAllText(Path.Combine(repo.Root, "large"), new string('x', 2 * 1024 * 1024));
        repo.Run("add", ".");
        repo.Run("commit", "-m", "Add fixtures");
        var commit = (await Git.HistoryAsync(root, repo.Run("rev-parse", "HEAD"), 0, token)).Commits[0];
        var patch = await Git.CommitDiffAsync(root, commit, new("[a]", "A."), token);
        Assert.Contains("+literal", patch);
        Assert.DoesNotContain("unrelated", patch);
        Assert.Contains("Binary files", await Git.CommitDiffAsync(root, commit, new("binary", "A."), token));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Git.CommitDiffAsync(root, commit, new("large", "A."), token));
    }

    [Fact]
    public async Task HistoryCrossesMergeBoundaryAndRejectsMovedHead()
    {
        using var repo = new RepositoryFixture();
        repo.Run("init", "-b", "main", "--template=");
        var token = TestContext.Current.CancellationToken;
        Assert.Null((await Git.ReadAsync(new(repo.Root), token)).Head);
        var data = new System.Text.StringBuilder();
        for (int i = 1; i <= 203; i++)
        {
            data.Append($"commit refs/heads/main\nmark :{i}\ncommitter Fixture <test@example.invalid> 1700000000 +0000\ndata 5\nrow {i % 10}\n");
            if (i > 1) data.Append($"from :{(i == 3 ? 1 : i - 1)}\n");
            if (i == 4) data.Append("merge :2\n");
            data.Append('\n');
        }
        repo.Import(data.ToString());
        var root = new Core.Repository(repo.Root);
        var head = Assert.IsType<string>((await Git.ReadAsync(root, token)).Head);
        var first = await Git.HistoryAsync(root, head, 0, token);
        Assert.True(first.HasMore);
        Assert.Equal(200, first.Commits.Count);
        Assert.Equal(head, first.Commits[0].Id);
        var merge = first.Commits[^1];
        Assert.Equal("row 4", merge.Subject);
        Assert.Equal("Fixture", merge.Author);
        Assert.Equal("2023-11-14", merge.Date);
        var next = await Git.HistoryAsync(root, head, 200, token);
        Assert.Null(next.LabelsById);
        Assert.False(next.HasMore);
        Assert.Equal(3, next.Commits.Count);
        Assert.Equal(2, merge.Parents.Length);
        Assert.Equal(merge.Parents.Order(), next.Commits.Take(2).Select(c => c.Id).Order());
        Assert.Empty(next.Commits[^1].Parents);
        repo.Run("checkout", "--detach", merge.Id);
        await Assert.ThrowsAsync<IOException>(() => Git.HistoryAsync(root, head, 200, token));
    }

    [Fact]
    public async Task RefsGroupBranchesRemotesTagsStashesAndSubmodules()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        var token = TestContext.Current.CancellationToken;
        var root = new Core.Repository(repo.Root);
        var empty = await Git.RefsAsync(root, token);
        Assert.Equal("main", empty.CurrentBranch);
        Assert.Equal(["main"], empty.Branches);
        Assert.Empty(empty.Tags);
        Assert.Empty(empty.Stashes);
        Assert.Empty(empty.Submodules);

        var head = repo.Run("rev-parse", "HEAD");
        repo.Run("branch", "feat/login");
        repo.Run("branch", "fix/東京");
        repo.Run("tag", "v1.9.0");
        repo.Run("tag", "v1.10.0");
        repo.Run("tag", "v1.2.0");
        repo.Run("update-ref", "refs/remotes/origin/main", head);
        repo.Run("update-ref", "refs/remotes/origin/feat/login", head);
        repo.Run("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
        File.AppendAllText(Path.Combine(repo.Root, "hello world.txt"), "more\n");
        repo.Run("stash", "push", "-m", "Keep this: for later");
        File.WriteAllText(Path.Combine(repo.Root, ".gitmodules"),
            "[submodule \"vendor.one\"]\n\tpath = libs/zeta\n\turl = ../one\n[submodule \"two\"]\n\tpath = libs/alpha\n\turl = ../two\n");

        var refs = await Git.RefsAsync(root, token);
        Assert.Equal("main", refs.CurrentBranch);
        Assert.Equal(["feat/login", "fix/東京", "main"], refs.Branches);
        Assert.Equal([new("origin", "feat/login"), new("origin", "main")], refs.RemoteBranches);
        Assert.Equal(["v1.10.0", "v1.9.0", "v1.2.0"], refs.Tags);
        Assert.StartsWith("stash@{0}: ", Assert.Single(refs.Stashes));
        Assert.Contains("Keep this: for later", refs.Stashes[0]);
        Assert.Equal(["libs/alpha", "libs/zeta"], refs.Submodules);

        File.WriteAllText(Path.Combine(repo.Root, ".gitmodules"), "");
        Assert.Empty((await Git.RefsAsync(root, token)).Submodules);
        repo.Run("checkout", "--detach");
        Assert.Null((await Git.RefsAsync(root, token)).CurrentBranch);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
            Git.RefsAsync(new(Path.Combine(repo.Root, "missing")), token));
    }

    [Fact]
    public async Task WorkingDiffSeparatesIndexFromWorktreeAndUsesLiteralPaths()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        var token = TestContext.Current.CancellationToken;
        var root = new Core.Repository(repo.Root);
        var file = Path.Combine(repo.Root, "hello world.txt");
        File.AppendAllText(file, "staged\n");
        repo.Run("add", "--", "hello world.txt");
        File.AppendAllText(file, "unstaged\n");
        File.WriteAllText(Path.Combine(repo.Root, "[a]"), "literal\n");
        File.WriteAllText(Path.Combine(repo.Root, "a"), "unrelated\n");
        repo.Run("add", "--intent-to-add", "--", "[a]", "a");
        var edited = new Core.FileChange("hello world.txt", "MM");

        var unstaged = await Git.WorkingDiffAsync(root, edited, staged: false, token);
        Assert.Contains("+unstaged", unstaged);
        Assert.DoesNotContain("+staged", unstaged);
        var cached = await Git.WorkingDiffAsync(root, edited, staged: true, token);
        Assert.Contains("+staged", cached);
        Assert.DoesNotContain("unstaged", cached);

        var literal = await Git.WorkingDiffAsync(root, new("[a]", ".A"), staged: false, token);
        Assert.Contains("+literal", literal);
        Assert.DoesNotContain("unrelated", literal);

        File.WriteAllText(Path.Combine(repo.Root, "new.txt"), "first\nsecond\n");
        File.WriteAllText(Path.Combine(repo.Root, "empty"), "");
        var added = await Git.WorkingDiffAsync(root, new("new.txt", "??"), staged: false, token);
        Assert.Contains("+first", added);
        Assert.Contains("+second", added);
        Assert.Contains("new file mode", await Git.WorkingDiffAsync(root, new("empty", "??"), staged: false, token));
        await Assert.ThrowsAsync<Core.GitException>(() =>
            Git.WorkingDiffAsync(root, new("missing", "??"), staged: false, token));

        File.WriteAllText(Path.Combine(repo.Root, "kept"), "removed line\n");
        repo.Run("add", "--", "kept");
        File.Delete(Path.Combine(repo.Root, "kept"));
        Assert.Contains("-removed line", await Git.WorkingDiffAsync(root, new("kept", "AD"), staged: false, token));

        repo.Run("reset", "--quiet");
        repo.Run("mv", "--", "hello world.txt", "renamed.txt");
        var renamed = new Core.FileChange("renamed.txt", "R.", "hello world.txt");
        var rename = await Git.WorkingDiffAsync(root, renamed, staged: true, token);
        Assert.Contains("rename from hello world.txt", rename);
        Assert.Contains("rename to renamed.txt", rename);

        repo.Run("rm", "--cached", "--force", "--quiet","--", "renamed.txt");
        var deleted = await Git.WorkingDiffAsync(root, new("hello world.txt", "D."), staged: true, token);
        Assert.Contains("deleted file mode", deleted);
        Assert.Contains("\n-", deleted);

        File.WriteAllText(Path.Combine(repo.Root, "large"), new string('x', 2 * 1024 * 1024));
        repo.Run("add", "--intent-to-add", "--", "large");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Git.WorkingDiffAsync(root, new("large", ".A"), staged: false, token));
    }

    private static GitReader Git => new(GitReader.Discover() ?? throw new FileNotFoundException());

    [Fact]
    public async Task DetectsVersionAndReportsMissingGit()
    {
        var token = TestContext.Current.CancellationToken;
        Assert.NotEmpty(await Git.VersionAsync(token));
        var missing = new GitReader(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()));
        await Assert.ThrowsAsync<FileNotFoundException>(() => missing.VersionAsync(token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Git.VersionAsync(new CancellationToken(true)));
    }

    [Fact]
    public async Task DesktopDiscoveryAndCapabilityChecksDoNotNeedAnOpenRepository()
    {
        Assert.Null(await Git.MissingCommandAsync(TestContext.Current.CancellationToken));
        Assert.Equal("switch", GitReader.MissingCommand("status\nrev-parse\nlog\ndiff\nadd\nreset\ncommit\nworktree\n"));
        Assert.Equal("status", GitReader.MissingCommand("status-extra\n"));
        // A desktop launch may have no shell PATH or inherit relative search entries.
        var installed = GitReader.Installed(null).ToArray();
        Assert.Equal(installed, GitReader.Installed("." + Path.PathSeparator + "relative"));
        Assert.All(installed, path => Assert.True(Path.IsPathFullyQualified(path)));
        if (OperatingSystem.IsMacOS()) Assert.Contains("/usr/bin/git", installed);
    }

    [Fact]
    public async Task ReadsUnbornAndDetachedBranches()
    {
        using var repo = new RepositoryFixture();
        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => Git.ReadAsync(new(repo.Root), token));
        repo.Run("init", "-b", "main");
        var empty = await Git.ReadAsync(new(repo.Root), token);
        Assert.Equal("main · No commits", empty.Branch);
        Assert.Empty(empty.Files);
        repo.Run("commit", "--allow-empty", "-m", "First");
        repo.Run("checkout", "--detach");
        Assert.StartsWith("Detached at ", (await Git.ReadAsync(new(repo.Root), token)).Branch);
    }

    [Fact]
    public async Task CountsBothSidesOfEditsAndConsumesOriginalRenamePath()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        var token = TestContext.Current.CancellationToken;
        repo.Run("mv", "hello world.txt", "new name.txt");
        File.AppendAllText(Path.Combine(repo.Root, "new name.txt"), "extra\n");
        File.WriteAllText(Path.Combine(repo.Root, "東京.txt"), "new");
        var status = await Git.ReadAsync(new(repo.Root), token);
        Assert.Equal("main", status.Branch);
        Assert.Equal("No upstream", status.Tracking);
        Assert.Equal(2, status.Files.Count);
        Assert.Contains(status.Files, f => f.Path == "東京.txt" && f.Code == "??");
        var rename = Assert.Single(status.Files, f => f.Staged);
        Assert.True(rename.Unstaged);
        Assert.Equal("Renamed", rename.Action);
        Assert.Equal("hello world.txt → new name.txt", rename.DisplayPath);
    }

    [Fact]
    public async Task ConflictIsSeparateFromNormalEdits()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        var file = Path.Combine(repo.Root, "hello world.txt");
        repo.Run("checkout", "-b", "other");
        File.WriteAllText(file, "left\n");
        repo.Run("commit", "-am", "Left");
        repo.Run("checkout", "main");
        File.WriteAllText(file, "right\n");
        repo.Run("commit", "-am", "Right");
        repo.RunExpecting(1, "merge", "other");
        var change = Assert.Single((await Git.ReadAsync(new(repo.Root), TestContext.Current.CancellationToken)).Files);
        Assert.True(change.Conflict);
        Assert.False(change.Staged);
        Assert.False(change.Unstaged);
    }

    [Fact]
    public void HandlesOptionalHeadersAndRejectsTruncatedRecords()
    {
        var status = StatusParser.Parse("# branch.oid abc\0# branch.head dev\0# new.header value\0# branch.upstream origin/dev\0# branch.ab +2 -1\01 M. N... 100644 100644 100644 a b file name\0"u8, TestContext.Current.CancellationToken);
        Assert.Equal("origin/dev  +2 -1", status.Tracking);
        Assert.True(Assert.Single(status.Files).Staged);
        Assert.Throws<InvalidDataException>(() => StatusParser.Parse("? incomplete"u8, TestContext.Current.CancellationToken));
    }
}
