using System.Net;
using System.Net.Sockets;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// One bare remote with two clones, and a second remote. Nothing leaves this computer.
public sealed class ChosenRemoteTests : IDisposable
{
    private readonly RepositoryFixture _origin = new();
    private readonly RepositoryFixture _fork = new();
    private readonly RepositoryFixture _other = new();
    private readonly RepositoryFixture _local = new();
    private readonly GitRemoteSync _sync = new(GitReader.Discover()!);
    private readonly GitReader _reader = new(GitReader.Discover()!);

    public ChosenRemoteTests()
    {
        foreach (var bare in new[] { _origin, _fork })
            bare.Run("init", "--bare", "--initial-branch=main", "--object-format=sha1", "--template=");
        _other.Initialize();
        _other.Run("remote", "add", "origin", _origin.Root);
        _other.Run("push", "--quiet", "--set-upstream", "origin", "main");
        _other.Run("push", "--quiet", _fork.Root, "main");
        _local.Run("clone", "--quiet", _origin.Root, ".");
        _local.Run("config", "credential.helper", "");
        _local.Run("remote", "add", "fork", _fork.Root);
    }

    public void Dispose()
    {
        foreach (var repository in new[] { _origin, _fork, _other, _local }) repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private Repository Local => new(_local.Root);

    private void Publish(string file)
    {
        File.WriteAllText(Path.Combine(_other.Root, file), "text\n");
        _other.Run("add", "--", file);
        _other.Run("commit", "--quiet", "-m", $"Add {file}");
        _other.Run("push", "--quiet");
    }

    private Task FetchAsync(string remote, CancellationToken? token = null) =>
        _sync.FetchRemoteAsync(Local, remote, prune: true, interactive: true, null, token ?? Token);

    private async Task<(int?, int?)> CountsAsync(string? root = null)
    {
        var status = await _reader.ReadAsync(new(root ?? _local.Root), Token);
        return (status.Ahead, status.Behind);
    }

    [Fact]
    public async Task CountsAreStaleUntilTheirRemoteIsFetchedAndNoFileOrIndexChanges()
    {
        Publish("a.txt");
        Publish("b.txt");
        File.WriteAllText(Path.Combine(_local.Root, "hello world.txt"), "edited\n");
        File.WriteAllText(Path.Combine(_local.Root, "staged.txt"), "staged\n");
        _local.Run("add", "--", "staged.txt");
        var index = Path.Combine(_local.Root, ".git", "index");
        var before = (Status: _local.Run("status", "--porcelain"), Head: _local.Run("rev-parse", "HEAD"), Staged: _local.Run("ls-files", "-s"));
        var bytes = await File.ReadAllBytesAsync(index, Token);
        Assert.Equal((0, 0), await CountsAsync());

        await FetchAsync("fork");
        Assert.Equal((0, 0), await CountsAsync());
        Assert.Contains("fork/main", _local.Run("branch", "-r"));
        await FetchAsync("origin");
        Assert.Equal((0, 2), await CountsAsync());

        Assert.Equal(before, (_local.Run("status", "--porcelain"), _local.Run("rev-parse", "HEAD"), _local.Run("ls-files", "-s")));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(index, Token));
        Assert.Equal("edited\n", await File.ReadAllTextAsync(Path.Combine(_local.Root, "hello world.txt"), Token));
        Assert.False(File.Exists(Path.Combine(_local.Root, "a.txt")));
    }

    [Fact]
    public async Task ALinkedWorktreeSeesWhatWasFetchedInAnother()
    {
        var linked = Path.Combine(_local.Root, "linked");
        _local.Run("worktree", "add", "--quiet", "-b", "side", linked, "origin/main");
        Publish("a.txt");
        await FetchAsync("origin");
        Assert.Equal((0, 1), await CountsAsync(linked));
    }

    [Fact]
    public async Task ABranchWithoutAnUpstreamCanBeFetchedAndHasNoCounts()
    {
        _local.Run("branch", "--unset-upstream");
        Publish("a.txt");
        await FetchAsync("origin");
        Assert.Equal((null, null), await CountsAsync());
        Assert.Equal(_other.Run("rev-parse", "HEAD"), _local.Run("rev-parse", "origin/main"));
    }

