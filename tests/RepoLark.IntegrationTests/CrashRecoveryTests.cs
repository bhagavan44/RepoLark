using System.Diagnostics;
using System.Text.Json;
using RepoLark.Core;
using RepoLark.Git;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

// RepoLark, or the computer, going down while Git writes. Each test kills a process of RepoLark's own at a point that a
// hook holds it at, and then looks at the repository as the app does when it starts again.
public abstract class CrashRecoveryTests : IDisposable
{
    protected const string Secret = "t0ken-5ecret";
    internal const string Message = "Crashed commit " + Secret;
    // Which part of a ref update to stop at: with the locks taken, or once it is done.
    protected const string Locked = "prepared", Updated = "committed";

    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("RepoLark-crash-");
    private readonly RepositoryFixture _repo = new();
    private readonly string _remote;
    private readonly WorkspaceState _workspace;
    private string _hook = "";
    private string? _git;

    protected CrashRecoveryTests()
    {
        _repo.Initialize();
        TestConfig.Add(_repo.Root, ("user.name", "Fixture"), ("user.email", "test@example.invalid"), ("commit.gpgSign", "false"),
            ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks"), ("credential.helper", ""),
            // Git's own maintenance runs after a commit, in the background, and has a lock too. The tests look at every lock.
            ("maintenance.auto", "false"));
        _remote = In("remote-" + Secret);
        Git("init", "--quiet", "--bare", "--object-format=sha1", "--template=", "--initial-branch=main", _remote);
        Git("remote", "add", "origin", _remote);
        Git("remote", "add", "backup", $"https://user:{Secret}@host.invalid/repo.git?key={Secret}");
        Commit("Theirs", "theirs.txt");
        Git("push", "--quiet", "--set-upstream", "origin", "main");
        Git("branch", "dev");
        Git("reset", "--quiet", "--hard", "HEAD~1");
        Git("update-ref", "refs/remotes/origin/main", "HEAD");
        Commit("Mine", "mine.txt");
        _workspace = new()
        {
            Repositories = [new(_repo.Root, true, DateTimeOffset.UnixEpoch, Target: RepositoryInspector.Locate(_repo.Root), Group: "Work")],
            OpenTabs = [_repo.Root], ActiveTab = _repo.Root, Excluded = [In("not trusted")]
        };
    }

