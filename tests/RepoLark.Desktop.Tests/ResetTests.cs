using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.Desktop.Tests;

// Resetting in the window with Git itself, in a repository made for the test.
public sealed class ResetTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-reset-ui-");

    public ResetTests()
    {
        Git("init", "--quiet", "--initial-branch=main_line", "--template=");
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks") })
            Git("config", key, value);
        Write("src/Sidebar.cs", "a\n");
        Write("README.md", "Orchard\n");
        Commit("Create Orchard workspace");
        Write("src/Sidebar.cs", "a\nb\n");
        Commit("Widen the sidebar");
        Write("src/Tree.cs", "tree\n");
        Commit("Show files as a tree");
    }

    public void Dispose()
    {
        // Git objects can be read-only on Windows.
        foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _root.Delete(recursive: true);
    }

    private string At(string path) => Path.Combine(_root.FullName, path);

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
        File.WriteAllText(At(path), text);
    }

    private void Commit(string message)
    {
        Git("add", "--all");
        Git("commit", "--quiet", "-m", message);
    }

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
        return output.TrimEnd();
    }

    private string Head => Git("rev-parse", "HEAD");
    private string Kept => Git("for-each-ref", "--format=%(objectname)", "refs/repolark");

    private async Task<(MainWindow Window, WorkspaceView Workspace)> OpenAsync(ThemePreference theme = ThemePreference.Light, double height = 860)
    {
        var window = new MainWindow(new GitReader(GitReader.Discover()!), settings: new SettingsStore { State = new() { Theme = theme } }) { Height = height };
        window.Show();
        await window.OpenAsync(new(_root.FullName));
        var workspace = window.ActiveView!.Workspace;
        workspace.Writer = new GitWriter(GitReader.Discover()!);
        await Until(() => !workspace.IsBusy);
        // Turns the buttons on, as the writer came after the first read.
        await RefreshAsync(window, workspace);
        return (window, workspace);
    }

    private static async Task RefreshAsync(MainWindow window, WorkspaceView workspace)
    {
        workspace.Reload();
        await Until(() => !workspace.IsBusy);
        window.UpdateLayout();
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

    // Opens the commit in History, and the review from there.
    private async Task ReviewAsync(MainWindow window, WorkspaceView workspace, string revision)
    {
        var id = Git("rev-parse", revision);
        workspace.Nav.SelectedIndex = 1;
        var history = workspace.HistoryView;
        await Until(() => !workspace.IsBusy && history.History.Items.OfType<HistoryRow>().Any(row => row.Commit.Id == id));
        history.History.SelectedItem = history.History.Items.OfType<HistoryRow>().First(row => row.Commit.Id == id);
        await Until(() => !workspace.IsBusy && history.Details.IsVisible && history.Details.DataContext is Commit commit && commit.Id == id);
        await Press(window, history.Details.ResetButton, () => workspace.ResetReview.IsVisible);
    }

    private static string[] Lines(ItemsControl facts) => facts.Items.Cast<RefFact>().Select(fact => fact.Automation).ToArray();

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task EachWayIsExplainedAndTheChosenOneIsDoneAndUndone(ThemePreference theme)
    {
        var (old, target) = (Head, Git("rev-parse", "HEAD~2"));
        var (window, workspace) = await OpenAsync(theme);
        try
        {
            await ReviewAsync(window, workspace, "HEAD~2");
            var button = workspace.HistoryView.Details.ResetButton;
            Assert.Equal("Reset main_line to this commit…", ((TextBlock)button.Content!).Text);
            var review = workspace.ResetReview;
            Assert.Equal($"Reset main_line to {target[..8]}?", review.Title.Text);
            Assert.Equal([$"Now at: {old} · Show files as a tree", $"Reset to: {target} · Create Orchard workspace",
                "Leaving: 2 commits that only main_line has", "On a remote: None of those that leave, as of the last fetch"], Lines(review.Facts));
            Assert.Equal(["Show files as a tree", "Widen the sidebar"], review.Commits.Ours.Items.Cast<ComparedCommit>().Select(row => row.Commit.Subject));
            Assert.Equal((ResetMode.Soft, true), (review.Mode, review.Cancel.IsFocused));
            Assert.Equal([$"Branch: main_line moves to {target[..8]}. No other branch or tag moves.",
                $"Staged: What is staged stays as it is. Compared with {target[..8]}, that is 2 files, ready to commit.", "Your files: No file changes."],
                Lines(review.Effects));
            Assert.False(review.Shared.IsVisible || review.Losses.IsVisible);
            WindowTests.Capture(window, $"{theme}-reset-soft");
            review.Mixed.IsChecked = true;
            Assert.Equal(["Staged: Nothing is staged, as now.", "Your files: No file changes. 2 files are then listed as changed or new, and not staged."],
                Lines(review.Effects)[1..]);
            review.Hard.IsChecked = true;
            Assert.Equal("Your files: 2 files are changed, added or deleted. Untracked files stay.", Lines(review.Effects)[2]);
            Assert.Equal(["src/Sidebar.cs, Modified", "src/Tree.cs, Deleted"], review.Files.Files.Items.Cast<ComparedFile>().Select(file => file.Automation));
            Assert.True(review.Reset.IsEnabled);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-reset-hard");
            Assert.Equal(old, Head);

            await Press(window, review.Reset, () => workspace.Bar.IsVisible);
            Assert.False(review.IsVisible);
            Assert.Equal((target, old, ""), (Head, Kept, Git("status", "--porcelain")));
            Assert.Equal($"Reset main_line to {target[..8]}. {old[..8]} is under Recover lost commits, Kept by RepoLark.", workspace.BarText.Text);
            await Press(window, workspace.BarAction, () => workspace.BarText.Text!.StartsWith("Reset undone.", StringComparison.Ordinal));
            Assert.Equal((old, ""), (Head, Git("status", "--porcelain")));
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light, 860)]
    [InlineData(ThemePreference.Dark, 860)]
    [InlineData(ThemePreference.Light, 480)]
    public async Task ChangesThatWouldBeLostAreNamedAndConfirmedApart(ThemePreference theme, double height)
    {
        Git("update-ref", "refs/remotes/origin/main_line", "HEAD~1");
        Write("README.md", "staged\n");
        Git("add", "README.md");
        Write("src/Sidebar.cs", "edited\n");
        Write("notes.txt", "mine\n");
        var old = Head;
        var (window, workspace) = await OpenAsync(theme, height);
        try
        {
            if (height < 860) window.Width = window.MinWidth;
            await ReviewAsync(window, workspace, "HEAD~2");
            var review = workspace.ResetReview;
            Assert.Contains("On a remote: 1 of those that leave, as of the last fetch", Lines(review.Facts));
            Assert.StartsWith("A remote has commits that would leave.", review.SharedText.Text);
            Assert.False(review.Losses.IsVisible);
            review.Hard.IsChecked = true;
            Assert.Equal(["Staged: README.md", "Not staged: src/Sidebar.cs"], review.LossList.Items.Cast<string>());
            Assert.Contains("Recover cannot bring them back", review.LossText.Text);
            Assert.False(review.Reset.IsEnabled);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-reset-loss-{height}");
            var end = review.Buttons.TranslatePoint(new(0, review.Buttons.Bounds.Height), window)!.Value.Y;
            Assert.True(end <= window.StatusBar.TranslatePoint(default, window)!.Value.Y, $"The buttons end at {end}");
            review.Confirm.IsChecked = true;
            Assert.True(review.Reset.IsEnabled);
            // Another way and back asks again.
            review.Mixed.IsChecked = true;
            Assert.True(review.Reset.IsEnabled && !review.Losses.IsVisible);
            review.Hard.IsChecked = true;
            Assert.False(review.Reset.IsEnabled);
            review.Confirm.IsChecked = true;
            await Press(window, review.Reset, () => workspace.Bar.IsVisible);
            Assert.Equal((old, "?? notes.txt"), (Kept, Git("status", "--porcelain")));
            // Going back would not bring the changes back, so it is not offered.
            Assert.False(workspace.BarAction.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task AFileInTheWayBlocksOnlyTheHardReset(ThemePreference theme)
    {
        Git("rm", "--quiet", "src/Tree.cs");
        Commit("Drop the tree");
        Write("src/Tree.cs", "mine\n");
        var (window, workspace) = await OpenAsync(theme);
        try
        {
            await ReviewAsync(window, workspace, "HEAD~1");
            var review = workspace.ResetReview;
            Assert.True(review.Reset.IsVisible);
            review.Hard.IsChecked = true;
            Assert.False(review.Reset.IsVisible || review.Confirm.IsVisible);
            Assert.Equal(["src/Tree.cs"], review.LossList.Items.Cast<string>());
            Assert.Contains("src/Tree.cs", review.Blocked.Text);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-reset-in-the-way");
            // Once it is moved, looking again starts with the way that keeps the files.
            File.Delete(At("src/Tree.cs"));
            await Press(window, review.Again, () => review.Mode == ResetMode.Soft);
            review.Hard.IsChecked = true;
            Assert.True(review.Reset.IsEffectivelyEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ACommitInRecoverCanBeResetToAndEscapeCloses()
    {
        var lost = Head;
        Git("reset", "--quiet", "--hard", "HEAD~1");
        Git("switch", "--quiet", "--detach");
        var (window, workspace) = await OpenAsync();
        try
        {
            await workspace.OpenRecoverAsync();
            var recover = workspace.HistoryView.Recover;
            await Until(() => recover.Entries.Items.Count > 1);
            recover.Entries.SelectedItem = recover.Entries.Items.Cast<RecoverRow>().First(row => row.Id == lost);
            await Until(() => !workspace.IsBusy && workspace.HistoryView.Details.IsVisible);
            Assert.False(workspace.HistoryView.Details.ResetButton.IsVisible);
            Assert.Equal("Reset HEAD to this commit…", ((TextBlock)recover.ResetHere.Content!).Text);
            var review = workspace.ResetReview;
            await Press(window, recover.ResetHere, () => review.IsVisible);
            Assert.Contains("Coming in: 1 commit that HEAD does not have", Lines(review.Facts));
            Assert.StartsWith("HEAD is detached", review.Body.Text);
            WindowTests.Capture(window, "reset-recover");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(review.IsVisible);
            Assert.True(recover.ResetHere.IsFocused);
            await Press(window, recover.ResetHere, () => review.IsVisible);
            review.Hard.IsChecked = true;
            await Press(window, review.Reset, () => workspace.Bar.IsVisible);
            Assert.Equal((lost, ""), (Head, Git("status", "--porcelain")));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task WhatChangesDuringTheReviewIsReviewedAgain()
    {
        var old = Head;
        var (window, workspace) = await OpenAsync();
        try
        {
            await ReviewAsync(window, workspace, "HEAD~1");
            var review = workspace.ResetReview;
            Write("README.md", "edited\n");
            await RefreshAsync(window, workspace);
            Assert.StartsWith("Your files or what is staged changed.", review.Blocked.Text);
            Assert.False(review.Reset.IsVisible);
            await Press(window, review.Again, () => review.Reset.IsVisible);

            // The same status, but other content than was reviewed.
            review.Hard.IsChecked = true;
            review.Confirm.IsChecked = true;
            Write("README.md", "again!\n");
            await Press(window, review.Reset, () => review.Problem.IsVisible);
            Assert.Equal("Your files changed since you reviewed the reset. Review it again.", review.Problem.Text);
            Assert.True(review.Again.IsVisible);
            Assert.Equal((old, "", "again!\n"), (Head, Kept, File.ReadAllText(At("README.md"))));

            // Another commit makes it another question.
            Commit("Edit the readme");
            await RefreshAsync(window, workspace);
            Assert.False(review.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ALockedBranchSaysThatNothingChanged()
    {
        var old = Head;
        var (window, workspace) = await OpenAsync();
        try
        {
            await ReviewAsync(window, workspace, "HEAD~1");
            Write(".git/refs/heads/main_line.lock", "");
            var review = workspace.ResetReview;
            review.Hard.IsChecked = true;
            await Press(window, review.Reset, () => review.Problem.IsVisible);
            Assert.Equal("Git could not reset. Nothing was changed.", review.Problem.Text);
            Assert.Contains("main_line.lock", review.Problem.Detail);
            Assert.Equal((old, "", ""), (Head, Kept, Git("status", "--porcelain")));
        }
        finally { window.Close(); }
    }

    // A resetter that answers as it is told, and otherwise as Git does.
    private sealed class Told(Exception failure) : IResetter
    {
        private readonly GitWriter _git = new(GitReader.Discover()!);
        public Task<ResetPreview> PreviewResetAsync(Repository trustedRoot, string target, CancellationToken token) =>
            _git.PreviewResetAsync(trustedRoot, target, token);
        public Task<ResetResult> ResetAsync(Repository trustedRoot, ResetRequest request, CancellationToken token) => throw failure;
        public Task UndoResetAsync(Repository trustedRoot, ResetUndo undo, CancellationToken token) => throw failure;
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task APartlyDoneResetSaysWhereTheBranchIsAndWhatIsKept(bool? moved)
    {
        var old = Head;
        var (window, workspace) = await OpenAsync();
        try
        {
            workspace.BranchResetter = new Told(new ResetUnknownException(new("refs/repolark/recovery/x", old, RecoveryKind.Reset, null), moved, "disk full"));
            await ReviewAsync(window, workspace, "HEAD~1");
            await Press(window, workspace.ResetReview.Reset, () => workspace.Problem.IsVisible);
            Assert.False(workspace.ResetReview.IsVisible);
            Assert.StartsWith(moved switch
            {
                true => "main_line is at ",
                false => $"The reset stopped part way. main_line is still at {old[..8]}",
                _ => "Whether main_line was reset is not known."
            }, workspace.Problem.Text);
            Assert.Contains($"{old[..8]} is kept", workspace.Problem.Text);
            Assert.Equal("disk full", workspace.Problem.Detail);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CancelingSaysThatNothingChanged()
    {
        var (window, workspace) = await OpenAsync();
        try
        {
            workspace.BranchResetter = new Told(new OperationCanceledException());
            await ReviewAsync(window, workspace, "HEAD~1");
            workspace.ResetReview.Reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => !workspace.IsBusy && workspace.Message == "Reset canceled. Nothing was changed.");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task OnlyOneQuestionIsOpenAtATime()
    {
        Write("README.md", "edited\n");
        var (window, workspace) = await OpenAsync();
        try
        {
            await ReviewAsync(window, workspace, "HEAD~1");
            await workspace.ReviewStashAsync(null);
            Assert.True(workspace.StashForm.IsVisible && !workspace.ResetReview.IsVisible);
            await ReviewAsync(window, workspace, "HEAD~1");
            Assert.True(workspace.ResetReview.IsVisible && !workspace.StashForm.IsVisible);
            // A comparison is of two commits, so neither is reset to.
            await Press(window, workspace.ResetReview.Cancel, () => !workspace.ResetReview.IsVisible);
            workspace.HistoryView.Details.Show(new(Head, [], "", "", "Now"), [], new(Git("rev-parse", "HEAD~1"), [], "", "", "Before"), []);
            workspace.HistoryView.Details.SetTargets([], canWrite: true, "main_line");
            Assert.False(workspace.HistoryView.Details.ResetButton.IsVisible);
        }
        finally { window.Close(); }
    }
}
