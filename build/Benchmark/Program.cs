using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RepoLark.Core;
using RepoLark.Desktop;
using RepoLark.Git;
using RepoLark.Infrastructure;

namespace RepoLark.Benchmark;

// Usage: RepoLark.Benchmark [--runs 20] [--commits 100000] [--files 10000] [--repositories 50] [--report file.md]
// It only reports. A slow machine is no failure. What is measured and what "cold" means: docs/performance.md.
internal static class Program
{
    private const string Shown = "shown";
    private static readonly StringBuilder Report = new();

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    private static async Task<int> Main(string[] arguments)
    {
        if (arguments is ["--launch", var workspace])
        {
            InWindow(() => LaunchAsync(workspace));
            return 0;
        }

        int Option(string name, int standard) =>
            Array.IndexOf(arguments, name) is >= 0 and var at ? int.Parse(arguments[at + 1], CultureInfo.InvariantCulture) : standard;
        var (runs, commits, files, repositories) = (Option("--runs", 20), Option("--commits", 100_000), Option("--files", 10_000), Option("--repositories", 50));
        Write("# RepoLark benchmark\n");
        DescribeMachine();
        Console.Error.WriteLine("Making the repositories…");
        using var fixture = new Fixture(commits, files, repositories);
        Write($"- One repository with {commits:N0} commits, {files:N0} files and a merge across rows 200 and 201. {repositories} small ones with 20 commits and 20 files");
        var forgets = Fixture.Forget(fixture.Large);
        Write(forgets
            ? "- Cold: Linux was asked to forget the contents of the files involved before each run. Names, sizes and times of files, and pages in use by a running process, stay known"
            : "- Cold: not measured, as this system has no way to drop file contents from memory without administrator rights");
        Write($"- p95 of {runs} runs, by nearest rank\n");
        Write("| Milliseconds | Median | p95 | Highest | Target |\n| --- | ---: | ---: | ---: | ---: |");

        var database = Path.Combine(fixture.Folder, "workspace.db");
        await RegisterAsync(database, [fixture.Large, .. fixture.Small.Skip(1)]);
        // The first start of a build compiles and caches more than later ones.
        Launch(database);
        foreach (var cold in forgets ? new[] { true, false } : [false])
            Row($"Start to the saved home page, {repositories} repositories, {Name(cold)}", 1000, Times(runs, () =>
            {
                if (!cold) return;
                Fixture.Forget(AppContext.BaseDirectory);
                Fixture.Forget(Path.GetDirectoryName(database)!);
            }, () => Launch(database)));

        var git = new GitReader(GitReader.Discover() ?? throw new InvalidOperationException("Install Git first."));
        var large = new Repository(fixture.Large);
        await MeasureReadsAsync(git, large, fixture.Large, runs, forgets);

        InWindow(() => MeasureWindowAsync(git, fixture, runs, forgets));

        if (Array.IndexOf(arguments, "--report") is >= 0 and var given) await File.WriteAllTextAsync(arguments[given + 1], Report.ToString());
        return 0;
    }