    public void Dispose()
    {
        _repo.Dispose();
        foreach (var file in _data.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _data.Delete(recursive: true);
        GC.SuppressFinalize(this);
    }

    protected static CancellationToken Token => TestContext.Current.CancellationToken;
    protected static GitWriter Writer => new(GitReader.Discover()!);
    protected static GitReader Reader => new(GitReader.Discover()!);

    protected Repository Root => new(_repo.Root) { Verify = () => RepositoryInspector.Require(_repo.Root, _workspace.Repositories[0].Target) };
    protected string Remote => _remote;
    protected string Git(params string[] arguments) => _repo.Run(arguments);
    protected string Id(string revision) => Git("rev-parse", revision);
    protected string At(string path) => Path.Combine(_repo.Root, path);
    private string In(string name) => Path.Combine(_data.FullName, name);
    private string Logs => In("logs");

    protected void Commit(string message, string file)
    {
        File.WriteAllText(At(file), message + "\n");
        Git("add", "--", file);
        Git("commit", "--quiet", "-m", message);
    }

    protected void Stage(string file)
    {
        File.WriteAllText(At(file), "staged\n");
        Git("add", "--", file);
    }

    protected string[] Locks => Directory.GetFiles(At(".git"), "*.lock", SearchOption.AllDirectories)
        .Select(file => Path.GetRelativePath(At(".git"), file).Replace('\\', '/')).Order().ToArray();

    // Every commit with the message of the crashed one, on a branch or not.
    protected int Made => Git("cat-file", "--batch-all-objects", "--batch-check=%(objecttype) %(objectname)").Split('\n')
        .Where(line => line.StartsWith("commit ", StringComparison.Ordinal))
        .Count(line => Git("log", "-1", "--format=%s", line[7..]).Contains("Crashed", StringComparison.Ordinal));

    protected string State() => string.Join('\n', File.ReadAllText(At(".git/HEAD")), Git("for-each-ref"), Git("ls-files", "--stage"),
        Git("--no-optional-locks", "status", "--porcelain=v2"), string.Join('\n', Locks), string.Join('\n', Directory
            .GetFiles(_repo.Root, "*", SearchOption.AllDirectories)
            .Where(file => !file.StartsWith(At(".git") + Path.DirectorySeparatorChar, StringComparison.Ordinal)).Order()
            .Select(file => $"{file}: {File.ReadAllText(file)}")));

    // The hook says something secret, and then waits until it is let go.
    protected void Hold(string hook, string when = "true", string? repository = null) =>
        ShellScript.Write(_hook = Path.Combine(repository ?? At(".git"), "hooks", hook), $"""
            {when} || exit 0
            echo 'see https://user:{Secret}@host/x?key={Secret}' >&2
            : > '{In("reached")}'
            while [ ! -e '{In("go")}' ]; do sleep 0.02; done
            """);

    // Once Git itself is done with a command, before RepoLark hears of it.
    protected void HoldAfter(string command) => ShellScript.Write(_git = _hook = At(".git/held-git"), $"""
        git='{GitReader.Discover()}'
        case " $* " in *' {command} '*) ;; *) exec "$git" "$@";; esac
        "$git" "$@"
        : > '{In("reached")}'
        while [ ! -e '{In("go")}' ]; do sleep 0.02; done
        """);

    protected void HoldRef(string reference, string point) =>
        Hold("reference-transaction", $"[ \"$1\" = {point} ] && grep -q ' {reference}'");

    // Does it, kills everything at the held point, and starts again.
    protected async Task CrashAsync(OperationKind kind, params string[] commits)
    {
        await RunToAsync(kind, commits, async app => await app.KillAsync(everything: true, Token));
        await RestartAsync(kind);
    }

    // RepoLark goes down alone. Git goes on without it, until the condition holds.
    protected async Task CrashAloneAsync(OperationKind kind, Func<bool> finished)
    {
        await RunToAsync(kind, [], async app => await app.KillAsync(everything: false, Token));
        File.WriteAllText(In("go"), "");
        var waited = Stopwatch.StartNew();
        while (!finished())
        {
            // What is there says whether Git is slow, stopped before the end, or left a lock behind.
            if (waited.Elapsed > TimeSpan.FromMinutes(1))
                Assert.Fail($"Git did not finish alone. HEAD has {Git("rev-list", "--count", "HEAD")} commits, locks: [{string.Join(", ", Locks)}]");
            await Task.Delay(10, Token);
        }
        await RestartAsync(kind);
    }

    private async Task RunToAsync(OperationKind kind, string[] commits, Func<CrashedApp, Task> kill)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The hooks are shell scripts.");
        await (await SqliteWorkspaceStore.OpenAsync(In("workspace.db"), Token)).SaveAsync(_workspace);
        using var app = CrashedApp.Start(_git, [kind.ToString(), _data.FullName, _repo.Root, .. commits]);
        await app.ReachedAsync(In("reached"), Token);
        await kill(app);
        File.Delete(_hook);
    }

    // What the app does at its next start. It may read, and nothing else.
    private async Task RestartAsync(OperationKind kind)
    {
        var before = State();
        var log = new OperationLog(Logs);
        Assert.Equal([kind], await log.Interrupted);
        await log.CloseAsync();
        string[] States() => File.ReadAllLines(Path.Combine(Logs, "operations.log"))
            .Select(line => JsonDocument.Parse(line).RootElement.GetProperty("state").GetString()!).ToArray();
        Assert.Equal(["Queued", "Running", "Interrupted"], States());

        var store = await SqliteWorkspaceStore.OpenAsync(In("workspace.db"), Token);
        Assert.Equal(JsonSerializer.Serialize(_workspace), JsonSerializer.Serialize(store.Load()));
        await Reader.ReadAsync(Root, Token);
        await Reader.SummaryAsync(Root, Token);
        await Reader.ConflictsAsync(Root, Token);
        await Reader.RefsAsync(Root, Token);
        await Reader.KeptAsync(Root, Token);
        await new GitRemoteSync(GitReader.Discover()!).ReadPullStateAsync(Root, Token);
        Assert.Equal(before, State());

        // It is told once.
        log = new OperationLog(Logs);
        Assert.Empty(await log.Interrupted);
        await log.CloseAsync();
        Assert.Equal(3, States().Length);
        foreach (var file in Directory.GetFiles(Logs))
            foreach (var leak in new[] { Secret, "host", "Crashed", _repo.Root, Root.Name })
                Assert.DoesNotContain(leak, File.ReadAllText(file));
        Assert.Equal(["operations.log"], Directory.GetFiles(Logs).Select(Path.GetFileName));
    }

