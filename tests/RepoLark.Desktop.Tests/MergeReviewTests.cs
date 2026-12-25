using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.Desktop.Tests;

// Merging, resolving and aborting in the window with Git itself, in a repository made for the test.
public sealed class MergeReviewTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-merge-ui-");

    public MergeReviewTests()
    {
        Git("init", "--quiet", "--initial-branch=main", "--template=");
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks") })
            Git("config", key, value);
        Commit("Create Orchard workspace", ("src/Sidebar.cs", "a\nb\nc\n"), ("docs/old.md", "old\n"));
        Git("switch", "--quiet", "-c", "feat_login");
        Commit("Add the sign-in form", ("src/auth/LoginForm.cs", "form\n"));
        Commit("Widen the sidebar", ("src/Sidebar.cs", "a\ntheirs\nc\n"), ("docs/old.md", null));
        Git("switch", "--quiet", "main");
    }

    public void Dispose()
    {
        // Git objects can be read-only on Windows.
        foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _root.Delete(recursive: true);
    }

    private string At(string path) => Path.Combine(_root.FullName, path);

    private string Git(params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = _root.FullName, RedirectStandardOutput = true };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = At("empty.gitconfig");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output.Trim();
    }

    private void Commit(string message, params (string Path, string? Text)[] files)
    {
        foreach (var (path, text) in files)
        {
            if (text == null) File.Delete(At(path));
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
                File.WriteAllText(At(path), text);
            }
            Git("add", "--all", "--", path);
        }
        Git("commit", "--quiet", "-m", message);
    }

    // The sidebar conflicts, and main changed the file that the other branch deleted.
    private void Conflict() => Commit("Narrow the sidebar", ("src/Sidebar.cs", "a\nmine\nc\n"), ("docs/old.md", "old\nmine\n"));

    private async Task<(MainWindow Window, WorkspaceView Workspace)> OpenAsync(ThemePreference theme = ThemePreference.Light, double height = 860)
    {
        var window = new MainWindow(new GitReader(GitReader.Discover()!), settings: new SettingsStore { State = new() { Theme = theme } }) { Height = height };
        window.Show();
        await window.OpenAsync(new(_root.FullName));
        var workspace = window.ActiveView!.Workspace;
        workspace.Writer = new GitWriter(GitReader.Discover()!);
        workspace.Nav.SelectedIndex = 2;
        await Until(() => !workspace.IsBusy);
        // Turns the buttons on, as the writer came after the first read.
        workspace.Reload();
        await Until(() => !workspace.IsBusy);
        window.UpdateLayout();
        return (window, workspace);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 1000 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(done());
    }

    private static async Task Press(MainWindow window, Button button, Func<bool> done)
    {
        await Until(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => done() && !window.ActiveView!.Workspace.IsBusy);
        window.UpdateLayout();
    }

    private static MenuItem[] Menu(WorkspaceView workspace, string row)
    {
        workspace.Branches.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == $"More actions for {row}")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return workspace.Branches.RowMenu!.Items.Cast<MenuItem>().ToArray();
    }

    private static async Task ReviewAsync(MainWindow window, WorkspaceView workspace, string row = "feat_login")
    {
        Menu(workspace, row).Single(item => ((string)item.Header!).StartsWith("Merge into", StringComparison.Ordinal))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        workspace.Branches.RowMenu!.Hide();
        await Until(() => workspace.MergeReview.IsVisible);
        window.UpdateLayout();
    }

    private static string[] Facts(WorkspaceView workspace) =>
        workspace.MergeReview.Facts.Items.Cast<RefFact>().Select(fact => fact.Automation).ToArray();

    private static Button RowButton(ConflictView view, string content) => view.Files.GetVisualDescendants()
        .OfType<Button>().Single(button => Equals(button.Content, content) && button.IsEffectivelyVisible);

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ConflictsAreForetoldThenResolvedElsewhereAndFinishedAfterARestart(ThemePreference theme)
    {
        Conflict();
        var (ours, theirs, parted) = (Git("rev-parse", "main"), Git("rev-parse", "feat_login"), Git("rev-parse", "main~1"));
        var (window, workspace) = await OpenAsync(theme);
        try
        {
            Assert.Equal(["Rename…", "New tag…", "Delete…"], Menu(workspace, "main").Select(item => item.Header));
            workspace.Branches.RowMenu!.Hide();
            Assert.Equal("Merge into main…", Menu(workspace, "feat_login")[0].Header);
            workspace.Branches.RowMenu!.Hide();

            await ReviewAsync(window, workspace);
            var review = workspace.MergeReview;
            Assert.Equal("Merge feat_login into main?", review.Title.Text);
            Assert.StartsWith("This makes a merge commit on main with the two parents below.", review.Body.Text);
            Assert.Equal([$"First parent: {ours} · Narrow the sidebar", $"Second parent: {theirs} · Widen the sidebar",
                $"Merge base: {parted} · Create Orchard workspace",
                "Conflicts: Expected in 2 files. The merge stops there for you to resolve or abort."], Facts(workspace));
            Assert.Equal(["docs/old.md, conflict", "src/Sidebar.cs, conflict", "src/auth/LoginForm.cs, Added"],
                review.Compare.Files.Items.Cast<ComparedFile>().Select(file => file.Automation));
            Assert.Equal(2, review.Compare.Theirs.ItemCount);
            Assert.Equal("3 files change", review.Compare.FilesTitle.Text);
            Assert.True(review.Cancel.IsFocused);
            WindowTests.Capture(window, $"{theme}-merge-review");

            await Press(window, review.Merge, () => workspace.LocalView.Conflicts.IsEffectivelyVisible);
            Assert.False(review.IsVisible);
            var view = workspace.LocalView.Conflicts;
            Assert.Equal("Merging feat_login: 2 of 2 files left to resolve", view.Title.Text);
            Assert.False(view.Finish.IsEffectivelyEnabled);
            Assert.Equal("docs/old.md", view.Selected);
            Assert.Contains(view.Files.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible
                && text.Text == "Keep mine keeps the file. Take feat_login removes it.");
            // Two underscores in a button show as one.
            Assert.Contains(view.Files.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Take feat__login"));
            Assert.NotNull(RowButton(view, "Keep file as it is"));
            await Until(() => !workspace.IsBusy);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-merge-deleted");

            // The user lets the file go in another program. Only staging it says so to Git.
            File.Delete(At("docs/old.md"));
            workspace.Changed(["docs/old.md"]);
            await Until(() => !workspace.IsBusy && view.State!.Files[0].Missing);
            window.UpdateLayout();
            await Press(window, RowButton(view, "Accept deletion"), () => view.State!.Unresolved == 1);
            Assert.Equal("src/Sidebar.cs", view.Selected);

            // Markers are asked about, and turning that down stages nothing.
            await Press(window, RowButton(view, "Mark resolved"), () => workspace.Bar.IsVisible);
            Assert.Equal("src/Sidebar.cs still has conflict markers. Stage it with them in it?", workspace.BarText.Text);
            WindowTests.Capture(window, $"{theme}-merge-markers");
            await Press(window, workspace.BarKeep, () => !workspace.Bar.IsVisible);
            Assert.Equal(1, view.State!.Unresolved);
            File.WriteAllText(At("src/Sidebar.cs"), "a\nboth\nc\n");
        }
        finally
        {
            window.Close();
        }

        (window, workspace) = await OpenAsync(theme);
        try
        {
            var view = workspace.LocalView.Conflicts;
            Assert.True(view.IsVisible);
            Assert.Equal("Merging feat_login: 1 of 2 files left to resolve", view.Title.Text);
            workspace.Nav.SelectedIndex = 0;
            await Until(() => !workspace.IsBusy);
            window.UpdateLayout();
            await Press(window, RowButton(view, "Mark resolved"), () => view.State is { Unresolved: 0 });
            await Press(window, view.Finish, () => !view.IsVisible);
            Assert.Equal($"{ours} {theirs}", Git("log", "-1", "--format=%P"));
            Assert.Equal("Merge branch 'feat_login' into main", Git("log", "-1", "--format=%s"));
            Assert.Equal("a\nboth\nc", Git("show", "HEAD:src/Sidebar.cs"));
            Assert.Equal("src/Sidebar.cs\nsrc/auth/LoginForm.cs", Git("ls-tree", "-r", "--name-only", "HEAD"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFastForwardIsNamedAsOneAndCanBeUndone()
    {
        var (ours, theirs) = (Git("rev-parse", "main"), Git("rev-parse", "feat_login"));
        var (window, workspace) = await OpenAsync();
        try
        {
            await ReviewAsync(window, workspace);
            var review = workspace.MergeReview;
            Assert.StartsWith("This is a fast-forward: main has no commits of its own", review.Body.Text);
            Assert.Equal([$"Now: {ours} · Create Orchard workspace", $"Moves to: {theirs} · Widen the sidebar",
                "Merge base: The last commit of main"], Facts(workspace));
            Assert.Equal("Fast-forward", review.Merge.Content);

            // Local work blocks it, and it is ready again once that is gone.
            File.WriteAllText(At("docs/old.md"), "edited\n");
            workspace.Changed(["docs/old.md"]);
            await Until(() => review.Blocked.IsVisible && !workspace.IsBusy);
            Assert.StartsWith("You have uncommitted changes in docs/old.md.", review.Blocked.Text);
            Assert.False(review.Merge.IsVisible);
            Git("restore", "docs/old.md");
            workspace.Changed(["docs/old.md"]);
            await Until(() => review.Merge.IsEffectivelyVisible && !workspace.IsBusy);

            await Press(window, review.Merge, () => workspace.Bar.IsVisible);
            Assert.Equal("Moved main forward to feat_login, 2 commits.", workspace.BarText.Text);
            Assert.Equal(theirs, Git("rev-parse", "HEAD"));
            await Press(window, workspace.BarAction, () => workspace.BarText.Text!.StartsWith("Merge undone.", StringComparison.Ordinal));
            Assert.Equal(ours, Git("rev-parse", "HEAD"));

            await ReviewAsync(window, workspace);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.False(review.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ABranchThatMovesOrAFileInTheWayBlocksTheMergeUntilItIsReviewedAgain(ThemePreference theme)
    {
        Commit("Mine", ("mine.txt", "mine\n"));
        Directory.CreateDirectory(At("src/auth"));
        File.WriteAllText(At("src/auth/LoginForm.cs"), "precious\n");
        var (window, workspace) = await OpenAsync(theme, height: 640);
        try
        {
            await ReviewAsync(window, workspace);
            var review = workspace.MergeReview;
            Assert.Equal("The merge would write over src/auth/LoginForm.cs, which Git does not track. Move it first.", review.Blocked.Text);
            WindowTests.Capture(window, $"{theme}-merge-blocked");
            File.Delete(At("src/auth/LoginForm.cs"));
            await Press(window, review.Again, () => review.Merge.IsEffectivelyVisible);
            Assert.Contains("Conflicts: None expected", Facts(workspace));

            // Another question takes the place of this one.
            workspace.AskForName("feat_login", null);
            Assert.False(review.IsVisible);
            await ReviewAsync(window, workspace);
            Assert.False(workspace.RefForm.IsVisible);

            Git("branch", "--force", "feat_login", "feat_login~1");
            workspace.Reload();
            await Until(() => review.Again.IsEffectivelyVisible && !workspace.IsBusy);
            Assert.Equal("feat_login has moved since. Review it again before merging.", review.Blocked.Text);
            await Press(window, review.Again, () => review.Merge.IsEffectivelyVisible);
            await Press(window, review.Merge, () => workspace.Bar.IsVisible);
            Assert.Equal("Merged feat_login into main.", workspace.BarText.Text);
            Assert.Equal(Git("rev-parse", "feat_login"), Git("rev-parse", "HEAD^2"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ARefusingHookLeavesAMergeThatSaysSo(ThemePreference theme)
    {
        Commit("Mine", ("mine.txt", "mine\n"));
        var ours = Git("rev-parse", "HEAD");
        Directory.CreateDirectory(At(".git/hooks"));
        File.WriteAllText(At(".git/hooks/commit-msg"), "#!/bin/sh\necho 'Merges need a ticket' >&2\nexit 1\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(At(".git/hooks/commit-msg"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var (window, workspace) = await OpenAsync(theme);
        try
        {
            await ReviewAsync(window, workspace);
            var view = workspace.LocalView.Conflicts;
            await Press(window, workspace.MergeReview.Merge, () => view.IsEffectivelyVisible && view.Problem.IsVisible);
            Assert.Equal("Merging feat_login: ready to finish", view.Title.Text);
            Assert.StartsWith("The merge is not finished", view.Problem.Text);
            Assert.Contains("Merges need a ticket", view.Problem.Detail);
            Assert.True(view.Finish.IsEffectivelyEnabled);
            Assert.False(workspace.Bar.IsVisible);
            WindowTests.Capture(window, $"{theme}-merge-hook");

            // Something staged by itself would go with it.
            File.WriteAllText(At("fresh.txt"), "my work\n");
            Git("add", "fresh.txt");
            await Press(window, view.Abort, () => view.Problem.Text?.StartsWith("Aborting would lose what was staged separately in ", StringComparison.Ordinal) == true);
            Assert.Equal("my work\n", File.ReadAllText(At("fresh.txt")));
            Git("rm", "--quiet", "--cached", "fresh.txt");
            workspace.Reload();
            await Until(() => !workspace.IsBusy);
            await Press(window, view.Abort, () => !view.IsVisible);
            Assert.Equal(ours, Git("rev-parse", "HEAD"));
            Assert.Equal("?? fresh.txt", Git("status", "--porcelain"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AbortNamesWhatIsLostAndAsksAgainWhenThatChanged()
    {
        Conflict();
        var (window, workspace) = await OpenAsync();
        try
        {
            await ReviewAsync(window, workspace);
            var view = workspace.LocalView.Conflicts;
            await Press(window, workspace.MergeReview.Merge, () => view.IsEffectivelyVisible);
            await Press(window, RowButton(view, "Keep file as it is"), () => view.State!.Unresolved == 1);
            await Press(window, view.Abort, () => workspace.Bar.IsVisible);
            Assert.Equal("Abort? This loses what you resolved in docs/old.md.", workspace.BarText.Text);
            File.WriteAllText(At("src/Sidebar.cs"), "half done\n");
            await Press(window, workspace.BarAction, () => view.Problem.IsVisible);
            Assert.StartsWith("Your files changed since you selected Abort.", view.Problem.Text);
            Assert.Equal("half done\n", File.ReadAllText(At("src/Sidebar.cs")));
            await Press(window, view.Abort, () => workspace.Bar.IsVisible);
            Assert.Equal("Abort? This loses what you resolved in docs/old.md and your edits in src/Sidebar.cs.", workspace.BarText.Text);
            await Press(window, workspace.BarAction, () => !view.IsVisible);
            Assert.Equal("", Git("status", "--porcelain"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ADetachedHeadSaysWhyNothingCanBeMerged()
    {
        Git("switch", "--quiet", "--detach");
        var (window, workspace) = await OpenAsync();
        try
        {
            Menu(workspace, "feat_login")[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            workspace.Branches.RowMenu!.Hide();
            await Until(() => workspace.Branches.Problem.IsVisible);
            Assert.Equal("Cannot merge feat_login. No branch is checked out. Switch to the branch to merge into first.", workspace.Branches.Problem.Text);
            Assert.False(workspace.MergeReview.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheComparisonWithTheUpstreamLeadsToTheSameReview()
    {
        Conflict();
        Git("remote", "add", "origin", At("nowhere"));
        Git("update-ref", "refs/remotes/origin/main", "feat_login");
        Git("branch", "--quiet", "--set-upstream-to=origin/main", "main");
        var (window, workspace) = await OpenAsync();
        try
        {
            workspace.Sync = () => new GitRemoteSync(GitReader.Discover()!);
            await Press(window, workspace.CompareButton, () => workspace.PullReview.IsVisible);
            Assert.Equal("Merge into main…", workspace.PullReview.MergeOnly.Content);
            await Press(window, workspace.PullReview.MergeOnly, () => workspace.MergeReview.IsVisible);
            Assert.False(workspace.PullReview.IsVisible);
            Assert.Equal("Merge origin/main into main?", workspace.MergeReview.Title.Text);
        }
        finally
        {
            window.Close();
        }
    }
}
