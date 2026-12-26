using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

// A repository with something of everything to show: a remote, branches, a tag, a stash and changed files, all made for
// one test and gone after it. The window finds Git and pairs its readers and writers itself, as in the app.
internal sealed class AccessibilitySample : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-audit-");

    public AccessibilitySample(bool changes = true)
    {
        Directory.CreateDirectory(Remote);
        Git(Remote, "init", "--quiet", "--bare", "--initial-branch=main", "--template=");
        Git(_root.FullName, "clone", "--quiet", Remote, Local);
        foreach (var (key, value) in new[] { ("user.name", "Avery Chen"), ("user.email", "avery@example.invalid"), ("commit.gpgSign", "false"),
                     ("tag.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks") })
            Git(Local, "config", key, value);
        Git(Local, "switch", "--quiet", "-c", "main");
        Commit("Create Orchard workspace", ("README.md", "Orchard\n"), ("src/Sidebar.cs", "a\nb\nc\n"), ("src/Tree.cs", "tree\n"));
        Git(Local, "branch", "done");
        Commit("Add the sidebar", ("src/Sidebar.cs", "a\nwide\nc\n"));
        Git(Local, "push", "--quiet", "-u", "origin", "main");
        Git(Local, "remote", "set-head", "origin", "main");
        Git(Local, "tag", "-m", "First", "v1.0");
        Git(Local, "switch", "--quiet", "-c", "feature/login", "HEAD~1");
        Commit("Make the sidebar narrow", ("src/Sidebar.cs", "a\nnarrow\nc\n"));
        Git(Local, "switch", "--quiet", "main");
        Write("src/Tree.cs", "tree\nstashed\n");
        Git(Local, "stash", "push", "--quiet", "-m", "Try a tree");
        if (!changes) return;
        Commit("Show files as a tree", ("src/Tree.cs", "tree\nleaf\n"));
        Commit("Explain the sidebar", ("docs/guide.md", "guide\n"));
        Change();
    }

    public string Folder => _root.FullName;
    public string Local => Path.Combine(_root.FullName, "orchard");
    public string Remote => Path.Combine(_root.FullName, "orchard.git");

    public void Change()
    {
        Write("src/Sidebar.cs", "a\nwide\nstaged\nc\n");
        Git(Local, "add", "--all");
        Write("src/Sidebar.cs", "a\nwide\nstaged\nc\nedited\n");
        Write("README.md", "Orchard\nmore\n");
        Write("notes/ideas.txt", "ideas\n");
    }

    // Commits that only the remote has.
    public void Arrive(params (string Path, string Text)[] files) => ArriveOn("main", files);

    public void ArriveOn(string branch, params (string Path, string Text)[] files)
    {
        var other = Path.Combine(_root.FullName, "other");
        Git(_root.FullName, "clone", "--quiet", "--branch", branch, Remote, other);
        foreach (var (path, text) in files) File.WriteAllText(Path.Combine(other, path), text);
        Git(other, "add", "--all");
        Git(other, "-c", "user.name=Sam", "-c", "user.email=sam@example.invalid", "commit", "--quiet", "-m", "Explain Orchard");
        Git(other, "push", "--quiet");
    }

    public void Write(string path, string text)
    {
        var full = Path.Combine(Local, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private void Commit(string message, params (string Path, string Text)[] files)
    {
        foreach (var (path, text) in files) Write(path, text);
        Git(Local, "add", "--all");
        Git(Local, "commit", "--quiet", "-m", message);
    }

    public string Git(string folder, params string[] arguments) => GitExpecting(0, folder, arguments);

    public string GitExpecting(int exit, string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_root.FullName, "empty.gitconfig");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(exit, process.ExitCode);
        return output.TrimEnd();
    }

    public static async Task<MainWindow> ShowAsync(IWorkspaceStore? store = null, ISettingsStore? settings = null)
    {
        var window = new MainWindow(store: store ?? new Store(), settings: settings ?? new SettingsStore());
        window.Show();
        await Until(() => window.Home.Add.IsEnabled);
        window.UpdateLayout();
        return window;
    }

    public async Task<(MainWindow Window, WorkspaceView Workspace)> OpenAsync()
    {
        var window = await ShowAsync();
        await window.OpenAsync(new(Local));
        await IdleAsync(window);
        return (window, window.ActiveView!.Workspace);
    }

    public static async Task Until(Func<bool> done, string? what = null)
    {
        for (var i = 0; i < 1000 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(done(), what);
    }

    public static async Task IdleAsync(MainWindow window)
    {
        for (var quiet = 0; quiet < 2; quiet++)
        {
            await Until(() => window.ActiveView?.Workspace.IsBusy != true, "still busy");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    public static async Task Press(MainWindow window, Button button, Func<bool> done)
    {
        await Until(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled, $"{button.Name} cannot be pressed");
        // As with the keyboard, the button that was pressed has the focus.
        button.Focus(Avalonia.Input.NavigationMethod.Tab);
        await ActAsync(() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), done, $"nothing came of {button.Name ?? button.Content as string}");
        await IdleAsync(window);
    }

    // The watcher can start a read just before, and a question that is asked while one runs is dropped.
    private static async Task ActAsync(Action act, Func<bool> done, string failed)
    {
        for (var tries = 0; tries < 5 && !done(); tries++)
        {
            act();
            for (var i = 0; i < 100 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        await Until(done, failed);
    }

    public static async Task Choose(MainWindow window, Control view, string row, string item, Func<bool> done)
    {
        await IdleAsync(window);
        await ActAsync(() =>
        {
            var more = view.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == $"More actions for {row}");
            more.BringIntoView();
            more.Focus(Avalonia.Input.NavigationMethod.Tab);
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var menu = (view as BranchesView)?.RowMenu ?? ((RemotesView)view).RowMenu!;
            var chosen = menu.Items.Cast<MenuItem>().Single(i => ((string)i.Header!).StartsWith(item, StringComparison.Ordinal));
            chosen.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Hide();
        }, done, $"nothing came of {item} for {row}");
        await IdleAsync(window);
    }

    // Git objects are read-only, and Windows does not delete such a file.
    public static void Delete(string folder)
    {
        // A closed window stops its Git processes without waiting for them, and one can still be writing.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
                Directory.Delete(folder, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 20) { Thread.Sleep(250); }
        }
    }

    public void Dispose() => Delete(_root.FullName);
}