    // The user is told which file is in the way, and it stays until they remove it.
    protected async Task BlockedByLocksAsync(Func<Task> write)
    {
        var before = State();
        var failure = await Assert.ThrowsAnyAsync<GitException>(write);
        Assert.Contains(".lock': File exists", failure.Detail);
        Assert.Equal(before, State());
        foreach (var file in Locks) File.Delete(At(".git/" + file));
        await write();
    }
}

public sealed class CommitCrashTests : CrashRecoveryTests
{
    [Fact]
    public async Task ACommitStoppedByItsHookWasNotMade()
    {
        var before = Id("HEAD");
        Stage("new.txt");
        Hold("pre-commit");
        await CrashAsync(OperationKind.Commit);
        Assert.Equal((before, 0), (Id("HEAD"), Made));
        Assert.Contains("A  new.txt", Git("status", "--porcelain"));
    }

    [Fact]
    public async Task ACommitStoppedBeforeTheBranchMovedLeavesLocksThatAreReportedAndKept()
    {
        var before = Id("HEAD");
        Stage("new.txt");
        HoldRef("refs/heads/main", Locked);
        await CrashAsync(OperationKind.Commit);
        Assert.Equal(before, Id("HEAD"));
        Assert.Contains("refs/heads/main.lock", Locks);
        // Only the user's own next commit is made.
        await BlockedByLocksAsync(() => Writer.CommitAsync(Root, "Again", Token));
        Assert.Equal((before, "Again"), (Id("HEAD~1"), Git("log", "-1", "--format=%s")));
    }

    [Fact]
    public async Task ACommitThatWasMadeIsNotMadeAgain()
    {
        var before = Id("HEAD");
        Stage("new.txt");
        Hold("post-commit");
        await CrashAsync(OperationKind.Commit);
        Assert.Equal((before, 1, ""), (Id("HEAD~1"), Made, Git("status", "--porcelain")));
    }

    [Fact]
    public async Task ACommitThatGitFinishedAloneIsNotMadeAgain()
    {
        var before = Id("HEAD");
        Stage("new.txt");
        // Git reads the message from RepoLark after pre-commit, so stopped there, RepoLark may not have sent it yet.
        Hold("commit-msg");
        await CrashAloneAsync(OperationKind.Commit, () => Id("HEAD") != before && Locks.Length == 0);
        Assert.Equal((before, 1, ""), (Id("HEAD~1"), Made, Git("status", "--porcelain")));
    }

    [Fact]
    public async Task AnAmendThatStoppedKeepsTheOldCommitAndTheStagedFiles()
    {
        var before = Id("HEAD");
        Stage("new.txt");
        HoldRef("refs/heads/main", Locked);
        await CrashAsync(OperationKind.Amend);
        Assert.Equal(before, Id("HEAD"));
        Assert.Equal(before, Assert.Single(await Reader.KeptAsync(Root, Token)).Ref.Commit);
        Assert.Contains("A  new.txt", Git("status", "--porcelain"));
    }
}

