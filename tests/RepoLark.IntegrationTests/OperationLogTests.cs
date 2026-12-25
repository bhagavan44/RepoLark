using System.Text;
using System.Text.Json;
using RepoLark.Core;
using RepoLark.Git;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public sealed class OperationLogTests : IDisposable
{
    private const string Secret = "t0ken-5ecret";
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("RepoLark-log-");

    public void Dispose() => _folder.Delete(recursive: true);

    private string[] Files => Directory.Exists(_folder.FullName) ? Directory.GetFiles(_folder.FullName, "*", SearchOption.AllDirectories) : [];

    private string Written => string.Concat(Files.Select(file => Encoding.UTF8.GetString(File.ReadAllBytes(file))));

    private (OperationFeed, OperationLog) Open(string? folder = null, long limit = 256 * 1024, int files = 4)
    {
        var feed = new OperationFeed();
        var log = new OperationLog(folder ?? _folder.FullName, limit, files);
        feed.Changed += log.Record;
        return (feed, log);
    }

    [Fact]
    public async Task KeepsFixedWordsAndNumbersAndNothingElse()
    {
        var (feed, log) = Open();
        var run = feed.Start(OperationKind.Push, $"repo-{Secret}", $"/home/{Secret}/repo", () => { });
        run.Begin();
        run.Report("Writing objects:  58% (7/12)");
        feed.Cancel(run.Latest.Id);
        run.Fail(new SyncException(SyncFailure.Refused, $"https://user:{Secret}@host/repo") { ExitCode = 128 });
        await log.CloseAsync();

        Assert.DoesNotContain(Secret, Written);
        Assert.DoesNotContain("repo-", Written);
        var lines = File.ReadAllLines(Path.Combine(_folder.FullName, "operations.log")).Select(line => JsonDocument.Parse(line).RootElement).ToArray();
        // Progress and a request to cancel are not outcomes.
        Assert.Equal(["Queued", "Running", "Failed"], lines.Select(line => line.GetProperty("state").GetString()));
        Assert.Equal(["time", "run", "operation", "repository", "kind", "state", "ms", "cause", "exit"],
            lines[2].EnumerateObject().Select(field => field.Name));
        Assert.Equal(("Push", "Refused", 128, 1), (lines[2].GetProperty("kind").GetString(), lines[2].GetProperty("cause").GetString(),
            lines[2].GetProperty("exit").GetInt32(), lines[2].GetProperty("repository").GetInt32()));
    }

    [Fact]
    public async Task OldFilesMakeRoomForNewOnes()
    {
        // Something else in the folder is left alone.
        var other = Path.Combine(_folder.FullName, "notes.txt");
        File.WriteAllText(other, "mine");
        var (feed, log) = Open(limit: 2000, files: 3);
        for (var i = 0; i < 200; i++) feed.Start(OperationKind.Fetch, "orchard", "/a", () => { }).Succeed();
        await log.CloseAsync();

        Assert.Equal(["notes.txt", "operations.1.log", "operations.2.log", "operations.log"], Files.Select(Path.GetFileName).Order());
        Assert.All(Files, file => Assert.InRange(new FileInfo(file).Length, 1, 2000));
        Assert.Contains("\"operation\":200,", File.ReadAllLines(Path.Combine(_folder.FullName, "operations.log"))[^1]);
        Assert.Equal("mine", File.ReadAllText(other));
    }

    [Fact]
    public async Task AFolderThatCannotBeWrittenStopsNothing()
    {
        var taken = Path.Combine(_folder.FullName, "taken");
        File.WriteAllText(taken, "");
        var (feed, log) = Open(taken);
        var run = feed.Start(OperationKind.Commit, "orchard", "/a", () => { });
        run.Begin();
        run.Succeed();
        Assert.Equal(OperationState.Succeeded, run.Latest.State);
        // It goes on, so the lines after the problem is gone are kept.
        await Task.Delay(100, TestContext.Current.CancellationToken);
        File.Delete(taken);
        feed.Start(OperationKind.Fetch, "orchard", "/a", () => { }).Succeed();
        await log.CloseAsync();
        Assert.Contains("Fetch", Written);
        log.Record(run.Latest); // After it closed.
    }

    // A real hook and a real remote, each saying something secret.
    [Fact]
    public async Task WhatAHookOrARemoteSaysNeverReachesTheLog()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The hooks are shell scripts.");
        var token = TestContext.Current.CancellationToken;
        using var repo = new RepositoryFixture();
        repo.Initialize();
        repo.Run("config", "user.name", "Fixture");
        repo.Run("config", "user.email", "test@example.invalid");
        var git = Assert.IsType<string>(GitReader.Discover());
        void Hook(string folder, string name)
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, $"#!/bin/sh\necho 'see https://user:{Secret}@host/x?key={Secret}' >&2\n"
                + $"echo 'Authorization: Bearer {Secret}' >&2\necho 'password hunter2' >&2\nexit 1\n");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var (feed, log) = Open();
        var repository = new Repository(repo.Root);

        async Task<GitException> Fails(OperationKind kind, Func<Task> work)
        {
            using var run = feed.Start(kind, repository.Name, repository.RootPath, () => { });
            run.Begin();
            var failure = await Assert.ThrowsAnyAsync<GitException>(work);
            run.Fail(failure);
            Assert.Equal(1, run.Latest.ExitCode);
            return failure;
        }

        Hook(Path.Combine(repo.Root, ".git", "hooks"), "pre-commit");
        File.WriteAllText(Path.Combine(repo.Root, $"{Secret}.txt"), "x");
        repo.Run("add", "--all");
        var commit = await Fails(OperationKind.Commit, () => new GitWriter(git).CommitAsync(repository, $"Message {Secret}", token));

        var remote = Directory.CreateDirectory(Path.Combine(repo.Root, "..", Path.GetFileName(repo.Root) + "-remote"));
        try
        {
            repo.Run("init", "--quiet", "--bare", "--object-format=sha1", remote.FullName);
            Hook(Path.Combine(remote.FullName, "hooks"), "pre-receive");
            repo.Run("remote", "add", "origin", remote.FullName);
            var push = await Fails(OperationKind.Publish, () => new GitRemoteSync(git).PublishAsync(repository, false, null, token));
            Assert.Equal(SyncFailure.Refused, Assert.IsType<SyncException>(push).Kind);

            // The tab shows what the hook said, without the credentials in it.
            Assert.All([commit, push], failure =>
            {
                Assert.Contains("https://host/x", failure.Detail);
                Assert.DoesNotContain(Secret, failure.Detail);
            });
        }
        finally
        {
            foreach (var file in remote.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
            remote.Delete(recursive: true);
        }
        await log.CloseAsync();
        var written = Written;
        Assert.Contains("\"kind\":\"Publish\",\"state\":\"Failed\"", written);
        foreach (var leak in new[] { Secret, "hunter2", "host", "user", "Message", repo.Root, repository.Name })
            Assert.DoesNotContain(leak, written);
    }
}