    [Fact]
    public async Task RemotesAreReadAsGitWillUseThem()
    {
        _local.Run("config", "branch.main.remote", "fork");
        _local.Run("remote", "add", "many", "https://me:s3cret@example.invalid/one.git");
        _local.Run("remote", "set-url", "--add", "many", "git@example.invalid:two.git");
        _local.Run("remote", "set-url", "--add", "--push", "many", "short:three.git");
        _local.Run("remote", "set-url", "--add", "--push", "many", "/srv/four.git");
        _local.Run("config", "url.ssh://git@example.invalid/.insteadOf", "short:");
        _local.Run("config", "remote.empty.fetch", "+refs/heads/*:refs/remotes/empty/*");
        _local.Run("config", "remote.-x.url", "https://example.invalid/x");
        _local.Run("config", "remote.program.url", "https://example.invalid/x");
        _local.Run("config", "remote.program.vcs", "hg");

        var remotes = (await _reader.RemotesAsync(Local, Token)).ToDictionary(remote => remote.Name);
        Assert.Equal(["-x", "empty", "fork", "many", "origin", "program"], remotes.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("fork", Assert.Single(remotes.Values, remote => remote.IsDefault).Name);
        var many = remotes["many"];
        Assert.Equal(["example.invalid/one", "example.invalid/two"], many.FetchUrls.Select(url => url.Display));
        Assert.Equal([("example.invalid/three", RemoteTransport.Ssh), ("/srv/four.git", RemoteTransport.Local)],
            many.PushUrls.Select(url => (url.Display, url.Transport)));
        Assert.Equal(_origin.Root, Assert.Single(remotes["origin"].PushUrls).Display);
        Assert.Empty(remotes["empty"].FetchUrls);
        Assert.Equal(["-x", "empty", "program"], remotes.Values.Where(r => r.Blocked != null).Select(r => r.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain("s3cret", string.Join('\n', remotes.Values.SelectMany(r => r.FetchUrls.Concat(r.PushUrls))));
    }

    [Fact]
    public async Task ARemoteThatRunsAProgramIsNeverFetchedByNameOrByDefault()
    {
        var ran = Path.Combine(_local.Root, "ran");
        var command = "ext::sh -c \"touch% ran\"";
        _local.Run("config", "protocol.ext.allow", "always");
        _local.Run("remote", "add", "direct", command);
        // Rewriting turns a harmless address into a command.
        _local.Run("config", $"url.{command}.insteadOf", "https://example.invalid/");
        _local.Run("remote", "add", "rewritten", "https://example.invalid/");
        _local.Run("remote", "add", "unknown", "nothere::x");
        _local.Run("config", "remote.-x.url", _origin.Root);
        foreach (var name in new[] { "direct", "rewritten", "unknown", "-x" })
        {
            var ex = await Assert.ThrowsAsync<SyncException>(() => FetchAsync(name));
            Assert.StartsWith("RepoLark does not fetch from this remote.", ex.Detail);
            Assert.DoesNotContain("touch", ex.ToString());
        }
        _local.Run("config", "branch.main.remote", "direct");
        await Assert.ThrowsAsync<SyncException>(() => _sync.FetchAsync(Local, true, true, null, Token));
        Assert.False(File.Exists(ran));
    }

    // Answers every request with 401, or accepts and never answers.
    private static TcpListener Listen(bool refuse)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _ = Task.Run(async () =>
        {
            var held = new List<TcpClient>();
            try
            {
                while (true)
                {
                    var client = await listener.AcceptTcpClientAsync();
                    held.Add(client);
                    if (!refuse) continue;
                    var stream = client.GetStream();
                    await stream.ReadAtLeastAsync(new byte[4096], 1, throwOnEndOfStream: false);
                    await stream.WriteAsync("HTTP/1.1 401 Unauthorized\r\nWWW-Authenticate: Basic realm=\"x\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
                    client.Close();
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException)
            {
                foreach (var client in held) client.Dispose();
            }
        });
        return listener;
    }

    private static string Url(TcpListener listener) => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/app.git";

    [Fact]
    public async Task TheUsersHelperIsAskedAndItsFailureNeverWaitsForAPrompt()
    {
        using var server = Listen(refuse: true);
        _local.Run("remote", "set-url", "fork", Url(server));
        _local.Run("config", "--add", "credential.helper", "!f() { echo asked >> helper.txt; exit 1; }; f");
        // Without a window, so that a desktop's own password dialog cannot open during the test.
        var ex = await Assert.ThrowsAsync<SyncException>(() =>
            _sync.FetchRemoteAsync(Local, "fork", true, interactive: false, null, Token).WaitAsync(TimeSpan.FromSeconds(30), Token));
        Assert.Equal(SyncFailure.SignIn, ex.Kind);
        Assert.True(File.Exists(Path.Combine(_local.Root, "helper.txt")));
    }

    [Fact]
    public async Task AnUnavailableOrStoppedRemoteLeavesTheOtherOneUsable()
    {
        Publish("a.txt");
        _local.Run("remote", "set-url", "fork", "http://127.0.0.1:1/app.git");
        Assert.Equal(SyncFailure.Offline, (await Assert.ThrowsAsync<SyncException>(() => FetchAsync("fork"))).Kind);

        using var server = Listen(refuse: false);
        _local.Run("remote", "set-url", "fork", Url(server));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        stop.CancelAfter(TimeSpan.FromSeconds(1));
        var refs = _local.Run("for-each-ref");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FetchAsync("fork", stop.Token));
        Assert.Equal(refs, _local.Run("for-each-ref"));
        Assert.Equal((0, 0), await CountsAsync());
        await FetchAsync("origin");
        Assert.Equal((0, 1), await CountsAsync());
    }
}