    // Waits here, as whatever follows an await would run on the UI thread, which cannot stop itself.
    private static void InWindow(Func<Task> work)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(Program));
        session.Dispatch(async () =>
        {
            await work();
            return true;
        }, CancellationToken.None).GetAwaiter().GetResult();
    }

    private static string Name(bool cold) => cold ? "cold" : "warm";

    private static void Write(string line)
    {
        Report.Append(line).Append('\n');
        Console.WriteLine(line);
    }

    private static void DescribeMachine()
    {
        string First(string file, string start) => File.Exists(file)
            ? File.ReadLines(file).FirstOrDefault(line => line.StartsWith(start, StringComparison.Ordinal))?.Split(':', 2)[1].Trim() ?? "" : "";
        Write($"- {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC, {RuntimeInformation.OSDescription}, {RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.FrameworkDescription}");
        Write($"- {Environment.ProcessorCount} processors {First("/proc/cpuinfo", "model name")}, {First("/proc/meminfo", "MemTotal")} memory");
        Write($"- {Encoding.UTF8.GetString(Fixture.Git(Directory.GetCurrentDirectory(), "--version")).Trim()}");
        if (File.Exists("/proc/loadavg")) Write($"- Load at the start: {string.Join(' ', File.ReadAllText("/proc/loadavg").Split(' ')[..3])}");
    }

    // ---- Numbers

    private static double[] Times(int runs, Action prepare, Func<double> run) => [.. Enumerable.Range(0, runs).Select(_ =>
    {
        prepare();
        return run();
    })];

    private static double Clock(Action action)
    {
        var start = Stopwatch.GetTimestamp();
        action();
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private static async Task<double> ClockAsync(Func<Task> action)
    {
        var start = Stopwatch.GetTimestamp();
        await action();
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private static void Row(string what, double? target, IReadOnlyCollection<double> times)
    {
        double Rank(double share) => times.Order().ElementAt((int)Math.Ceiling(share * times.Count) - 1);
        Write(string.Create(CultureInfo.InvariantCulture, $"| {what} | {Rank(0.5):0.0} | {Rank(0.95):0.0} | {times.Max():0.0} | {(target is { } limit ? limit.ToString("0", CultureInfo.InvariantCulture) : "")} |"));
    }

    // ---- Start

    private static async Task RegisterAsync(string database, string[] folders)
    {
        var store = await SqliteWorkspaceStore.OpenAsync(database, CancellationToken.None);
        await store.SaveAsync(new WorkspaceState
        {
            Repositories = [.. folders.Select(folder => new SavedRepository(folder, false, DateTimeOffset.UnixEpoch, Target: RepositoryInspector.Locate(folder)))]
        });
        await store.FlushAsync();
    }

    // From starting the process to a drawn window with the saved list, as this process sees it.
    private static double Launch(string database)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardInput = true };
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet") start.ArgumentList.Add(typeof(Program).Assembly.Location);
        foreach (var argument in new[] { "--launch", database }) start.ArgumentList.Add(argument);
        var clock = Stopwatch.StartNew();
        using var process = Process.Start(start)!;
        while (process.StandardOutput.ReadLine() is { } line)
            if (line == Shown) break;
        var time = clock.Elapsed.TotalMilliseconds;
        process.WaitForExit();
        return process.ExitCode == 0 ? time : throw new InvalidOperationException("The start failed.");
    }

    private static async Task LaunchAsync(string database)
    {
        var (store, problem) = await StartUp.OpenWorkspaceAsync(database);
        if (problem != null) throw new InvalidOperationException(problem);
        var window = new MainWindow(store: store, settings: store);
        window.Show();
        window.UpdateLayout();
        if (Rows(window.Home.List) == 0) throw new InvalidOperationException("The home page is empty.");
        Draw(window);
        Console.WriteLine(Shown);
        window.Close();
    }

    // CaptureRenderedFrame first does all work that waits for the UI thread, such as what the reads after a start found.
    // A desktop draws before that.
    private static void Draw(Window window)
    {
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Render);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.GetLastRenderedFrame() ?? throw new InvalidOperationException("Nothing was drawn.");
    }

    private static int Rows(ItemsControl list) => list.GetRealizedContainers().Count(row => row.IsEffectivelyVisible);

    // ---- Git, reading and layout without a window

    private static readonly string[] Status = ["--no-optional-locks", "-c", "core.fsmonitor=false", "status", "--porcelain=v2", "--branch", "-z", "--untracked-files=all"];

    private static async Task MeasureReadsAsync(GitReader git, Repository repository, string folder, int runs, bool forgets)
    {
        var head = Encoding.ASCII.GetString(Fixture.Git(folder, "rev-parse", "HEAD")).Trim();
        // The arguments GitReader uses for a page.
        string[] log = ["--no-pager", "log", "--topo-order", "--no-color", "--no-show-signature", "--no-notes", "--no-patch", "--encoding=UTF-8", "-z",
            "--format=%H%x00%P%x00%an%x00%as%x00%aI%x00%s", "--skip=0", "--max-count=201", head, "--"];
        foreach (var cold in forgets ? new[] { true, false } : [false])
        {
            void Prepare() { if (cold) Fixture.Forget(folder); }
            Row($"Status: git status alone, {Name(cold)}", null, Times(runs, Prepare, () => Clock(() => Fixture.Git(folder, Status))));
            var reads = new List<double>();
            for (var i = 0; i < runs; i++)
            {
                Prepare();
                reads.Add(await ClockAsync(() => git.ReadAsync(repository, CancellationToken.None)));
            }
            Row($"Status: all of GitReader, {Name(cold)}", null, reads);
            Row($"First 200 commits: git log alone, {Name(cold)}", null, Times(runs, Prepare, () => Clock(() => Fixture.Git(folder, log))));
            var pages = new List<double>();
            for (var i = 0; i < runs; i++)
            {
                Prepare();
                pages.Add(await ClockAsync(() => git.HistoryAsync(repository, head, 0, CancellationToken.None)));
            }
            Row($"First 200 commits: all of GitReader, {Name(cold)}", null, pages);
        }

        // With every file changed, as a clean status has next to nothing to parse.
        var line = Encoding.ASCII.GetBytes($"1 .M N... 100644 100644 100644 {head} {head} files/00/00000.txt\0");
        byte[] changed = [.. Encoding.ASCII.GetBytes($"# branch.oid {head}\0# branch.head main\0"), .. Enumerable.Repeat(line, 10_000).SelectMany(bytes => bytes)];
        Row("Status: parsing 10,000 changed files", null, Times(runs, () => { }, () => Clock(() => StatusParser.Parse(changed))));
        var page = await git.HistoryAsync(repository, head, 0, CancellationToken.None);
        Row("First 200 commits: placing the graph", null, Times(runs, () => { }, () => Clock(() =>
        {
            var graph = new CommitGraph();
            foreach (var commit in page.Commits) graph.Append(commit);
        })));
    }

    // ---- In a window

    private static async Task Until(Func<bool> done, string what)
    {
        for (var start = Stopwatch.GetTimestamp(); !done(); await Task.Delay(1))
            if (Stopwatch.GetElapsedTime(start) > TimeSpan.FromMinutes(2)) throw new TimeoutException(what);
    }

    private static async Task MeasureWindowAsync(GitReader git, Fixture fixture, int runs, bool forgets)
    {
        MainWindow Show(params string[] folders)
        {
            var window = new MainWindow(git, new Saved(folders));
            window.Show();
            window.UpdateLayout();
            return window;
        }

        var stalls = new List<(string What, List<double> Waits)>();
        foreach (var cold in forgets ? new[] { true, false } : [false])
        {
            var (status, history, drawing) = (new List<double>(), new List<double>(), new List<double>());
            var (statusWaits, historyWaits) = (new List<double>(), new List<double>());
            // One more than counted: the first builds the views for the first time.
            for (var i = -1; i < runs; i++)
            {
                var window = Show(fixture.Large);
                await Until(() => window.Shell.State.Repositories.All(item => item.Status != null), "first refresh");
                if (cold) Fixture.Forget(fixture.Large);
                using (var thread = new UiThread())
                {
                    var time = await ClockAsync(async () =>
                    {
                        window.Shell.Open(fixture.Large);
                        await Until(() => window.ActiveView!.Workspace is { IsBusy: false, Body.IsVisible: true }, "status");
                        window.UpdateLayout();
                    });
                    if (i >= 0) statusWaits.Add(thread.Stop());
                    if (i >= 0) status.Add(time);
                }
                var workspace = window.ActiveView!.Workspace;
                if (cold) Fixture.Forget(fixture.Large);
                using (var thread = new UiThread())
                {
                    var time = await ClockAsync(async () =>
                    {
                        workspace.Nav.SelectedIndex = 1;
                        await Until(() => workspace.HistoryView.History.ItemCount >= 200 && Rows(workspace.HistoryView.History) > 0, "history");
                        window.UpdateLayout();
                    });
                    if (i >= 0) historyWaits.Add(thread.Stop());
                    if (i >= 0) history.Add(time);
                }
                var drawn = Clock(() => Draw(window));
                if (i >= 0) drawing.Add(drawn);
                await Until(() => !workspace.IsBusy, "idle");
                window.Close();
            }
            Row($"Open a repository until its status is laid out, {Name(cold)}", 2000, status);
            Row($"Open History until 200 rows are listed and laid out, {Name(cold)}", 2000, history);
            Row($"Draw that window without a graphics card, {Name(cold)}", null, drawing);
            stalls.Add(($"Longest wait of a key press while opening a repository, {Name(cold)}", statusWaits));
            stalls.Add(($"Longest wait of a key press while opening History, {Name(cold)}", historyWaits));
        }

        {
            var window = Show(fixture.Small);
            var state = window.Shell.State;
            await Until(() => state.Repositories.All(item => item.Status != null), "first refresh");
            var refresh = new List<double>();
            var waits = new List<double>();
            for (var i = 0; i < runs; i++)
            {
                using var thread = new UiThread();
                var asked = DateTimeOffset.UtcNow;
                refresh.Add(await ClockAsync(() => state.RefreshAsync(state.Repositories, git, CancellationToken.None)));
                waits.Add(thread.Stop());
                if (state.Repositories.FirstOrDefault(item => item.Problem != null || item.CheckedAt < asked) is { } failed)
                    throw new InvalidOperationException($"{failed.Name} was not read. {failed.Problem}");
            }
            stalls.Add(($"Longest wait of a key press while refreshing {fixture.Small.Length} repositories", waits));
            Row($"Refresh {fixture.Small.Length} small repositories, warm", 15_000, refresh);
            window.Close();
        }

        // Without drawing, which a desktop does on another thread.
        foreach (var (what, waits) in stalls) Row(what, 100, waits);

        await CycleAsync(git, fixture);
    }

    // ---- What stays behind

    private static async Task CycleAsync(GitReader git, Fixture fixture)
    {
        Write("\nOpen, refresh and close the large repository and a small one, 20 times.\n");
        Write("| After | Watched folders | Open files | Child processes | Managed memory, MiB | Process memory, MiB |\n| --- | ---: | ---: | ---: | ---: | ---: |");
        var window = new MainWindow(git, new Saved([fixture.Large, fixture.Small[0]]));
        window.Show();
        await Until(() => window.Shell.State.Repositories.All(item => item.Status != null), "first refresh");
        await RecordAsync("start");
        for (var cycle = 1; cycle <= 20; cycle++)
        {
            foreach (var folder in new[] { fixture.Large, fixture.Small[0] })
            {
                window.Shell.Open(folder);
                var workspace = window.ActiveView!.Workspace;
                await Until(() => workspace is { IsBusy: false, Body.IsVisible: true }, "open");
                workspace.Nav.SelectedIndex = 1;
                await Until(() => !workspace.IsBusy && workspace.HistoryView.History.ItemCount > 0, "history");
                workspace.Reload();
                await Until(() => !workspace.IsBusy, "refresh");
                if (cycle == 1 && folder == fixture.Large) await RecordAsync("the first repository, still open");
                window.Shell.Close(window.Shell.ActiveTab);
            }
            if (cycle is 1 or 5 or 10 or 15 or 20) await RecordAsync(cycle == 1 ? "1 cycle" : $"{cycle} cycles");
        }
        window.Close();

        async Task RecordAsync(string when)
        {
            // Watchers and readers end off the UI thread.
            for (var i = 0; i < 5; i++)
            {
                await Task.Delay(100);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            using var process = Process.GetCurrentProcess();
            var (watches, open, children) = Handles();
            Write(string.Create(CultureInfo.InvariantCulture, $"| {when} | {watches} | {open} | {children} | {GC.GetTotalMemory(true) / 1048576.0:0.0} | {process.WorkingSet64 / 1048576.0:0} |"));
        }
    }

    private static (string Watches, string Open, string Children) Handles()
    {
        if (!OperatingSystem.IsLinux())
        {
            using var process = Process.GetCurrentProcess();
            return ("not known", process.HandleCount.ToString(CultureInfo.InvariantCulture), "not known");
        }
        var watches = Directory.GetFiles("/proc/self/fdinfo").Sum(file =>
        {
            try { return File.ReadLines(file).Count(line => line.StartsWith("inotify wd:", StringComparison.Ordinal)); }
            catch (IOException) { return 0; } // Closed since it was listed.
        });
        var children = Directory.GetDirectories("/proc/self/task").Sum(task =>
        {
            try { return File.ReadAllText(Path.Combine(task, "children")).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length; }
            catch (IOException) { return 0; }
        });
        return ($"{watches}", $"{Directory.GetFiles("/proc/self/fd").Length}", $"{children}");
    }

    // The list of a workspace that is never written.
    private sealed class Saved(string[] folders) : IWorkspaceStore
    {
        public WorkspaceState Load() => new()
        {
            Repositories = [.. folders.Select(folder => new SavedRepository(folder, false, DateTimeOffset.UnixEpoch, Target: RepositoryInspector.Locate(folder)))]
        };

        public Task SaveAsync(WorkspaceState state) => Task.CompletedTask;
    }
}
