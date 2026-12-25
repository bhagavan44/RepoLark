using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.Desktop.Tests;

// Branches and tags changed in the window with Git itself, on a clone made for the test.
public sealed class RefGitTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-refs-");

    public void Dispose()
    {
        // Git objects can be read-only on Windows.
        foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _root.Delete(recursive: true);
    }

    private string Local => Path.Combine(_root.FullName, "local");
    private string Remote => Path.Combine(_root.FullName, "remote");

    private string Git(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_root.FullName, "empty.gitconfig");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output.Trim();
    }

    private async Task<(MainWindow Window, WorkspaceView Workspace)> OpenAsync(int view)
    {
        var window = new MainWindow(new GitReader(GitReader.Discover()!));
        window.Show();
        await window.OpenAsync(new(Local));
        var workspace = window.ActiveView!.Workspace;
        workspace.Writer = new GitWriter(GitReader.Discover()!);
        workspace.Nav.SelectedIndex = view;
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

    private static async Task Press(MainWindow window, WorkspaceView workspace, Button button, Func<bool> done)
    {
        // It is off while the repository is read.
        await Until(() => !workspace.IsBusy && button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => done() && !workspace.IsBusy);
        window.UpdateLayout();
    }

    private static async Task Choose(MainWindow window, WorkspaceView workspace, string row, string item, Func<bool> done)
    {
        workspace.Branches.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == $"More actions for {row}")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var menu = workspace.Branches.RowMenu!;
        menu.Items.Cast<MenuItem>().Single(i => (string)i.Header! == item).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
        await Until(() => done() && !workspace.IsBusy);
        window.UpdateLayout();
    }

    [AvaloniaFact]
    public async Task TheGraphTheTreeAndQuickJumpShowEachChangeAndSoDoesARestart()
    {
        var remote = Directory.CreateDirectory(Remote).FullName;
        Git(remote, "init", "--quiet", "--initial-branch=main", "--template=");
        Git(remote, "-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", "commit", "--quiet", "--allow-empty", "-m", "First");
        Git(_root.FullName, "clone", "--quiet", remote, Local);
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"), ("tag.gpgSign", "false") })
            Git(Local, "config", key, value);
        Git(Local, "branch", "done");
        var there = Git(remote, "for-each-ref");

        var (window, workspace) = await OpenAsync(1);
        string[] Labels() => ((HistoryRow)workspace.HistoryView.History.Items[0]!).Refs.Select(chip => chip.Description).ToArray();
        bool Jumps(string name) => new QuickJumpViewModel([], "local", workspace.Refs) { Query = name }.Results.Any(r => r.Branch == name);
        try
        {
            Assert.Contains("Branch done", Labels());
            workspace.HistoryView.History.SelectedIndex = 0;
            await Until(() => !workspace.IsBusy && workspace.HistoryView.Details.IsVisible);
            await Press(window, workspace, workspace.HistoryView.Details.TagButton, () => workspace.RefForm.IsVisible);
            workspace.RefForm.NameBox.Text = "v1.0";
            workspace.RefForm.MessageBox.Text = "One";
            await Press(window, workspace, workspace.RefForm.Accept, () => !workspace.RefForm.IsVisible);
            Assert.Contains("Tag v1.0", Labels());

            workspace.AskForName("done", null);
            workspace.RefForm.NameBox.Text = "finished";
            await Press(window, workspace, workspace.RefForm.Accept, () => !workspace.RefForm.IsVisible);
            Assert.Contains("Branch finished", Labels());
            Assert.DoesNotContain("Branch done", Labels());
            Assert.True(Jumps("finished"));
            Assert.False(Jumps("done"));
        }
        finally
        {
            window.Close();
        }

        (window, workspace) = await OpenAsync(1);
        try
        {
            Assert.Contains("Tag v1.0", Labels());
            Assert.Contains("Branch finished", Labels());
            Assert.Equal("tag", Git(Local, "cat-file", "-t", "refs/tags/v1.0"));

            workspace.Nav.SelectedIndex = 2;
            await Until(() => !workspace.IsBusy);
            window.UpdateLayout();
            var review = workspace.RefReview;
            await Choose(window, workspace, "v1.0", "Delete tag…", () => review.IsVisible);
            Assert.Contains(review.Facts.Items.Cast<RefFact>(), fact => fact.Label == "Points at" && fact.Value.EndsWith("First", StringComparison.Ordinal));
            await Press(window, workspace, review.Delete, () => !review.IsVisible);
            await Choose(window, workspace, "finished", "Delete…", () => review.IsVisible);
            Assert.Null(review.Blocked.Text);
            await Press(window, workspace, review.Delete, () => !review.IsVisible);
            Assert.Equal("refs/heads/main", Git(Local, "for-each-ref", "--format=%(refname)", "refs/heads", "refs/tags"));
            Assert.False(Jumps("finished"));
            Assert.Empty(workspace.Refs!.Tags);
            workspace.Nav.SelectedIndex = 1;
            await Until(() => !workspace.IsBusy);
            Assert.DoesNotContain("Tag v1.0", Labels());
            Assert.DoesNotContain("Branch finished", Labels());
        }
        finally
        {
            window.Close();
        }
        Assert.Equal(there, Git(remote, "for-each-ref"));
    }
}
