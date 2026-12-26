using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// Two clones of one bare repository on disk.
public sealed class BranchComparisonTests : IDisposable
{
    private readonly RepositoryFixture _remote = new();
    private readonly RepositoryFixture _other = new();
    private readonly RepositoryFixture _local = new();
    private readonly GitRemoteSync _sync = new(GitReader.Discover()!);
    private readonly GitReader _reader = new(GitReader.Discover()!);

    public BranchComparisonTests()
    {
        _remote.Run("init", "--bare", "--initial-branch=main", "--object-format=sha1", "--template=");
        _other.Initialize();
        _other.Run("remote", "add", "origin", _remote.Root);
        _other.Run("push", "--quiet", "--set-upstream", "origin", "main");
        _local.Run("clone", "--quiet", _remote.Root, ".");
    }

    public void Dispose()
    {
        _remote.Dispose();
        _other.Dispose();
        _local.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private Repository Local => new(_local.Root);
    private static string Head(RepositoryFixture repository) => repository.Run("rev-parse", "HEAD").Trim();

    private static void Commit(RepositoryFixture repository, string file, string text = "text\n")
    {
        var path = Path.Combine(repository.Root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        repository.Run("add", "--", file);
        repository.Run("commit", "--quiet", "-m", $"Change {file}");
    }

    private void Publish(string file, string text = "text\n")
    {
        Commit(_other, file, text);
        _other.Run("push", "--quiet");
    }

    private async Task<(PullState, BranchComparison)> Look()
    {
        await _sync.FetchAsync(Local, false, false, null, Token);
        var state = await _sync.ReadPullStateAsync(Local, Token);
        var comparison = await _reader.CompareAsync(Local, state.Head!, state.UpstreamHead!, Token);
        Assert.Equal(state.Relation, comparison.Relation);
        Assert.Equal((state.Ahead, state.Behind), (comparison.Ahead, comparison.Behind));
        return (state, comparison);
    }

    [Theory]
    [InlineData(0, 0, BranchRelation.Equal)]
    [InlineData(2, 0, BranchRelation.Ahead)]
    [InlineData(0, 2, BranchRelation.Behind)]
    [InlineData(1, 2, BranchRelation.Diverged)]
    public async Task ListsWhatOnlyOneSideHasAndPullsOnlyForward(int mine, int theirs, BranchRelation relation)
    {
        var parted = Head(_local);
        for (var i = 1; i <= mine; i++) Commit(_local, $"mine{i}.txt");
        for (var i = 1; i <= theirs; i++) Publish($"theirs{i}.txt");
        var before = Head(_local);
        var (state, comparison) = await Look();
        Assert.Equal(relation, comparison.Relation);
        Assert.Equal((before, Head(_other)), (comparison.Ours, comparison.Theirs));
        Assert.Equal(Enumerable.Range(1, mine).Reverse().Select(i => $"Change mine{i}.txt"), comparison.OnlyOurs.Select(c => c.Subject));
        Assert.Equal(Enumerable.Range(1, theirs).Reverse().Select(i => $"Change theirs{i}.txt"), comparison.OnlyTheirs.Select(c => c.Subject));
        Assert.Equal(Enumerable.Range(1, theirs).Select(i => new FileChange($"theirs{i}.txt", "A.")), comparison.Files);
        Assert.Equal(parted, comparison.Base!.Id);

        // The branch ends where it was, or on exactly the commit that was compared.
        var pulled = await _sync.FastForwardAsync(Local, state, allowUncommitted: true, Token);
        Assert.Equal(relation == BranchRelation.Diverged ? null : theirs, pulled);
        Assert.Equal(relation == BranchRelation.Behind ? comparison.Theirs : before, Head(_local));
        Assert.Equal("", _local.Run("rev-list", "--merges", "HEAD"));
    }

    [Fact]
    public async Task UnrelatedHistoriesAreToldApartAndNeverCombined()
    {
        _other.Run("checkout", "--quiet", "--orphan", "fresh");
        Commit(_other, "fresh.txt");
        _other.Run("push", "--quiet", "--force", "origin", "fresh:main");
        var before = Head(_local);
        var (state, comparison) = await Look();
        Assert.Equal(BranchRelation.Unrelated, comparison.Relation);
        Assert.Null(comparison.Base);
        Assert.Equal((1, 1), (comparison.OnlyOurs.Count, comparison.OnlyTheirs.Count));
        Assert.Null(await _sync.FastForwardAsync(Local, state, true, Token));
        foreach (var rebase in new[] { false, true })
            await Assert.ThrowsAsync<RefusedException>(() => _sync.IntegrateAsync(Local, state, rebase, Token));
        Assert.Equal(before, Head(_local));
        Assert.Equal(PullSkip.Diverged, Assert.Single(await BulkPull.RunAsync(_sync, [Local], false, null, null, Token)).Skipped);
    }

    [Fact]
    public async Task AnUpstreamThatMovedAfterTheReviewIsNotPulled()
    {
        Publish("a.txt");
        var before = Head(_local);
        var (state, comparison) = await Look();
        // On the remote only: the reviewed commit is still what arrives.
        Publish("b.txt");
        Assert.Equal(1, await _sync.FastForwardAsync(Local, state, true, Token));
        Assert.Equal(comparison.Theirs, Head(_local));

        // Fetched meanwhile as well: nothing is.
        _local.Run("reset", "--quiet", "--hard", before);
        _local.Run("fetch", "--quiet");
        Assert.Null(await _sync.FastForwardAsync(Local, state, true, Token));
        Assert.Equal(before, Head(_local));
    }

    [Theory]
    [InlineData("edited")]
    [InlineData("staged")]
    [InlineData("untracked")]
    [InlineData("folder")]
    public async Task ChangesInTheWayAreFoundAndKept(string how)
    {
        var theirs = how switch { "untracked" => "new.txt", "folder" => "new/file.txt", _ => "hello world.txt" };
        var mine = how == "folder" ? "new" : theirs;
        Publish(theirs, "theirs\n");
        var path = Path.Combine(_local.Root, mine);
        File.WriteAllText(path, "mine\n");
        File.WriteAllText(Path.Combine(_local.Root, "elsewhere.txt"), "mine\n");
        if (how == "staged") _local.Run("add", "--", mine);
        var before = Head(_local);
        var (state, comparison) = await Look();
        var status = await _reader.ReadAsync(Local, Token);
        Assert.Equal(mine, Assert.Single(BranchComparison.Overlap(comparison.Files!, status.Files)).Path);
        // Git agrees, and changes nothing.
        await Assert.ThrowsAsync<GitException>(() => _sync.FastForwardAsync(Local, state, true, Token));
        Assert.Equal((before, "mine\n"), (Head(_local), File.ReadAllText(path)));
        Assert.Equal(status.Files, (await _reader.ReadAsync(Local, Token)).Files);
    }

    [Fact]
    public async Task ARenameIsBothOfItsNames()
    {
        _other.Run("mv", "hello world.txt", "renamed.txt");
        _other.Run("commit", "--quiet", "-m", "Rename");
        _other.Run("push", "--quiet");
        var (_, comparison) = await Look();
        Assert.Equal([new("hello world.txt", "D."), new("renamed.txt", "A.")], comparison.Files!);
    }

    [Fact]
    public async Task AMissingTrackingRefLeavesNothingToCompare()
    {
        _local.Run("update-ref", "-d", "refs/remotes/origin/main");
        var state = await _sync.ReadPullStateAsync(Local, Token);
        Assert.Null(state.Relation);
        Assert.Equal(PullSkip.UpstreamGone, BulkPull.Check(state));
        await Assert.ThrowsAsync<InvalidDataException>(() => _reader.CompareAsync(Local, state.Head!, "main", Token));
    }

    [Fact]
    public async Task CancelingBeforeThePullChangesNothing()
    {
        Publish("a.txt");
        var before = Head(_local);
        var (state, comparison) = await Look();
        var stopped = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _reader.CompareAsync(Local, comparison.Ours, comparison.Theirs, stopped));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _sync.FastForwardAsync(Local, state, true, stopped));
        Assert.Equal(before, Head(_local));
    }

    [Fact]
    public async Task APartialCloneCanStillBeCompared()
    {
        _remote.Run("config", "uploadpack.allowFilter", "true");
        using var partial = new RepositoryFixture();
        partial.Run("clone", "--quiet", "--no-local", "--filter=blob:none", _remote.Root, ".");
        Publish("hello world.txt", "theirs\n");
        partial.Run("fetch", "--quiet");
        var comparison = await _reader.CompareAsync(new(partial.Root), Head(partial), Head(_other), Token);
        Assert.Equal([new("hello world.txt", "M.")], comparison.Files!);
    }
}
