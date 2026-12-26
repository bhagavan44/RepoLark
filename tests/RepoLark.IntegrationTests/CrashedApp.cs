using System.Diagnostics;
using RepoLark.Core;
using RepoLark.Git;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

// The parts of the app that write, in a process of their own that a test can kill. It has the app's workspace, its
// operation log and its Git writer, and does one thing. A script or a pause then holds it at a known point.
internal sealed class CrashedApp : IDisposable
{
    public const string Argument = "--as-crashed-app";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private readonly Process _process;

    private CrashedApp(Process process) => _process = process;

    // Stands in for Git, for what no hook can hold.
    private const string GitVariable = "REPOLARK_CRASHED_GIT";

    public static CrashedApp Start(params string[] arguments) => Start(null, arguments);

    public static CrashedApp Start(string? git, string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,
            "RepoLark.IntegrationTests" + (OperatingSystem.IsWindows() ? ".exe" : ""))) { RedirectStandardError = true };
        foreach (var argument in arguments.Prepend(Argument)) start.ArgumentList.Add(argument);
        if (git != null) start.Environment[GitVariable] = git;
        return new(Process.Start(start)!);
    }

    // Waits for the file that says where it is. Fails when the process ends first.
    public async Task ReachedAsync(string mark, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(Limit);
        while (!File.Exists(mark))
        {
            if (_process.HasExited) Assert.Fail($"It ended before it got there. {await _process.StandardError.ReadToEndAsync(token)}");
            await Task.Delay(10, limit.Token);
        }
    }

    // At once and without a chance to clean up, as in a crash. Everything is the computer going down.
    public async Task KillAsync(bool everything, CancellationToken token)
    {
        _process.Kill(everything);
        await _process.WaitForExitAsync(token);
    }

    public void Dispose()
    {
        if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        _process.Dispose();
    }

    public static int Run(string[] arguments)
    {
        try
        {
            (arguments switch
            {
                ["upgrade", var database, var mark, var statement] => UpgradeAsync(database, mark, int.Parse(statement)),
                [var kind, var data, var root, .. var commits] => WriteAsync(Enum.Parse<OperationKind>(kind), data, new(root), commits),
                _ => throw new ArgumentException("Nothing to do.")
            }).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    // Stops for good before one statement of the upgrade.
    private static Task UpgradeAsync(string database, string mark, int statement) =>
        SqliteWorkspaceStore.OpenAsync(database, new SqliteWorkspaceStore.OpenHooks(
            // With no room for what changed in memory, SQLite has to start writing the file before the end.
            Opened: db =>
            {
                using var command = db.CreateCommand();
                command.CommandText = "PRAGMA cache_size=1";
                command.ExecuteNonQuery();
            },
            Writing: _ =>
            {
                if (--statement > 0) return;
                File.WriteAllText(mark, "");
                Thread.Sleep(Timeout.Infinite);
            }), CancellationToken.None);

    private static async Task WriteAsync(OperationKind kind, string data, Repository repository, string[] commits)
    {
        var none = CancellationToken.None;
        var git = Environment.GetEnvironmentVariable(GitVariable) ?? GitReader.Discover()!;
        var (writer, reader, sync) = (new GitWriter(git), new GitReader(git), new GitRemoteSync(git));
        await SqliteWorkspaceStore.OpenAsync(Path.Combine(data, "workspace.db"));
        var feed = new OperationFeed();
        var log = new OperationLog(Path.Combine(data, "logs"));
        feed.Changed += log.Record;
        using var run = feed.Start(kind, repository.Name, repository.RootPath, () => { });
        Func<Task> work;
        switch (kind)
        {
            case OperationKind.Commit:
                work = () => writer.CommitAsync(repository, CrashRecoveryTests.Message, none);
                break;
            case OperationKind.Amend:
                var amend = await writer.PreviewAmendAsync(repository, none);
                work = () => writer.AmendAsync(repository, new(amend, CrashRecoveryTests.Message, true), none);
                break;
            case OperationKind.Reset:
                var reset = await writer.PreviewResetAsync(repository, commits[0], none);
                work = () => writer.ResetAsync(repository, new(reset, ResetMode.Hard, true), none);
                break;
            case OperationKind.Merge:
                work = () => writer.MergeAsync(repository, new(new(commits[0], "refs/heads/dev"), "main", commits[1]), none);
                break;
            case OperationKind.EditCommits:
                // The commits in their new order, after the first of the range.
                var range = await writer.ReadRangeAsync(repository, commits[0], none);
                work = () => writer.EditAsync(repository, new(range, commits[1..].Select(id => new EditStep(id, EditAction.Pick)).ToArray(), true), none);
                break;
            case OperationKind.CreateStash:
                var scope = await writer.PreviewStashAsync(repository, none);
                work = () => writer.StashAsync(repository, new(scope, true, CrashRecoveryTests.Message), none);
                break;
            case OperationKind.Fetch:
                work = () => sync.FetchAsync(repository, true, false, null, none);
                break;
            case OperationKind.Push:
                var plan = await reader.PlanPushAsync(repository, null, null, none);
                work = () => sync.PushAsync(repository, plan.Request(false), false, null, none);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
        run.Begin();
        await work();
        run.Succeed();
        await log.CloseAsync();
    }
}
