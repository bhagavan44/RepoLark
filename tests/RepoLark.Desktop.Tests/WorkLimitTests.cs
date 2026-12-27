using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using RepoLark.Core;
using RepoLark.Git;
using RepoLark.Infrastructure;
using static RepoLark.Desktop.Tests.AccessibilitySample;

namespace RepoLark.Desktop.Tests;

// How much work the window causes, counted. The time it takes is measured by build/Benchmark: docs/performance.md.
public class WorkLimitTests
{
    // Opens the window on the repository, with every start of Git written down.
    private static async Task<(MainWindow Window, Func<string[]> Started)> ShowAsync(AccessibilitySample sample)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows cannot start a script in the place of git.exe.");
        var log = Path.Combine(sample.Folder, "started");
        var script = Path.Combine(sample.Folder, "git-counted");
        ShellScript.Write(script, $"echo \"$*\" >> '{log}'\nexec '{GitReader.Discover()}' \"$@\"");
        var store = new Store { State = new() { Repositories = [new(sample.Local, false, DateTimeOffset.UtcNow, Target: RepositoryInspector.Locate(sample.Local))] } };
        var window = new MainWindow(new GitReader(script), store);
        window.Show();
        await Until(() => window.Shell.State.Repositories.All(item => item.Status != null));
        return (window, () =>
        {
            var lines = File.Exists(log) ? File.ReadAllLines(log) : [];
            File.Delete(log);
            return lines;
        });
    }

    private static async Task AtMostAsync(int most, string what, MainWindow window, Func<string[]> started, Action action)
    {
        await IdleAsync(window);
        started();
        action();
        await IdleAsync(window);
        // Whatever follows from it has begun by now.
        await Task.Delay(100, TestContext.Current.CancellationToken);
        await IdleAsync(window);
        var lines = started();
        Assert.True(lines.Length is > 0 && lines.Length <= most, $"{what} started Git {lines.Length} times, not {most}:\n{string.Join('\n', lines)}");
    }

    [AvaloniaFact]
    public async Task OpeningRefreshingAndHistoryStartGitAFewTimes()
    {
        using var sample = new AccessibilitySample(changes: false);
        var (window, started) = await ShowAsync(sample);
        try
        {
            // The last of them reads the status again once the folder is watched, as something can have changed until then.
            await AtMostAsync(21, "Opening", window, started, () => window.Shell.Open(sample.Local));
            var workspace = window.ActiveView!.Workspace;
            // The watcher can report late what was written before it, on a Mac by a long way, and each report reads the
            // status again. Without it, only what Refresh and History start themselves is counted.
            await Until(() => workspace.IsWatching);
            workspace.PauseWatching();
            await Until(() => !workspace.IsBehind);
            await AtMostAsync(20, "Refreshing", window, started, workspace.Reload);
            await AtMostAsync(4, "History", window, started, () => workspace.Nav.SelectedIndex = 1);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ReviewingAndFetchingARepositoryStartsGitAFewTimes()
    {
        using var sample = new AccessibilitySample(changes: false);
        var (window, started) = await ShowAsync(sample);
        try
        {
            window.RemoteSync = new GitRemoteSync(Path.Combine(sample.Folder, "git-counted"));
            window.Shell.State.Repositories[0].IsSelected = true;
            await IdleAsync(window);
            started();
            window.Home.Fetch.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Until(() => window.FetchReview.StartCommand.CanExecute(null));
            var lines = started();
            Assert.True(lines.Length is > 0 and <= 6, string.Join('\n', lines));
            window.FetchReview.StartCommand.Execute(null);
            await Until(() => window.Work.Rows is [{ IsDone: true }]);
            // Reading the row again afterwards can have begun.
            lines = started();
            Assert.Single(lines, line => line.Contains(" fetch --progress ", StringComparison.Ordinal));
            Assert.True(lines.Length <= 20, string.Join('\n', lines));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ALongHistoryDrawsOnlyWhatIsOnScreen()
    {
        var window = new MainWindow(new WindowTests.Reader());
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            workspace.Nav.SelectedIndex = 1;
            var history = workspace.HistoryView.History;
            await Until(() => history.ItemCount >= HistoryPage.Size);
            await IdleAsync(window);
            Assert.InRange(history.GetRealizedContainers().Count(), 1, 40);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task TwentyTabsLeaveNoWatcherAndNoView()
    {
        using var sample = new AccessibilitySample(changes: false);
        var window = await AccessibilitySample.ShowAsync();
        try
        {
            var views = new List<WeakReference>();
            for (var i = 0; i < 20; i++) views.Add(await OpenAndCloseAsync(window, sample.Local, first: i == 0));
            for (var i = 0; i < 100 && (views.Count(view => view.IsAlive) > 1 || Watches(sample.Local) > 0); i++)
            {
                await Task.Delay(10, TestContext.Current.CancellationToken);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Assert.Equal(0, Watches(sample.Local));
            // Avalonia can remember the last control that was used.
            Assert.InRange(views.Count(view => view.IsAlive), 0, 1);
        }
        finally { window.Close(); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> OpenAndCloseAsync(MainWindow window, string folder, bool first)
    {
        await window.OpenAsync(new(folder));
        await IdleAsync(window);
        // The count below would also be 0 if it looked for the wrong thing.
        if (first && OperatingSystem.IsLinux()) Assert.InRange(Watches(folder), 1, 2);
        var view = new WeakReference(window.ActiveView);
        window.Shell.Close(window.Shell.ActiveTab);
        await IdleAsync(window);
        return view;
    }

    // How many watches this process has on the folder. Tests that run beside this one watch others.
    private static int Watches(string folder)
    {
        if (!OperatingSystem.IsLinux()) return 0;
        var start = new ProcessStartInfo("stat") { RedirectStandardOutput = true };
        foreach (var argument in new[] { "-c", "%i", folder }) start.ArgumentList.Add(argument);
        using var stat = Process.Start(start)!;
        var node = " ino:" + long.Parse(stat.StandardOutput.ReadToEnd(), CultureInfo.InvariantCulture).ToString("x", CultureInfo.InvariantCulture) + " ";
        return Directory.GetFiles("/proc/self/fdinfo").Sum(file =>
        {
            try { return File.ReadLines(file).Count(line => line.StartsWith("inotify", StringComparison.Ordinal) && line.Contains(node, StringComparison.Ordinal)); }
            catch (IOException) { return 0; } // Closed since it was listed.
        });
    }
}
