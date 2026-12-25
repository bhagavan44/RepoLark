using System.Net;
using System.Net.Sockets;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// A bare remote, a replacement of it, and a clone. Nothing leaves this computer.
public sealed class GitRemoteEditTests : IDisposable
{
    private readonly RepositoryFixture _origin = new();
    private readonly RepositoryFixture _replacement = new();
    private readonly RepositoryFixture _local = new();
    private readonly GitWriter _writer = new(GitReader.Discover()!);
    private readonly GitReader _reader = new(GitReader.Discover()!);
    private readonly GitRemoteSync _sync = new(GitReader.Discover()!);

    public GitRemoteEditTests()
    {
        foreach (var bare in new[] { _origin, _replacement })
            bare.Run("init", "--bare", "--initial-branch=main", "--object-format=sha1", "--template=");
        _local.Initialize();
        _local.Run("remote", "add", "origin", _origin.Root);
        _local.Run("push", "--quiet", "--set-upstream", "origin", "main");
        _local.Run("branch", "topic");
        _local.Run("push", "--quiet", "--set-upstream", "origin", "topic");
        _local.Run("fetch", "--quiet", "origin");
        _local.Run("remote", "set-head", "origin", "main");
    }

    public void Dispose()
    {
        foreach (var repository in new[] { _origin, _replacement, _local }) repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private Repository Local => new(_local.Root);
    private async Task<RemoteSetup> Setup(string name = "origin") => (await _reader.RemoteSetupAsync(Local, name, Token))!;
    private string Config() => string.Join('\n', _local.Run("config", "--local", "--list").Split('\n').Order(StringComparer.Ordinal));
    private string Refs() => _local.Run("for-each-ref", "--format=%(refname) %(objectname) %(symref)");
    private (string, string) Everything() => (Config(), Refs());

    private async Task<T> Refused<T>(Func<Task> change) where T : Exception
    {
        var before = Everything();
        var error = await Assert.ThrowsAnyAsync<T>(change);
        Assert.Equal(before, Everything());
        return error;
    }

    [Fact]
    public async Task ARemoteIsAddedOnceAndUndone()
    {
        var before = Everything();
        await Refused<RefusedException>(() => _writer.AddRemoteAsync(Local, "origin", _replacement.Root, Token));
        await Refused<RefusedException>(() => _writer.AddRemoteAsync(Local, "Origin", _replacement.Root, Token));
        var error = await Refused<RefusedException>(() => _writer.AddRemoteAsync(Local, "fork", "https://me:s3cret@example.invalid/a.git", Token));
        Assert.DoesNotContain("s3cret", error.ToString());

        var added = await _writer.AddRemoteAsync(Local, "fork", _replacement.Root, Token);
        Assert.True(added.CanUndo);
        Assert.Equal(_replacement.Root, _local.Run("config", "remote.fork.url"));
        Assert.Empty(added.After.Branches);
        await _writer.RemoveRemoteAsync(Local, added.After, Token);
        Assert.Equal(before, Everything());

        // Once it was fetched, taking it back would lose something.
        added = await _writer.AddRemoteAsync(Local, "fork", _origin.Root, Token);
        await _sync.FetchRemoteAsync(Local, "fork", true, false, null, Token);
        await Refused<RefusedException>(() => _writer.RemoveRemoteAsync(Local, added.After, Token));
    }

    [Fact]
    public async Task ARenameTakesBranchesUpstreamsAndPushSettingsAlongAndBack()
    {
        _local.Run("config", "branch.topic.pushRemote", "origin");
        _local.Run("config", "remote.pushDefault", "origin");
        var before = Everything();
        var setup = await Setup();
        Assert.Equal(["main", "topic"], setup.Branches);
        Assert.Equal(["main", "topic"], setup.Followers);
        Assert.Equal(["topic"], setup.Pushers);
        Assert.True(setup.PushDefault);
        Assert.Null(setup.Blocked);

        var renamed = await _writer.RenameRemoteAsync(Local, setup, "upstream", Token);
        Assert.Null(renamed.Problem);
        Assert.True(renamed.CanUndo);
        Assert.Equal(["main", "topic"], renamed.After.Branches);
        Assert.Equal("upstream", _local.Run("config", "branch.topic.pushRemote"));
        Assert.Equal("upstream/main", (await _reader.ReadAsync(Local, Token)).Upstream);
        Assert.DoesNotContain("refs/remotes/origin", Refs());

        await _writer.RenameRemoteAsync(Local, renamed.After, "origin", Token);
        Assert.Equal(before, Everything());
    }

    [Fact]
    public async Task ARenameKeepsClearOfWhatIsUnderTheNewName()
    {
        _local.Run("remote", "add", "fork", _replacement.Root);
        await Refused<RefusedException>(async () => await _writer.RenameRemoteAsync(Local, await Setup(), "fork", Token));
        _local.Run("update-ref", "refs/remotes/old/main", "HEAD");
        await Refused<RefusedException>(async () => await _writer.RenameRemoteAsync(Local, await Setup(), "old", Token));
        // A branch that waits for a remote of that name would not be left alone by an undo.
        _local.Run("config", "branch.other.remote", "later");
        Assert.False((await _writer.RenameRemoteAsync(Local, await Setup(), "later", Token)).CanUndo);
    }

    [Fact]
    public async Task ARemovalDeletesRememberedBranchesAndNamesWhatIsLost()
    {
        // A commit that only the remote branch has.
        var tree = _local.Run("rev-parse", "HEAD^{tree}");
        var commit = _local.Run("commit-tree", tree, "-p", "HEAD", "-m", "Only there");
        _local.Run("update-ref", "refs/remotes/origin/experiment", commit);
        var setup = await Setup();
        Assert.Equal((1, "experiment"), (setup.OnlyHere, Assert.Single(setup.OnlyHereBranches)));
        // One that RepoLark keeps for itself is still on no branch or tag.
        _local.Run("update-ref", "refs/repolark/recovery/20261225T101500123Z-1a2b3c4d-reset", commit);
        Assert.Equal(1, (await Setup()).OnlyHere);
        _local.Run("tag", "kept", commit);
        Assert.Equal(0, (await Setup()).OnlyHere);
        // What was shown is no longer so.
        await Refused<RefusedException>(() => _writer.RemoveRemoteAsync(Local, setup, Token));

        await _writer.RemoveRemoteAsync(Local, await Setup(), Token);
        Assert.Equal("", _local.Run("remote"));
        Assert.DoesNotContain("refs/remotes", Refs());
        Assert.Contains("refs/heads/topic", Refs());
        Assert.DoesNotContain("branch.main.remote", Config());
        Assert.Null((await _reader.ReadAsync(Local, Token)).Upstream);
        Assert.Null(await _reader.RemoteSetupAsync(Local, "origin", Token));
    }

    [Fact]
    public async Task AnAddressIsReplacedAndTheNextFetchAsksTheNewPlace()
    {
        _local.Run("push", "--quiet", _replacement.Root, "main:from-replacement");
        var setup = await Setup();
        var before = Everything();
        var changed = await _writer.ChangeAddressAsync(Local, setup, _replacement.Root, push: false, Token);
        Assert.True(changed.CanUndo);
        Assert.Equal(_replacement.Root, changed.After.Address);
        // The branches stay as they were until the fetch.
        Assert.Equal(setup.Branches, changed.After.Branches);
        await _writer.ChangeAddressAsync(Local, changed.After, setup.Address!, push: false, Token);
        Assert.Equal(before, Everything());

        await _writer.ChangeAddressAsync(Local, await Setup(), _replacement.Root, push: false, Token);
        await _sync.FetchRemoteAsync(Local, "origin", prune: true, interactive: false, null, Token);
        Assert.Equal(["from-replacement"], (await Setup()).Branches);
        Assert.Contains(_replacement.Root, await File.ReadAllTextAsync(Path.Combine(_local.Root, ".git", "FETCH_HEAD"), Token));
    }

    [Fact]
    public async Task APushAddressOfItsOwnIsKeptAndChangedApart()
    {
        _local.Run("remote", "set-url", "--push", "origin", _replacement.Root);
        var setup = await Setup();
        Assert.Equal((_origin.Root, _replacement.Root), (setup.Address, setup.PushAddress));
        var changed = await _writer.ChangeAddressAsync(Local, setup, "/srv/fetch", push: false, Token);
        Assert.Equal(("/srv/fetch", _replacement.Root), (changed.After.Address, changed.After.PushAddress));
        changed = await _writer.ChangeAddressAsync(Local, changed.After, "/srv/push", push: true, Token);
        Assert.Equal(("/srv/fetch", "/srv/push"), (changed.After.Address, changed.After.PushAddress));

        // Several are shown, and changing one would lose the others.
        _local.Run("remote", "set-url", "--add", "--push", "origin", "/srv/second");
        setup = await Setup();
        Assert.Equal(["/srv/push", "/srv/second"], setup.StoredPush.Select(url => url.Display));
        await Refused<RefusedException>(() => _writer.ChangeAddressAsync(Local, setup, "/srv/x", push: true, Token));
        _local.Run("remote", "set-url", "--add", "origin", "/srv/third");
        setup = await Setup();
        await Refused<RefusedException>(() => _writer.ChangeAddressAsync(Local, setup, "/srv/x", push: false, Token));
        // Renaming keeps all of them.
        var renamed = await _writer.RenameRemoteAsync(Local, setup, "all", Token);
        Assert.Equal((2, 2), (renamed.After.Stored.Count, renamed.After.StoredPush.Count));
    }

    [Fact]
    public async Task AStoredSecretIsNeverGivenOutAndIsReplacedWhole()
    {
        _local.Run("config", "remote.origin.url", "https://me:s3cret@example.invalid/a.git");
        var setup = await Setup();
        Assert.Null(setup.Address);
        Assert.Equal("example.invalid/a", setup.Stored[0].Display);
        Assert.DoesNotContain("s3cret", setup.ToString());
        var error = await Refused<RefusedException>(() => _writer.ChangeAddressAsync(Local, setup, "https://s3cret@example.invalid/a.git", false, Token));
        Assert.DoesNotContain("s3cret", error.ToString());
        // A failure of Git's says nothing of it either.
        using (File.Create(Path.Combine(_local.Root, ".git", "config.lock")))
        {
            var failed = await Refused<GitException>(() => _writer.ChangeAddressAsync(Local, setup, _replacement.Root, false, Token));
            Assert.DoesNotContain("s3cret", failed + failed.Detail);
            failed = await Refused<GitException>(() => _writer.RenameRemoteAsync(Local, setup, "upstream", Token));
            Assert.DoesNotContain("s3cret", failed + failed.Detail);
        }
        File.Delete(Path.Combine(_local.Root, ".git", "config.lock"));
        var changed = await _writer.ChangeAddressAsync(Local, setup, _replacement.Root, false, Token);
        // Going back would need the secret.
        Assert.False(changed.CanUndo);
        Assert.DoesNotContain("s3cret", Config());
    }

    [Fact]
    public async Task WhatIsStoredIsEditedNotWhatGitMakesOfIt()
    {
        _local.Run("config", "url.https://example.invalid/.insteadOf", "short:");
        _local.Run("config", "remote.origin.url", "short:acme/a.git");
        var setup = await Setup();
        Assert.Equal("short:acme/a.git", setup.Address);
        Assert.Equal("example.invalid/acme/a", setup.Remote.FetchUrls[0].Display);
        await _writer.ChangeAddressAsync(Local, setup, "short:acme/b.git", false, Token);
        Assert.Equal("short:acme/b.git", _local.Run("config", "remote.origin.url"));
    }

    [Fact]
    public async Task ChangedSettingsAndBranchesRefuseEveryChange()
    {
        async Task Stale(params string[] elsewhere)
        {
            var setup = await Setup();
            _local.Run(elsewhere);
            await Refused<RefusedException>(() => _writer.RenameRemoteAsync(Local, setup, "upstream", Token));
            await Refused<RefusedException>(() => _writer.ChangeAddressAsync(Local, setup, "/srv/x", false, Token));
            await Refused<RefusedException>(() => _writer.RemoveRemoteAsync(Local, setup, Token));
        }
        await Stale("config", "remote.origin.url", "/srv/other");
        await Stale("config", "--add", "remote.origin.fetch", "+refs/pull/*/head:refs/remotes/origin/pr/*");
        await Stale("config", "branch.later.remote", "origin");
        await Stale("update-ref", "refs/remotes/origin/new", "HEAD");
        await Stale("config", "url./srv/moved.insteadOf", "/srv/other");
        await Stale("remote", "remove", "origin");
    }

    [Fact]
    public async Task SetupsGitWouldFlattenOrLoseAreLeftAlone()
    {
        async Task Blocked(string reason, string name)
        {
            var setup = await Setup(name);
            Assert.Contains(reason, setup.Blocked);
            await Refused<RefusedException>(() => _writer.RenameRemoteAsync(Local, setup, "x", Token));
            await Refused<RefusedException>(() => _writer.RemoveRemoteAsync(Local, setup, Token));
        }
        _local.Run("remote", "add", "--mirror=fetch", "copy", _replacement.Root);
        await Blocked("mirror", "copy");
        _local.Run("remote", "remove", "copy");
        _local.Run("remote", "add", "custom", _replacement.Root);
        _local.Run("config", "remote.custom.fetch", "+refs/heads/*:refs/remotes/elsewhere/*");
        await Blocked("fetch rules", "custom");
        _local.Run("config", "remote.custom.fetch", "+refs/heads/*:refs/remotes/origin/*");
        await Blocked("custom keeps", "origin");
        _local.Run("remote", "remove", "custom");
        _local.Run("config", "remote.origin.promisor", "true");
        await Blocked("partial clone", "origin");
        _local.Run("config", "--unset", "remote.origin.promisor");
        Assert.Null((await Setup()).Blocked);

        // Part of it comes from a file the repository's config includes.
        File.WriteAllText(Path.Combine(_local.Root, "more.config"), "[remote \"origin\"]\n\tpushurl = /srv/push\n[remote \"far\"]\n\turl = /srv/far\n");
        _local.Run("config", "include.path", "../more.config");
        await Blocked("remote.origin.pushurl", "origin");
        Assert.Contains("remote.origin.pushurl", (await Setup()).AddressBlocked(push: false));
        await Blocked("own Git config", "far");
    }

    [Fact]
    public async Task SettingsOfOneWorktreeAreOutside()
    {
        _local.Run("config", "extensions.worktreeConfig", "true");
        _local.Run("config", "--worktree", "branch.topic.remote", "origin");
        Assert.Contains("branch.topic.remote", (await Setup()).Blocked);
    }

    [Fact]
    public async Task ASingleBranchCloneCanBeRenamedAndRemoved()
    {
        _local.Run("config", "remote.origin.fetch", "+refs/heads/main:refs/remotes/origin/main");
        var setup = await Setup();
        Assert.Equal(("main", "topic"), (Assert.Single(setup.Branches), Assert.Single(setup.Others)));
        var renamed = await _writer.RenameRemoteAsync(Local, setup, "upstream", Token);
        Assert.Equal(("main", "topic"), (Assert.Single(renamed.After.Branches), Assert.Single(renamed.After.Others)));
        await _writer.RemoveRemoteAsync(Local, renamed.After, Token);
        Assert.Contains("refs/remotes/upstream/topic", Refs());
        Assert.DoesNotContain("refs/remotes/upstream/main", Refs());
    }

    [Fact]
    public async Task CancelingBeforeGitStartsChangesNothing()
    {
        var setup = await Setup();
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await Refused<OperationCanceledException>(() => _writer.AddRemoteAsync(Local, "fork", _replacement.Root, stop.Token));
        await Refused<OperationCanceledException>(() => _writer.RenameRemoteAsync(Local, setup, "upstream", stop.Token));
        await Refused<OperationCanceledException>(() => _writer.ChangeAddressAsync(Local, setup, "/srv/x", false, stop.Token));
        await Refused<OperationCanceledException>(() => _writer.RemoveRemoteAsync(Local, setup, stop.Token));
    }

    [Fact]
    public async Task ARemovalGitCannotFinishSaysWhatIsLeft()
    {
        _local.Run("pack-refs", "--all");
        var held = Path.Combine(_local.Root, ".git", "packed-refs.lock");
        File.WriteAllText(held, "");
        var error = await Assert.ThrowsAsync<RemotePartlyException>(async () => await _writer.RemoveRemoteAsync(Local, await Setup(), Token));
        Assert.Contains("origin is still there.", error.Message);
        Assert.Contains("No longer following it: main, topic.", error.Message);
        Assert.NotEmpty(error.Detail);
        File.Delete(held);
        // Looked at again, it can be removed.
        await _writer.RemoveRemoteAsync(Local, await Setup(), Token);
        Assert.Equal("", _local.Run("remote"));
    }

    [Fact]
    public async Task ARenameGitCannotFinishSaysWhatIsLeft()
    {
        var held = Path.Combine(_local.Root, ".git", "refs", "remotes", "origin", "topic.lock");
        File.WriteAllText(held, "");
        var (setup, before) = (await Setup(), Everything());
        var error = await Assert.ThrowsAnyAsync<GitException>(() => _writer.RenameRemoteAsync(Local, setup, "upstream", Token));
        Assert.Contains("topic.lock", error.Detail);
        File.Delete(held);
        if (error is not RemotePartlyException)
        {
            // Newer Git moves all branches or none, and RepoLark gives the remote its name back.
            Assert.Contains("Nothing was changed", error.Message);
            Assert.Equal(before, Everything());
            Assert.Equal(["main", "topic"], (await _writer.RenameRemoteAsync(Local, setup, "upstream", Token)).After.Branches);
            return;
        }
        Assert.Contains("The remote is named upstream now", error.Message);
        Assert.Contains("of the 2 branches", error.Message);
        Assert.Equal("upstream", _local.Run("remote"));
        // The advice works.
        await _sync.FetchRemoteAsync(Local, "upstream", true, false, null, Token);
        Assert.Equal(["main", "topic"], (await Setup("upstream")).Branches);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARenameThatOnlyReachedTheRemoteItselfIsTakenBack(bool waiting)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Git is a shell script here.");
        // What newer Git leaves when it cannot move the branches, with any Git.
        var git = Path.Combine(_local.Root, ".git", "stopping-git");
        File.WriteAllText(git, $"""
            #!/bin/sh
            [ "$*" = 'remote rename -- origin upstream' ] || exec '{_writer.Executable}' "$@"
            '{_writer.Executable}' config --rename-section remote.origin remote.upstream
            echo 'cannot move the branches' >&2
            exit 128
            """.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(git, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        // Going back would take this one along.
        if (waiting) _local.Run("config", "branch.later.remote", "upstream");
        var (setup, before) = (await Setup(), Everything());

        var error = await Assert.ThrowsAnyAsync<GitException>(() => new GitWriter(git).RenameRemoteAsync(Local, setup, "upstream", Token));
        Assert.Contains("cannot move the branches", error.Detail);
        if (waiting)
        {
            Assert.IsType<RemotePartlyException>(error);
            Assert.Contains("still have the name origin", error.Message);
            Assert.DoesNotContain("Fetch", error.Message);
            Assert.Equal("upstream", _local.Run("remote"));
            Assert.Equal("upstream", _local.Run("config", "branch.later.remote"));
        }
        else
        {
            Assert.IsNotType<RemotePartlyException>(error);
            Assert.Contains("Nothing was changed", error.Message);
            Assert.Equal(before, Everything());
        }
    }

    [Fact]
    public async Task AnAliasThatAFetchMadeIsNoChange()
    {
        _local.Run("remote", "set-head", "origin", "--delete");
        var setup = await Setup();
        _local.Run("remote", "set-head", "origin", "main");
        var renamed = await _writer.RenameRemoteAsync(Local, setup, "upstream", Token);
        Assert.Equal(["main", "topic"], renamed.After.Branches);
        await _writer.RemoveRemoteAsync(Local, renamed.After, Token);
        Assert.DoesNotContain("refs/remotes", Refs());
    }

    [Fact]
    public async Task NoChangeContactsTheAddress()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        string Address(string path) => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/{path}.git";
        var setup = (await _writer.AddRemoteAsync(Local, "web", Address("one"), Token)).After;
        setup = (await _writer.ChangeAddressAsync(Local, setup, Address("two"), false, Token)).After;
        setup = (await _writer.RenameRemoteAsync(Local, setup, "site", Token)).After;
        await _writer.RemoveRemoteAsync(Local, setup, Token);
        Assert.False(listener.Pending());

        // The listener does notice a fetch.
        await _writer.AddRemoteAsync(Local, "web", Address("one"), Token);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var fetch = _sync.FetchRemoteAsync(Local, "web", false, false, null, stop.Token);
        using (await listener.AcceptTcpClientAsync(Token)) await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => fetch);
    }

    [Fact]
    public async Task TheFetchTimeOfOneRemoteCanBeForgotten()
    {
        var root = Directory.CreateTempSubdirectory("repolark-forget-");
        try
        {
            var database = Path.Combine(root.FullName, "workspace.db");
            var store = await Infrastructure.SqliteWorkspaceStore.OpenAsync(database, Token);
            await store.SaveFetchTimeAsync(new("common", 7, "origin", DateTimeOffset.UnixEpoch));
            await store.SaveFetchTimeAsync(new("common", 7, "fork", DateTimeOffset.UnixEpoch));
            await store.ForgetFetchTimeAsync("common", "origin");
            Assert.Equal("fork", Assert.Single((await Infrastructure.SqliteWorkspaceStore.OpenAsync(database, Token)).FetchTimes).Remote);
        }
        finally
        {
            root.Delete(true);
        }
    }
}