public sealed class BranchCrashTests : CrashRecoveryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMergeThatStoppedInItsHookIsShownAndCanBeFinishedOrAborted(bool finish)
    {
        var (before, dev) = (Id("HEAD"), Id("dev"));
        Hold("commit-msg");
        await CrashAsync(OperationKind.Merge, dev, before);
        Assert.Equal(before, Id("HEAD"));
        var state = (await Reader.ConflictsAsync(Root, Token))!;
        Assert.Equal((GitOperation.Merge, "dev", 0), (state.Operation, state.Theirs, state.Unresolved));
        if (finish)
        {
            Assert.True(await Writer.FinishAsync(Root, Token));
            Assert.Equal($"{before} {dev}", Git("log", "-1", "--format=%P"));
        }
        else
        {
            await Writer.AbortAsync(Root, Token);
            Assert.Equal((before, ""), (Id("HEAD"), Git("status", "--porcelain")));
        }
        Assert.Null(await Reader.ConflictsAsync(Root, Token));
    }

    [Fact]
    public async Task AMergeThatStoppedWithLocksIsNotMadeUntilTheUserRemovesThem()
    {
        var (before, dev) = (Id("HEAD"), Id("dev"));
        HoldRef("refs/heads/main", Locked);
        await CrashAsync(OperationKind.Merge, dev, before);
        Assert.Equal(before, Id("HEAD"));
        Assert.Equal(GitOperation.Merge, (await Reader.ConflictsAsync(Root, Token))!.Operation);
        await BlockedByLocksAsync(() => Writer.FinishAsync(Root, Token));
        Assert.Equal($"{before} {dev}", Git("log", "-1", "--format=%P"));
        Assert.Equal("1", Git("rev-list", "--count", "--merges", "HEAD"));
    }

    [Fact]
    public async Task AResetThatStoppedKeepsTheCommitTheBranchWasAt()
    {
        var before = Id("HEAD");
        Hold("post-index-change", "[ \"$1\" = 1 ]");
        await CrashAsync(OperationKind.Reset, Id("HEAD~1"));
        Assert.Equal(before, Id("HEAD"));
        Assert.Equal(before, Assert.Single(await Reader.KeptAsync(Root, Token)).Ref.Commit);
        Assert.Contains("D  mine.txt", Git("status", "--porcelain"));
    }

    [Theory]
    [InlineData(Locked, 0)]
    [InlineData(Updated, 1)]
    public async Task AStashThatStoppedLosesNoChanges(string point, int stashes)
    {
        Stage("new.txt");
        File.WriteAllText(At("mine.txt"), "edited\n");
        File.WriteAllText(At("untracked.txt"), "untracked\n");
        HoldRef("refs/stash", point);
        await CrashAsync(OperationKind.CreateStash);
        Assert.Equal(stashes, (await Reader.RefsAsync(Root, Token)).StashEntries.Count);
        Assert.Equal(("edited\n", "staged\n", "untracked\n"),
            (File.ReadAllText(At("mine.txt")), File.ReadAllText(At("new.txt")), File.ReadAllText(At("untracked.txt"))));
    }
}

public sealed class RemoteCrashTests : CrashRecoveryTests
{
    private static GitRemoteSync Sync => new(GitReader.Discover()!);
    private string Server => Git("--git-dir", Remote, "rev-parse", "main");

    [Fact]
    public async Task AFetchThatStoppedChangedNoBranchAndCanBeDoneAgain()
    {
        // Newer Git makes this alias when a fetch finds none, even beside a branch it cannot write.
        Git("remote", "set-head", "origin", "main");
        var (head, seen) = (Id("HEAD"), Id("origin/main"));
        HoldRef("refs/remotes/origin/main", Locked);
        await CrashAsync(OperationKind.Fetch);
        Assert.Equal((head, seen), (Id("HEAD"), Id("origin/main")));
        Assert.Contains("refs/remotes/origin/main.lock", Locks);
        await BlockedByLocksAsync(() => Sync.FetchAsync(Root, true, false, null, Token));
        Assert.Equal((head, Server), (Id("HEAD"), Id("origin/main")));
    }

    [Fact]
    public async Task APushStoppedByItsHookDidNotArrive()
    {
        Behind();
        var server = Server;
        Hold("pre-push");
        await CrashAsync(OperationKind.Push);
        Assert.Equal((server, server), (Server, Id("origin/main")));
    }

    [Fact]
    public async Task APushThatArrivedIsNotSentAgain()
    {
        Behind();
        var known = Server;
        Hold("post-receive", repository: Remote);
        await CrashAsync(OperationKind.Push);
        // Here nobody has heard yet that it arrived. The next fetch tells.
        Assert.Equal((Id("HEAD"), known), (Server, Id("origin/main")));
        Assert.Equal(1, (await Sync.ReadPullStateAsync(Root, Token)).Ahead);
        await Sync.FetchAsync(Root, true, false, null, Token);
        Assert.Equal(0, (await Sync.ReadPullStateAsync(Root, Token)).Ahead);
        Assert.Equal("1", Git("rev-list", "--count", $"{known}..{Server}"));
    }

    // On top of what the remote has, so that it takes a push.
    private void Behind()
    {
        Git("fetch", "--quiet", "origin");
        Git("reset", "--quiet", "--hard", "origin/main");
        Commit("Mine", "mine.txt");
    }
}
