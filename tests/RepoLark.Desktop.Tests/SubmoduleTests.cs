using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.Desktop.Tests;

// Submodules looked at, set up and updated in the window with Git itself.
public sealed class SubmoduleTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-submodules-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        // Git objects can be read-only on Windows.
        if (OperatingSystem.IsWindows())
            foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _root.Delete(recursive: true);
    }

    private string Main => At("orchard");
    private string At(string name) => Path.GetFullPath(Path.Combine(_root.FullName, name));
    private string Inside(string path) => Path.GetFullPath(Path.Combine(Main, path));

    private string Git(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = At("empty.gitconfig");
        foreach (var argument in (string[])["-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", "-c", "protocol.file.allow=always", .. arguments])
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output.Trim();
    }

    private void Grow(string folder, string file, string text)
    {
        File.WriteAllText(Path.Combine(folder, file), text);
        Git(folder, "add", "--all");
        Git(folder, "commit", "--quiet", "-m", $"Change {file}");
    }

    // Three submodules. Only the last is there, one commit behind.
    private void Prepare()
    {
        Git(_root.FullName, "init", "--quiet", "--initial-branch=main", "start");
        Grow(At("start"), "readme.txt", "apples\n");
        foreach (var name in new[] { "seeds", "soil", "tools" })
        {
            Git(_root.FullName, "init", "--quiet", "--initial-branch=main", name);
            Grow(At(name), "a.txt", "one\n");
            Grow(At(name), "a.txt", "two\n");
            Git(At("start"), "submodule", "--quiet", "add", At(name), "libs/" + name);
        }
        Git(At("start"), "commit", "--quiet", "-m", "Add submodules");
        Git(_root.FullName, "clone", "--quiet", At("start"), Main);
        Git(Main, "config", "protocol.file.allow", "always");
        Git(Main, "submodule", "--quiet", "update", "--init", "--", "libs/tools");
        Git(Inside("libs/tools"), "checkout", "--quiet", "HEAD~1");
    }

    private async Task<(MainWindow Window, WorkspaceView Workspace)> OpenAsync()
    {
        var window = new MainWindow(new GitReader(GitReader.Discover()!)) { RemoteSync = new GitRemoteSync(GitReader.Discover()!) };
        window.Show();
        return (window, await TabAsync(window, Main));
    }

    private static async Task<WorkspaceView> TabAsync(MainWindow window, string path)
    {
        await window.OpenAsync(new(path));
        var workspace = window.ActiveView!.Workspace;
        workspace.Writer = new GitWriter(GitReader.Discover()!);
        workspace.Nav.SelectedIndex = 2;
        await IdleAsync(window, workspace);
        // Turns the buttons on, as the writer came after the first read.
        workspace.Reload();
        await IdleAsync(window, workspace);
        return workspace;
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 1000 && !done(); i++) await Task.Delay(10, Token);
        Assert.True(done());
    }

    private static async Task IdleAsync(MainWindow window, WorkspaceView workspace)
    {
        await Until(() => workspace is { IsBusy: false, Repository: not null });
        window.UpdateLayout();
    }

    private static async Task Press(MainWindow window, WorkspaceView workspace, Button button, Func<bool> done)
    {
        await Until(() => !workspace.IsBusy && button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => done() && !workspace.IsBusy);
        window.UpdateLayout();
    }

    private static SubmoduleRow[] Rows(WorkspaceView workspace) => workspace.Branches.SubmoduleList.Rows.Items.Cast<SubmoduleRow>().ToArray();

    private static Button Find(WorkspaceView workspace, string name) => workspace.Branches.SubmoduleList.GetVisualDescendants().OfType<Button>()
        .Single(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == name);

    private static string Facts(SubmoduleItem item) => string.Join("\n", item.Facts.Select(fact => fact.Automation));

    private static void Both(MainWindow window, string name)
    {
        foreach (var theme in new[] { ThemePreference.Light, ThemePreference.Dark })
        {
            window.ThemeChoice = theme;
            window.UpdateLayout();
            WindowTests.Capture(window, $"{name}-{theme.ToString().ToLowerInvariant()}");
        }
    }

    [AvaloniaFact]
    public async Task OnlyTheTickedOnesAreSetUpAndFailedOnesAreTriedAgainOnRequest()
    {
        Prepare();
        Directory.Move(At("soil"), At("away"));
        var (window, workspace) = await OpenAsync();
        try
        {
            var index = File.ReadAllBytes(Inside(".git/index"));
            Assert.Equal(["Not initialized", "Not initialized", "At another commit than the recorded one · Not trusted, so its changes were not looked for"],
                Rows(workspace).Select(row => row.State));
            workspace.Branches.SubmoduleList.BringIntoView();
            Both(window, "submodule-list");

            var (list, review) = (workspace.Branches.SubmoduleList, workspace.SubmoduleReview);
            await Press(window, workspace, list.Update, () => review.IsVisible);
            Assert.True(review.Cancel.IsFocused);
            // Nothing is ticked for the user, and one that is not trusted cannot be.
            Assert.False(review.Accept.IsEnabled);
            var items = review.Shown;
            Assert.Equal([true, true, false], items.Select(item => item.CanChoose));
            Assert.Contains("Open it first", items[2].Blocked);
            // Git can write the folder with "/" on every system.
            Assert.Contains($"Clones from {At("seeds")} (a folder on this computer)", Facts(items[0]).Replace('/', Path.DirectorySeparatorChar));
            Assert.Contains($"Recorded: {Git(At("seeds"), "rev-parse", "HEAD")[..8]}", Facts(items[0]));
            Both(window, "submodule-review");
            (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
            window.UpdateLayout();
            Assert.True(review.Cancel.TranslatePoint(new(0, review.Cancel.Bounds.Height), window)!.Value.Y < window.Height);
            Both(window, "submodule-review-small");

            items[0].IsChosen = items[1].IsChosen = true;
            Assert.Equal("Update 2 submodules", review.Accept.Content);
            await Press(window, workspace, review.Accept, () => review.Again.IsVisible);
            Assert.StartsWith("Done. It is at", items[0].Outcome);
            Assert.StartsWith("libs/soil could not be cloned. Nothing was left behind.", items[1].Failure);
            Assert.NotEmpty(items[1].FailureDetail!);
            Assert.Null(items[2].Outcome);
            Assert.Equal("Updated 1 of 2 submodules", review.Title.Text);
            Assert.True(review.Cancel.IsFocused);
            Both(window, "submodule-partly");
            Assert.Equal(index, File.ReadAllBytes(Inside(".git/index")));
            Assert.Equal("two\n", File.ReadAllText(Inside("libs/seeds/a.txt")).ReplaceLineEndings("\n"));
            // The new one is not trusted, so only its files were read.
            Assert.Equal("At the recorded commit · Not trusted, so its changes were not looked for", Rows(workspace)[0].State);

            // Only the one that failed comes back, after another look.
            Directory.Move(At("away"), At("soil"));
            await Press(window, workspace, review.Again, () => review.Shown.Count == 1);
            Assert.Equal("Update the submodule libs/soil?", review.Title.Text);
            await Press(window, workspace, review.Accept, () => review.Title.Text == "Updated libs/soil");
            Assert.False(review.Again.IsVisible);
            Assert.StartsWith("At the recorded commit", Rows(workspace)[1].State);
            await Press(window, workspace, review.Cancel, () => !review.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task OpeningOneAsksForTrustAndThenItsChangesShow()
    {
        Prepare();
        var (window, workspace) = await OpenAsync();
        try
        {
            await Until(() => workspace.Branches.SubmoduleList.Rows.ItemCount == 3);
            Find(workspace, "Open submodule libs/tools").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => window.Shell.Tabs.Count == 3);
            Assert.Equal("Do you trust tools?", window.ActiveView!.Trust.Question.Text);
            Assert.NotEqual(workspace, window.ActiveView.Workspace);
            Assert.Null(window.ActiveView.Workspace.Repository);
            await TabAsync(window, Inside("libs/tools"));
            window.Shell.ActiveTab = window.Shell.Tabs[1];
            await IdleAsync(window, workspace);
            File.WriteAllText(Inside("libs/tools/a.txt"), "mine\n");
            workspace.Reload();
            await IdleAsync(window, workspace);
            Assert.Equal("1 behind the recorded commit · 1 changed", Rows(workspace)[2].State);

            var review = workspace.SubmoduleReview;
            await Press(window, workspace, Find(workspace, "Update submodule libs/tools"), () => review.IsVisible);
            Assert.Contains("1 changed file", review.Shown[0].Blocked);
            Assert.False(review.Accept.IsVisible);
            Both(window, "submodule-blocked");
            File.WriteAllText(Inside("libs/tools/a.txt"), "one\n");
            await Press(window, workspace, review.Again, () => review.Accept.IsVisible);
            Assert.True(review.Shown[0].IsChosen);
            Assert.Contains("Not needed", Facts(review.Shown[0]));
            await Press(window, workspace, review.Cancel, () => !review.IsVisible);
            Assert.True(Find(workspace, "Update submodule libs/tools").IsFocused);

            // The address in .gitmodules changed, which needs a yes of its own.
            Git(Main, "config", "--file", ".gitmodules", "submodule.libs/tools.url", "https://user:secret@example.invalid/tools.git");
            workspace.Reload();
            await IdleAsync(window, workspace);
            await Press(window, workspace, Find(workspace, "Update submodule libs/tools"), () => review.IsVisible);
            Assert.DoesNotContain("secret", Facts(review.Shown[0]));
            Assert.True(review.Confirm.IsVisible);
            Assert.False(review.Accept.IsEnabled);
            Both(window, "submodule-differs");
            review.Confirm.IsChecked = true;
            await Press(window, workspace, review.Accept, () => review.Title.Text == "Updated libs/tools");
            Assert.Equal(Git(At("tools"), "rev-parse", "HEAD"), Git(Inside("libs/tools"), "rev-parse", "HEAD"));
            Assert.Equal("At the recorded commit", Rows(workspace)[2].State);
        }
        finally { window.Close(); }
    }

    // Writes nothing, and goes on until it is stopped.
    private sealed class Slow : ISubmoduleUpdater
    {
        public List<string> Started { get; } = [];

        public async Task<UpdatedSubmodule> UpdateSubmoduleAsync(Repository trustedRoot, SubmodulePlan reviewed, SubmoduleAccess access, bool interactive,
            IProgress<string>? progress, CancellationToken token)
        {
            Started.Add(reviewed.Submodule.Path);
            progress?.Report("Receiving objects:  40% (4/10)");
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        }
    }

    [AvaloniaFact]
    public async Task OneOrAllCanBeStopped()
    {
        Prepare();
        var (window, workspace) = await OpenAsync();
        try
        {
            var slow = new Slow();
            workspace.SubmoduleUpdater = slow;
            var review = workspace.SubmoduleReview;
            async Task StartAsync()
            {
                await Press(window, workspace, workspace.Branches.SubmoduleList.Update, () => review.IsVisible);
                foreach (var item in review.Shown.Take(2)) item.IsChosen = true;
                var before = slow.Started.Count;
                review.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => slow.Started.Count > before && review.Shown[0].Outcome?.Contains("4 of 10") == true);
                window.UpdateLayout();
            }
            await StartAsync();
            Assert.True(review.StopOne.IsFocused);
            Assert.False(review.Cancel.IsVisible);
            Assert.Equal("Waiting", review.Shown[1].Outcome);
            Both(window, "submodule-running");
            review.StopOne.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => slow.Started.Count == 2);
            Assert.Equal("Canceled. Nothing was left behind.", review.Shown[0].Outcome);
            review.StopOne.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => review.Again.IsVisible && !workspace.IsBusy);
            Assert.Equal("Updated 0 of 2 submodules", review.Title.Text);
            await Press(window, workspace, review.Cancel, () => !review.IsVisible);

            await StartAsync();
            review.StopAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => review.Again.IsVisible && !workspace.IsBusy);
            Assert.Equal(["libs/seeds", "libs/soil", "libs/seeds"], slow.Started);
            Assert.Equal("Not started. It is as it was.", review.Shown[1].Outcome);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ACommitInItsTabShowsInTheRepositoryAroundIt()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows cannot start a script in the place of git.exe.");
        Prepare();
        Git(Main, "submodule", "--quiet", "update", "--init", "--", "libs/seeds");
        Git(Inside("libs/tools"), "config", "user.name", "Fixture");
        Git(Inside("libs/tools"), "config", "user.email", "test@example.invalid");
        var (log, script) = (At("started"), At("git-watched"));
        ShellScript.Write(script, $"printf '%s|%s\\n' \"$PWD\" \"$*\" >> '{log}'\nexec '{GitReader.Discover()}' \"$@\"");
        var window = new MainWindow(new GitReader(script)) { RemoteSync = new GitRemoteSync(script) };
        window.Show();
        try
        {
            var workspace = await TabAsync(window, Main);
            Assert.StartsWith("At another commit", Rows(workspace)[2].State);
            var tools = await TabAsync(window, Inside("libs/tools"));
            File.WriteAllText(Inside("libs/tools/b.txt"), "new\n");
            Git(Inside("libs/tools"), "add", "b.txt");
            tools.Reload();
            await IdleAsync(window, tools);
            window.Shell.ActiveTab = window.Shell.Tabs[1];
            await IdleAsync(window, workspace);
            workspace.Reload();
            await Until(() => !workspace.IsBusy && Rows(workspace)[2].State.EndsWith("1 changed"));
            // The watcher has said all it has to say.
            await Task.Delay(700, Token);
            await IdleAsync(window, workspace);

            window.Shell.ActiveTab = window.Shell.Tabs[2];
            await IdleAsync(window, tools);
            var before = Git(Inside("libs/tools"), "rev-parse", "HEAD");
            tools.Nav.SelectedIndex = 0;
            tools.LocalView.Model.Summary = "Add b";
            await Press(window, tools, tools.LocalView.CommitButton, () => Git(Inside("libs/tools"), "rev-parse", "HEAD") != before);
            await Task.Delay(700, Token);
            window.Shell.ActiveTab = window.Shell.Tabs[1];
            await Until(() => !workspace.IsBusy && !Rows(workspace)[2].State.Contains("changed"));
            Assert.Contains("ahead", Rows(workspace)[2].State);
            // None of it ran in the one that is not trusted.
            Assert.DoesNotContain(File.ReadAllLines(log), line => MacPaths.Short(line).StartsWith(Inside("libs/seeds") + "|", StringComparison.Ordinal));
        }
        finally { window.Close(); }
    }
}
