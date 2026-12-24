using System.Net;
using System.Net.Sockets;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// Every remote is a bare repository on disk or a server on this computer. Nothing leaves it.
public sealed class RemoteSyncTests : IDisposable
{
    private readonly RepositoryFixture _remote = new();
    private readonly RepositoryFixture _other = new();
    private readonly RepositoryFixture _local = new();
    private readonly GitRemoteSync _sync = new(GitReader.Discover()!);

    public RemoteSyncTests()
    {
        _remote.Run("init", "--bare", "--initial-branch=main", "--object-format=sha1", "--template=");
        _other.Initialize();
        _other.Run("remote", "add", "origin", _remote.Root);
        _other.Run("push", "--quiet", "--set-upstream", "origin", "main");
        _local.Run("clone", "--quiet", _remote.Root, ".");
        // Never the user's saved credentials.
        _local.Run("config", "credential.helper", "");
    }

    public void Dispose()
    {
        _remote.Dispose();
        _other.Dispose();
        _local.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Repository Local => new(_local.Root);

    private static void Commit(RepositoryFixture repository, string file, string text = "text\n")
    {
        File.WriteAllText(Path.Combine(repository.Root, file), text);
        repository.Run("add", "--force", "--", file);
        repository.Run("commit", "--quiet", "-m", $"Change {file}");
    }

    private void Publish(string file, string text = "text\n")
    {
        Commit(_other, file, text);
        _other.Run("push", "--quiet");
    }

    private static string Head(RepositoryFixture repository) => repository.Run("rev-parse", "HEAD").Trim();

    private async Task<PullOutcome> Pull() => Assert.Single(await BulkPull.RunAsync(_sync, [Local], false, null, null, Token));

    // Both sides get commits on the branch, as last fetched.
    private async Task<PullState> Diverge(string branch = "main")
    {
        if (branch != "main")
        {
            _local.Run("switch", "--quiet", "-c", branch);
            _local.Run("push", "--quiet", "--set-upstream", "origin", branch);
            _other.Run("fetch", "--quiet", "origin");
            _other.Run("switch", "--quiet", "-c", branch, $"origin/{branch}");
        }
        Publish("theirs1.txt");
        Publish("theirs2.txt");
        Commit(_local, "mine.txt");
        await _sync.FetchAsync(Local, false, false, null, Token);
        return await _sync.ReadPullStateAsync(Local, Token);
    }

    private string Remote(string branch) => _remote.Run("rev-parse", $"refs/heads/{branch}").Trim();

    [Fact]
    public async Task AfterARefusedPushTheRemotesCommitsCanBeListed()
    {
        var state = await Diverge();
        var ex = await Assert.ThrowsAsync<SyncException>(() => _sync.PushAsync(Local, false, null, Token));
        Assert.Equal(SyncFailure.Refused, ex.Kind);
        var incoming = await new GitReader(GitReader.Discover()!).IncomingAsync(Local, state.Head!, state.UpstreamHead!, Token);
        Assert.Equal(["Change theirs2.txt", "Change theirs1.txt"], incoming.Select(commit => commit.Subject));
    }

    [Fact]
    public async Task ReplacingOverwritesWhatWasSeenAndKeepsACopy()
    {
        var state = await Diverge("feature");
        Assert.True(await _sync.ReplaceAsync(Local, state, false, null, Token));
        Assert.Equal(Head(_local), Remote("feature"));
        Assert.Equal(state.UpstreamHead, _local.Run("rev-parse", $"refs/repolark/replaced/{state.UpstreamHead}").Trim());
        var after = await _sync.ReadPullStateAsync(Local, Token);
        Assert.Equal((0, 0), (after.Ahead, after.Behind));
    }

    [Fact]
    public async Task TheRemotesDefaultBranchIsNeverReplaced()
    {
        var state = await Diverge();
        // The local record of the default branch can be missing or wrong. The remote is asked.
        _local.Run("symbolic-ref", "--delete", "refs/remotes/origin/HEAD");
        var before = Remote("main");
        var ex = await Assert.ThrowsAsync<RefusedException>(() => _sync.ReplaceAsync(Local, state, false, null, Token));
        Assert.Contains("default branch", ex.Message);
        Assert.Equal(before, Remote("main"));
    }

    [Fact]
    public async Task NothingIsReplacedWhenTheRemoteNamesNoDefaultBranch()
    {
        var state = await Diverge("feature");
        _remote.Run("symbolic-ref", "HEAD", "refs/heads/missing");
        var before = Remote("feature");
        await Assert.ThrowsAsync<RefusedException>(() => _sync.ReplaceAsync(Local, state, false, null, Token));
        Assert.Equal(before, Remote("feature"));
    }

    [Fact]
    public async Task CommitsThatArrivedSinceAreNotReplaced()
    {
        var state = await Diverge("feature");
        Publish("later.txt");
        var before = Remote("feature");
        var ex = await Assert.ThrowsAsync<SyncException>(() => _sync.ReplaceAsync(Local, state, false, null, Token));
        Assert.Equal(SyncFailure.Refused, ex.Kind);
        Assert.Equal(before, Remote("feature"));
    }

    [Fact]
    public async Task ReplacingNeedsTheRepositoryAsItWasSeen()
    {
        var state = await Diverge("feature");
        var before = Remote("feature");
        Commit(_local, "more.txt");
        Assert.False(await _sync.ReplaceAsync(Local, state, false, null, Token));
        _local.Run("reset", "--quiet", "--hard", "@{upstream}");
        var level = await _sync.ReadPullStateAsync(Local, Token);
        Assert.False(await _sync.ReplaceAsync(Local, level, false, null, Token));
        Assert.Equal(before, Remote("feature"));
    }

    [Fact]
    public async Task FetchReadsTheRemoteAndLeavesTheBranchAlone()
    {
        var before = Head(_local);
        Publish("a.txt");
        var result = await _sync.FetchAsync(Local, prune: false, interactive: false, null, Token);
        Assert.Equal(new FetchResult("origin", false), result);
        var state = await _sync.ReadPullStateAsync(Local, Token);
        Assert.Equal((0, 1, Head(_other)), (state.Ahead, state.Behind, state.UpstreamHead));
        Assert.Equal(before, Head(_local));
    }

    [Fact]
    public async Task PruningRemovesOnlyRemoteTrackingBranches()
    {
        _other.Run("push", "--quiet", "origin", "main:gone");
        _other.Run("tag", "v1");
        _other.Run("push", "--quiet", "origin", "v1");
        await _sync.FetchAsync(Local, false, false, null, Token);
        _local.Run("branch", "gone", "origin/gone");
        _local.Run("config", "fetch.pruneTags", "true");
        _local.Run("tag", "local-only");
        _other.Run("push", "--quiet", "origin", ":gone");

        await _sync.FetchAsync(Local, prune: false, false, null, Token);
        Assert.Contains("origin/gone", _local.Run("branch", "-r"));
        await _sync.FetchAsync(Local, prune: true, false, null, Token);
        Assert.DoesNotContain("origin/gone", _local.Run("branch", "-r"));
        Assert.Contains("gone", _local.Run("branch", "--format=%(refname:short)"));
        Assert.Contains("local-only", _local.Run("tag"));
    }

    [Fact]
    public async Task ARefspecThatWritesLocalBranchesIsNeverPruned()
    {
        _local.Run("branch", "mine");
        _local.Run("config", "--replace-all", "remote.origin.fetch", "+refs/heads/*:refs/heads/*");
        _local.Run("checkout", "--quiet", "--detach");
        var result = await _sync.FetchAsync(Local, prune: true, false, null, Token);
        Assert.True(result.PruneSkipped);
        Assert.Contains("mine", _local.Run("branch", "--format=%(refname:short)"));
    }

    [Fact]
    public async Task ChoosesTheUpstreamRemoteThenOriginThenTheOnlyOne()
    {
        _local.Run("remote", "rename", "origin", "elsewhere");
        _local.Run("branch", "--unset-upstream");
        Assert.Equal("elsewhere", (await _sync.FetchAsync(Local, false, false, null, Token)).Remote);
        _local.Run("remote", "add", "second", _remote.Root);
        var ex = await Assert.ThrowsAsync<SyncException>(() => _sync.FetchAsync(Local, false, false, null, Token));
        Assert.Equal("No remote to fetch from.", ex.Detail);
        _local.Run("remote", "add", "origin", _remote.Root);
        Assert.Equal("origin", (await _sync.FetchAsync(Local, false, false, null, Token)).Remote);
    }

    [Fact]
    public async Task PullFastForwards()
    {
        Publish("a.txt");
        Publish("b.txt");
        File.WriteAllText(Path.Combine(_local.Root, "untracked.txt"), "mine\n");
        Assert.Equal(2, (await Pull()).Pulled);
        Assert.Equal(Head(_other), Head(_local));
        Assert.Equal(0, (await Pull()).Pulled);
        Assert.Equal("mine\n", File.ReadAllText(Path.Combine(_local.Root, "untracked.txt")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PullNeverOverwritesAFileGitDoesNotTrack(bool ignored)
    {
        if (ignored) File.AppendAllText(Path.Combine(_local.Root, ".git", "info", "exclude"), "secret.env\n");
        var file = Path.Combine(_local.Root, "secret.env");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "mine\n");
        Publish("secret.env", "theirs\n");
        var before = Head(_local);
        var outcome = await Pull();
        Assert.Equal(SyncFailure.Other, outcome.Failed!.Kind);
        Assert.Contains("secret.env", outcome.Failed.Detail);
        Assert.Equal("mine\n", File.ReadAllText(file));
        Assert.Equal(before, Head(_local));
    }

    [Fact]
    public async Task PullSkipsWithAReason()
    {
        Publish("a.txt");
        File.WriteAllText(Path.Combine(_local.Root, "hello world.txt"), "edited\n");
        _local.Run("config", "merge.autoStash", "true");
        Assert.Equal(PullSkip.Uncommitted, (await Pull()).Skipped);
        Assert.Equal(1, (await _sync.ReadPullStateAsync(Local, Token)).Behind);
        _local.Run("checkout", "--quiet", "--", "hello world.txt");

        Commit(_local, "mine.txt");
        Assert.Equal(PullSkip.Diverged, (await Pull()).Skipped);
        _local.Run("reset", "--quiet", "--hard", "HEAD~1");

        File.WriteAllText(Path.Combine(_local.Root, ".git", "MERGE_HEAD"), Head(_local) + "\n");
        Assert.Equal(PullSkip.InProgress, (await Pull()).Skipped);
        File.Delete(Path.Combine(_local.Root, ".git", "MERGE_HEAD"));

        _local.Run("checkout", "--quiet", "--detach");
        Assert.Equal(PullSkip.Detached, (await Pull()).Skipped);
        _local.Run("checkout", "--quiet", "-b", "new");
        Assert.Equal(PullSkip.NoUpstream, (await Pull()).Skipped);
        _local.Run("branch", "--set-upstream-to=main");
        Assert.Equal(PullSkip.LocalUpstream, (await Pull()).Skipped);
    }

    [Fact]
    public async Task PullSkipsAnUpstreamThatIsGone()
    {
        _other.Run("push", "--quiet", "origin", "main:topic");
        _local.Run("fetch", "--quiet");
        _local.Run("checkout", "--quiet", "topic");
        _other.Run("push", "--quiet", "origin", ":topic");
        var outcome = Assert.Single(await BulkPull.RunAsync(_sync, [Local], prune: true, null, null, Token));
        Assert.Equal(PullSkip.UpstreamGone, outcome.Skipped);
    }

    [Fact]
    public async Task FastForwardDoesNothingWhenTheRepositoryChangedSinceItWasRead()
    {
        Publish("a.txt");
        await _sync.FetchAsync(Local, false, false, null, Token);
        var state = await _sync.ReadPullStateAsync(Local, Token);
        _local.Run("checkout", "--quiet", "-b", "moved");
        var before = Head(_local);
        Assert.Null(await _sync.FastForwardAsync(Local, state, false, Token));
        Assert.Equal(before, Head(_local));
    }

    [Fact]
    public async Task PushSendsTheBranchToItsUpstreamOnly()
    {
        _local.Run("branch", "private");
        _local.Run("config", "push.default", "matching");
        Commit(_local, "mine.txt");
        await _sync.PushAsync(Local, false, null, Token);
        Assert.Equal(Head(_local), _remote.Run("rev-parse", "main").Trim());
        Assert.DoesNotContain("private", _remote.Run("branch"));
    }

    [Fact]
    public async Task ARefusedPushLosesNothing()
    {
        Publish("theirs.txt");
        Commit(_local, "mine.txt");
        var before = Head(_local);
        var ex = await Assert.ThrowsAsync<SyncException>(() => _sync.PushAsync(Local, false, null, Token));
        Assert.Equal(SyncFailure.Refused, ex.Kind);
        Assert.Contains("[rejected]", ex.Detail);
        Assert.Equal(before, Head(_local));
        Assert.Equal(Head(_other), _remote.Run("rev-parse", "main").Trim());
    }

    private static void Hook(string folder, string name, string script)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, name);
        File.WriteAllText(file, "#!/bin/sh\n" + script);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    }

    [Fact]
    public async Task HooksOnBothSidesStillRun()
    {
        Commit(_local, "mine.txt");
        Hook(Path.Combine(_local.Root, ".git", "hooks"), "pre-push", "echo blocked here >&2\nexit 1\n");
        var ex = await Assert.ThrowsAsync<SyncException>(() => _sync.PushAsync(Local, false, null, Token));
        Assert.Equal(SyncFailure.Other, ex.Kind);
        Assert.Contains("blocked here", ex.Detail);

        File.Delete(Path.Combine(_local.Root, ".git", "hooks", "pre-push"));
        Hook(Path.Combine(_remote.Root, "hooks"), "pre-receive", "echo main is protected >&2\nexit 1\n");
        ex = await Assert.ThrowsAsync<SyncException>(() => _sync.PushAsync(Local, false, null, Token));
        Assert.Equal(SyncFailure.Refused, ex.Kind);
        Assert.Contains("main is protected", ex.Detail);
    }

    // Answers every request with 401, or accepts and never answers.
    private sealed class Server : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public Server(bool refuseSignIn)
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                var held = new List<TcpClient>();
                try
                {
                    while (true)
                    {
                        var client = await _listener.AcceptTcpClientAsync();
                        held.Add(client);
                        if (!refuseSignIn) continue;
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
        }

        public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/repository.git";

        public void Dispose() => _listener.Stop();
    }

    [Fact]
    public async Task SignInAndOfflineFailuresAreToldApart()
    {
        using var server = new Server(refuseSignIn: true);
        _local.Run("remote", "set-url", "origin", server.Url.Replace("://", "://user:secret-token@"));
        var ex = await Assert.ThrowsAsync<SyncException>(() => _sync.FetchAsync(Local, false, false, null, Token));
        Assert.Equal(SyncFailure.SignIn, ex.Kind);
        Assert.DoesNotContain("secret-token", ex.Detail);
        Assert.Equal(PullSkip.SignIn, (await Pull()).Skipped);

        _local.Run("remote", "set-url", "origin", "http://127.0.0.1:1/repository.git");
        ex = await Assert.ThrowsAsync<SyncException>(() => _sync.FetchAsync(Local, false, false, null, Token));
        Assert.Equal(SyncFailure.Offline, ex.Kind);
        _local.Run("remote", "set-url", "origin", Path.Combine(_local.Root, "nowhere"));
        ex = await Assert.ThrowsAsync<SyncException>(() => _sync.FetchAsync(Local, false, false, null, Token));
        Assert.Equal(SyncFailure.Other, ex.Kind);
    }

    [Fact]
    public async Task SshKeepsTheUsersCommandAndNeverWaitsForATypedPassphrase()
    {
        // Stands in for ssh: says how it was told to ask, then fails the way a locked key does.
        File.WriteAllText(Path.Combine(_local.Root, "probe.sh"),
            "echo \"ask=$SSH_ASKPASS_REQUIRE helper=$SSH_ASKPASS\" >&2\necho 'Permission denied (publickey).' >&2\nexit 255\n");
        _local.Run("config", "core.sshCommand", "sh probe.sh");
        _local.Run("remote", "set-url", "origin", "ssh://git@example.invalid/repository.git");
        var ex = await Assert.ThrowsAsync<SyncException>(() => _sync.FetchAsync(Local, false, false, null, Token));
        Assert.Equal(SyncFailure.SignIn, ex.Kind);
        Assert.Contains("ask=force helper=", ex.Detail);
        Assert.Contains("git", ex.Detail[ex.Detail.IndexOf("helper=", StringComparison.Ordinal)..], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task APullWithLocalChangesKeepsThemOrDoesNothing()
    {
        Publish("a.txt");
        var edited = Path.Combine(_local.Root, "hello world.txt");
        File.WriteAllText(edited, "mine\n");
        await _sync.FetchAsync(Local, false, false, null, Token);
        var state = await _sync.ReadPullStateAsync(Local, Token);
        Assert.Null(await _sync.FastForwardAsync(Local, state, allowUncommitted: false, Token));
        Assert.Equal(1, await _sync.FastForwardAsync(Local, state, allowUncommitted: true, Token));
        Assert.Equal("mine\n", File.ReadAllText(edited));

        Publish("hello world.txt", "theirs\n");
        await _sync.FetchAsync(Local, false, false, null, Token);
        state = await _sync.ReadPullStateAsync(Local, Token);
        var before = Head(_local);
        await Assert.ThrowsAsync<GitException>(() => _sync.FastForwardAsync(Local, state, allowUncommitted: true, Token));
        Assert.Equal(before, Head(_local));
        Assert.Equal("mine\n", File.ReadAllText(edited));
    }

    [Fact]
    public async Task PublishingSendsANewBranchAndFollowsIt()
    {
        _local.Run("checkout", "--quiet", "-b", "feature/new");
        Commit(_local, "new.txt");
        await _sync.PublishAsync(Local, false, null, Token);
        Assert.Equal(Head(_local), _remote.Run("rev-parse", "feature/new").Trim());
        Assert.Equal("origin/feature/new", _local.Run("rev-parse", "--abbrev-ref", "@{upstream}").Trim());
        var again = await new GitReader(GitReader.Discover()!).PlanPushAsync(Local, null, null, Token);
        Assert.Equal((true, "origin/feature/new already has every commit of feature/new."), (again.FollowsTarget, again.Blocked));
    }

    [Fact]
    public async Task CheckingSignInChangesNothing()
    {
        var before = _local.Run("for-each-ref");
        Publish("a.txt");
        await _sync.CheckSignInAsync(Local, Token);
        Assert.Equal(before, _local.Run("for-each-ref"));
        _local.Run("remote", "set-url", "origin", "http://127.0.0.1:1/repository.git");
        var ex = await Assert.ThrowsAsync<SyncException>(() => _sync.CheckSignInAsync(Local, Token));
        Assert.Equal(SyncFailure.Offline, ex.Kind);
    }

    [Fact]
    public async Task RejectsCredentialsBeforeStartingGitOrCreatingFiles()
    {
        var folder = Path.Combine(_local.Root, "copy");
        var lines = new List<string>();
        // A missing executable proves the guard runs before process creation, even without the UI.
        var sync = new GitRemoteSync(Path.Combine(_local.Root, "missing-git"));
        foreach (var url in new[] { "https://example@host.invalid/repo", "ssh://git:example@host.invalid/repo",
                     "https://host.invalid/repo?token=example" })
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                sync.CloneAsync(url, folder, true, new Lines(lines), Token));
            Assert.Equal(CloneAddress.Guidance, error.Message);
            Assert.DoesNotContain("example", error.Message);
        }
        Assert.Empty(lines);
        Assert.False(Directory.Exists(folder));
        Assert.Empty(Directory.GetDirectories(_local.Root, "copy.repolark-*"));
    }

    [Fact]
    public async Task CloneCreatesTheFolderAndReportsProgress()
    {
        var folder = Path.Combine(_local.Root, "copy");
        var lines = new List<string>();
        await _sync.CloneAsync(new Uri(_remote.Root).AbsoluteUri, folder, false, new Lines(lines), Token);
        Assert.True(File.Exists(Path.Combine(folder, "hello world.txt")));
        Assert.Contains(lines, line => line.Contains("Receiving objects"));
        Assert.Equal([folder], Directory.GetDirectories(_local.Root).Where(path => Path.GetFileName(path) != ".git"));
    }

    private sealed class Lines(List<string> lines) : IProgress<string>
    {
        public void Report(string value) => lines.Add(value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClonesIntoAPathWithSpacesAndUnicodeAndFollowsTheRemote(bool empty)
    {
        using var bare = new RepositoryFixture();
        bare.Run("init", "--bare", "--initial-branch=trunk", "--object-format=sha1", "--template=");
        if (!empty) _other.Run("push", "--quiet", bare.Root, "main:trunk");
        var folder = Path.Combine(_local.Root, "my copies", "\u6771\u4eac caf\u00e9");
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);

        await _sync.CloneAsync(bare.Root, folder, false, null, Token);
        Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(folder)!));
        var copy = new Repository(folder);
        // Read twice, as a restart would.
        for (var i = 0; i < 2; i++)
        {
            var status = await new GitReader(GitReader.Discover()!).ReadAsync(copy, Token);
            Assert.Equal((empty ? "trunk · No commits" : "trunk", empty ? null : Head(_other)), (status.Branch, status.Head));
            var state = await _sync.ReadPullStateAsync(copy, Token);
            Assert.Equal(("origin", !empty, 0), (state.Remote, state.UpstreamHead != null, state.Behind));
            Assert.True(state.HasUpstream);
        }
        Assert.Equal(bare.Root, _local.Run("-C", folder, "remote", "get-url", "origin"));
    }

    [Fact]
    public async Task AFailedSignInOrATakenDestinationLeavesNoClone()
    {
        var parent = Path.Combine(_local.Root, "copies");
        Directory.CreateDirectory(parent);
        var folder = Path.Combine(parent, "copy");
        using var server = new Server(refuseSignIn: true);
        var refused = await Assert.ThrowsAsync<SyncException>(() => _sync.CloneAsync(server.Url, folder, false, null, Token));
        Assert.Equal(SyncFailure.SignIn, refused.Kind);
        Assert.Empty(Directory.GetFileSystemEntries(parent));

        // Someone makes the folder while the clone runs.
        var taken = new Taken(() =>
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "keep.txt"), "keep\n");
        });
        await Assert.ThrowsAnyAsync<IOException>(() =>
            _sync.CloneAsync(new Uri(_remote.Root).AbsoluteUri, folder, false, taken, Token));
        Assert.Equal([folder], Directory.GetFileSystemEntries(parent));
        Assert.Equal([Path.Combine(folder, "keep.txt")], Directory.GetFileSystemEntries(folder));
    }

    private sealed class Taken(Action take) : IProgress<string>
    {
        private Action? _take = take;
        public void Report(string value) => Interlocked.Exchange(ref _take, null)?.Invoke();
    }

    [Fact]
    public async Task CloneNeverTouchesAnExistingFolderAndLeavesNothingBehind()
    {
        var existing = Path.Combine(_local.Root, "mine");
        Directory.CreateDirectory(existing);
        File.WriteAllText(Path.Combine(existing, "keep.txt"), "keep\n");
        await Assert.ThrowsAsync<IOException>(() => _sync.CloneAsync(_remote.Root, existing, false, null, Token));
        Assert.Equal("keep\n", File.ReadAllText(Path.Combine(existing, "keep.txt")));

        var folder = Path.Combine(_local.Root, "copy");
        await Assert.ThrowsAsync<SyncException>(() => _sync.CloneAsync("http://127.0.0.1:1/x.git", folder, false, null, Token));
        await Assert.ThrowsAsync<SyncException>(() => _sync.CloneAsync("ext::sh -c \"echo ran > ran\"", folder, false, null, Token));
        await Assert.ThrowsAsync<SyncException>(() => _sync.CloneAsync("--upload-pack=calc", folder, false, null, Token));
        using var server = new Server(refuseSignIn: false);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        stop.CancelAfter(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _sync.CloneAsync(server.Url, folder, false, null, stop.Token));
        Assert.Equal([".git", "mine"], Directory.GetDirectories(_local.Root).Select(path => Path.GetFileName(path)).Order());
        Assert.False(File.Exists(Path.Combine(_local.Root, "ran")));
    }

    [Fact]
    public async Task AStoppedFetchLeavesTheRepositoryAsItWas()
    {
        using var server = new Server(refuseSignIn: false);
        _local.Run("remote", "set-url", "origin", server.Url);
        var before = Head(_local);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        stop.CancelAfter(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _sync.FetchAsync(Local, false, false, null, stop.Token));
        Assert.Equal(before, Head(_local));
    }

    [Fact]
    public void NetworkCommandsKeepOnlyTheSignInVariables()
    {
        var saved = new[] { "GIT_SSH_COMMAND", "GIT_DIR" }.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable("GIT_SSH_COMMAND", "ssh -i key");
            Environment.SetEnvironmentVariable("GIT_DIR", "elsewhere");
            var local = GitProcess.Prepare("git", _local.Root, []);
            Assert.False(local.Environment.ContainsKey("GIT_SSH_COMMAND"));
            var network = GitProcess.Prepare("git", _local.Root, [], "GIT_SSH_COMMAND", "GIT_ASKPASS");
            Assert.Equal("ssh -i key", network.Environment["GIT_SSH_COMMAND"]);
            Assert.False(network.Environment.ContainsKey("GIT_DIR"));
        }
        finally
        {
            foreach (var (name, value) in saved) Environment.SetEnvironmentVariable(name, value);
        }
    }
}
