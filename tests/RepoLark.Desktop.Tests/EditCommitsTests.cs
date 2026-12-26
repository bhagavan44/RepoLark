using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.Desktop.Tests;

// Editing commits in the window with Git itself, in a repository made for the test.
public sealed class EditCommitsTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-edit-ui-");

    public EditCommitsTests()
    {
        Git("init", "--quiet", "--initial-branch=main_line", "--template=");
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks") })
            Git("config", key, value);
        Write("README.md", "Orchard\n");
        Commit("Create Orchard workspace");
        Write("src/Sidebar.cs", "a\n");
        Commit("Add the sidebar");
        Write("src/Tree.cs", "tree\n");
        Commit("Show files as a tree");
        Write("src/Sidebar.cs", "b\n");
        Commit("Widen the sidebar");
        Write("src/Menu.cs", "menu\n");
        Commit("Add a menu");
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

    private string Subjects => string.Join('|', Git("log", "--reverse", "--format=%s").Split('\n'));
    private string Tree => Git("rev-parse", "HEAD^{tree}");

    // Refs, index, status and what the files hold.
    private string Snapshot => string.Join('\n', Git("for-each-ref"), Git("rev-parse", "--symbolic-full-name", "HEAD"), Head, Git("ls-files", "--stage"),
        Git("status", "--porcelain", "--untracked-files=all"), string.Join('\n', _root.EnumerateFiles("*", SearchOption.AllDirectories)
            .Where(file => !file.FullName.StartsWith(At(".git") + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .OrderBy(file => file.FullName, StringComparer.Ordinal).Select(file => $"{file.FullName} {File.ReadAllText(file.FullName)}")));

    private async Task SelectAsync(MainWindow window, WorkspaceView workspace, string revision)
    {
        var id = Git("rev-parse", revision);
        workspace.Nav.SelectedIndex = 1;
        var history = workspace.HistoryView;
        await Until(() => !workspace.IsBusy && history.History.Items.OfType<HistoryRow>().Any(row => row.Commit.Id == id));
        history.History.SelectedItem = history.History.Items.OfType<HistoryRow>().First(row => row.Commit.Id == id);
        await Until(() => !workspace.IsBusy && history.Details.IsVisible && history.Details.DataContext is Commit commit && commit.Id == id);
        window.UpdateLayout();
    }

    // Opens the commit in History, and the edit from there.
    private async Task<EditCommitsView> EditAsync(MainWindow window, WorkspaceView workspace, string revision)
    {
        await SelectAsync(window, workspace, revision);
        await Press(window, workspace.HistoryView.Details.EditButton, () => workspace.EditCommits.IsVisible);
        return workspace.EditCommits;
    }

    private static string[] Lines(ItemsControl facts) => facts.Items.Cast<RefFact>().Select(fact => fact.Automation).ToArray();
    private static string Fact(EditCommitsView edit, string label) => edit.Facts.Items.Cast<RefFact>().SingleOrDefault(fact => fact.Label == label)?.Value ?? "";
    private static string[] Rows(ListBox list) => list.Items.Cast<EditRow>().Select(row => $"{row.Subject}: {row.State}").ToArray();

    private static void Choose(EditCommitsView edit, string subject) => edit.Order.SelectedItem = edit.Order.Items.Cast<EditRow>().First(row => row.Subject == subject);

    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task CommitsAreReorderedAndCombinedAsShownAndUndone(ThemePreference theme)
    {
        Git("branch", "older", "HEAD~1");
        var (old, tree) = (Head, Tree);
        var (window, workspace) = await OpenAsync(theme);
        try
        {
            var edit = await EditAsync(window, workspace, "HEAD~3");
            Assert.Equal("Edit the latest 4 commits of main_line", edit.Title.Text);
            Assert.Equal(["Add a menu: ", "Widen the sidebar: ", "Show files as a tree: ", "Add the sidebar: "], Rows(edit.Now));
            Assert.All(Rows(edit.Order), row => Assert.EndsWith(": stays the same", row));
            Assert.Equal((EditRules.Unchanged, false), (edit.Blocked.Text, edit.Apply.IsEnabled));
            Assert.True(edit.Order.IsKeyboardFocusWithin);

            // With the keyboard: down once, below the tree.
            Choose(edit, "Widen the sidebar");
            edit.Order.ContainerFromIndex(1)!.Focus();
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
            Assert.Equal(["Add a menu", "Show files as a tree", "Widen the sidebar", "Add the sidebar"], edit.Order.Items.Cast<EditRow>().Select(row => row.Subject));
            Assert.True(edit.Order.SelectedItem is EditRow { Subject: "Widen the sidebar" } && edit.Order.IsKeyboardFocusWithin);
            Click(edit.Combine);
            Assert.Equal(["Add a menu: new ID", "Show files as a tree: new ID", "Widen the sidebar: into the one below", "Add the sidebar: combined"], Rows(edit.Order));
            Assert.Equal(("Message of the 2 combined commits", "Add the sidebar\n\nWiden the sidebar"), (edit.MessageTitle.Text, edit.MessageBox.Text));
            edit.MessageBox.Text = "Add a wide sidebar\n\n# with $HOME and `ticks`";
            await Until(() => Fact(edit, "Conflicts").StartsWith("None", StringComparison.Ordinal));
            Assert.Equal("None expected, and the files at the end are what they are now.", Fact(edit, "Conflicts"));
            Assert.Equal("4 commits become 3. All get new IDs.", Fact(edit, "Result"));
            Assert.Equal("On the old commits: branch older", Fact(edit, "Stay behind"));
            Assert.EndsWith("Create Orchard workspace, which stays", Fact(edit, "Stands on"));
            Assert.False(edit.Shared.IsVisible || edit.Blocked.IsVisible);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-edit-commits");
            Assert.Equal((old, ""), (Head, Kept));

            await Press(window, edit.Apply, () => workspace.Bar.IsVisible);
            Assert.False(edit.IsVisible);
            Assert.Equal(("Create Orchard workspace|Add a wide sidebar|Show files as a tree|Add a menu", tree, old), (Subjects, Tree, Kept));
            Assert.Equal("Add a wide sidebar\n\n# with $HOME and `ticks`", Git("log", "-1", "--format=%B", "HEAD~2"));
            Assert.Equal($"Edited the commits of main_line. {old[..8]} is under Recover lost commits, Kept by RepoLark.", workspace.BarText.Text);
            await Press(window, workspace.BarAction, () => workspace.BarText.Text!.StartsWith("Edited commits undone.", StringComparison.Ordinal));
            Assert.Equal((old, ""), (Head, Git("status", "--porcelain")));
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light, 860)]
    [InlineData(ThemePreference.Dark, 860)]
    [InlineData(ThemePreference.Light, 480)]
    public async Task CommitsOnARemoteAreWarnedAboutAndConfirmed(ThemePreference theme, double height)
    {
        Git("update-ref", "refs/remotes/origin/main_line", "HEAD~1");
        var (window, workspace) = await OpenAsync(theme, height);
        try
        {
            if (height < 860) window.Width = window.MinWidth;
            var edit = await EditAsync(window, workspace, "HEAD~2");
            Choose(edit, "Add a menu");
            edit.MessageBox.Text = "Add the menu";
            // Only the latest one changes, and it was never pushed.
            Assert.False(edit.Shared.IsVisible);
            Assert.True(edit.Apply.IsEnabled);
            Click(edit.Down);
            Assert.Equal("Widen the sidebar: new ID · on a remote", Rows(edit.Order)[0]);
            Assert.StartsWith("A remote had 1 of the 2 commits that change at the last fetch.", edit.SharedText.Text);
            Assert.Contains("RepoLark does not force a push for you.", edit.SharedText.Text);
            Assert.Equal(("Confirm above that commits a remote may have are changed.", false), (edit.Blocked.Text, edit.Apply.IsEnabled));
            await Until(() => Fact(edit, "Conflicts").StartsWith("None", StringComparison.Ordinal));
            Assert.StartsWith("Still 3 commits. The first one stays the same", Fact(edit, "Result"));
            window.UpdateLayout();
            Assert.True(edit.Apply.TranslatePoint(new(0, edit.Apply.Bounds.Height), window)!.Value.Y <= window.Bounds.Height);
            WindowTests.Capture(window, $"{theme}-edit-commits-pushed-{height}");
            // What was confirmed for one plan does not count once nothing pushed changes.
            edit.Confirm.IsChecked = true;
            Click(edit.Restart);
            Assert.False(edit.Shared.IsVisible || edit.Confirm.IsChecked == true);
            Choose(edit, "Add a menu");
            Click(edit.Down);
            edit.Confirm.IsChecked = true;
            var pushed = Git("rev-parse", "refs/remotes/origin/main_line");
            await Press(window, edit.Apply, () => workspace.Bar.IsVisible);
            Assert.Equal(("Create Orchard workspace|Add the sidebar|Show files as a tree|Add a menu|Widen the sidebar", pushed),
                (Subjects, Git("rev-parse", "refs/remotes/origin/main_line")));
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task AConflictIsForetoldAndAbortedAfterARestart(ThemePreference theme)
    {
        Write("notes.txt", "mine\n");
        Write("src/Sidebar.cs", "c\n");
        Git("add", "src");
        Git("commit", "--quiet", "-m", "Narrow the sidebar");
        var (old, before) = (Head, Snapshot);
        var (window, workspace) = await OpenAsync(theme);
        try
        {
            var edit = await EditAsync(window, workspace, "HEAD~2");
            Choose(edit, "Narrow the sidebar");
            Click(edit.Down);
            Click(edit.Down);
            await Until(() => Fact(edit, "Conflicts").Contains("conflicts in src/Sidebar.cs", StringComparison.Ordinal));
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-edit-commits-conflict");
            await Press(window, edit.Apply, () => workspace.LocalView.Conflicts.State != null);
            await Until(() => !workspace.IsBusy);
            Assert.False(edit.IsVisible);
            Assert.StartsWith("Rebasing onto the earlier commits", workspace.LocalView.Conflicts.Title.Text);
            Assert.False(workspace.Bar.IsVisible);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-edit-commits-stopped");
        }
        finally { window.Close(); }

        (window, workspace) = await OpenAsync(theme);
        try
        {
            var conflicts = workspace.LocalView.Conflicts;
            await Until(() => conflicts.State != null);
            Assert.Equal("Rebasing onto the earlier commits: 1 of 1 file left to resolve", conflicts.Title.Text);
            Assert.Equal("Commit 1 of 3", conflicts.Hint.Text);
            await Press(window, conflicts.Abort, () => conflicts.State == null);
            Assert.Equal((old, before), (Head, Snapshot));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task AnEditIsFinishedAfterARestartAndCanBeUndone()
    {
        Write("src/Sidebar.cs", "c\n");
        Commit("Narrow the sidebar");
        var old = Head;
        var (window, workspace) = await OpenAsync();
        try
        {
            var edit = await EditAsync(window, workspace, "HEAD~2");
            Choose(edit, "Narrow the sidebar");
            Click(edit.Down);
            Click(edit.Down);
            Choose(edit, "Add a menu");
            edit.MessageBox.Text = "Add the menu";
            await Press(window, edit.Apply, () => workspace.LocalView.Conflicts.State != null);
        }
        finally { window.Close(); }

        (window, workspace) = await OpenAsync();
        try
        {
            var conflicts = workspace.LocalView.Conflicts;
            for (var i = 0; i < 2; i++)
            {
                await Until(() => !workspace.IsBusy && conflicts.State is { Unresolved: 1 });
                await workspace.Writer!.ResolveAsync(new(_root.FullName), "src/Sidebar.cs", ConflictSide.Mine, false, TestContext.Current.CancellationToken);
                await RefreshAsync(window, workspace);
                await Press(window, conflicts.Finish, () => conflicts.State is null or { Unresolved: 1 });
            }
            await Until(() => workspace.Bar.IsVisible);
            Assert.Equal("Create Orchard workspace|Add the sidebar|Show files as a tree|Narrow the sidebar|Widen the sidebar|Add the menu", Subjects);
            Assert.Equal($"Edited the commits of main_line. {old[..8]} is under Recover lost commits, Kept by RepoLark.", workspace.BarText.Text);
            await Press(window, workspace.BarAction, () => workspace.BarText.Text!.StartsWith("Edited commits undone.", StringComparison.Ordinal));
            Assert.Equal(old, Head);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task AConflictIsResolvedLineByLineAfterARestartAndTheEditFinished(ThemePreference theme)
    {
        Write("src/Sidebar.cs", "c\n");
        Commit("Narrow the sidebar");
        var (window, workspace) = await OpenAsync(theme);
        try
        {
            var edit = await EditAsync(window, workspace, "HEAD~2");
            Choose(edit, "Narrow the sidebar");
            Click(edit.Down);
            Click(edit.Down);
            await Press(window, edit.Apply, () => workspace.LocalView.Conflicts.State != null);
        }
        finally { window.Close(); }

        (window, workspace) = await OpenAsync(theme);
        try
        {
            var (conflicts, resolver) = (workspace.LocalView.Conflicts, workspace.LocalView.Resolver);
            Button Row(string content) => conflicts.Files.GetVisualDescendants().OfType<Button>()
                .Single(button => Equals(button.Content, content) && button.IsEffectivelyVisible);
            // First Narrow the sidebar without the commit it was made on, and then that commit on top of it.
            foreach (var (mine, theirs) in new[] { ("c", "a"), ("b", "c") })
            {
                await Until(() => !workspace.IsBusy && conflicts.State is { Unresolved: 1 });
                window.UpdateLayout();
                await Press(window, Row("Resolve here…"), () => resolver.Draft != null);
                Assert.Equal(("Yours: your commit being replayed", "Theirs: the earlier commits, with what is replayed so far"),
                    (resolver.MineTitle.Text, resolver.TheirsTitle.Text));
                Assert.False(conflicts.Finish.IsEffectivelyEnabled || conflicts.Abort.IsEffectivelyEnabled || conflicts.Files.IsEffectivelyEnabled);
                WindowTests.Capture(window, $"{theme}-edit-commits-resolve-{mine}");
                Click(resolver.TakeTheirs);
                Assert.Equal(theirs + "\n", resolver.Draft!.Text());
                Click(resolver.TakeMine);
                Assert.Equal(mine + "\n", resolver.Draft!.Text());
                await Press(window, resolver.Save, () => !resolver.IsVisible);
                // Saved, but neither marked nor continued.
                Assert.Equal((mine + "\n", 1), (File.ReadAllText(At("src/Sidebar.cs")), conflicts.State!.Unresolved));
                Assert.True(conflicts.Abort.IsEffectivelyEnabled);
                await Press(window, Row("Mark resolved"), () => conflicts.State is { Unresolved: 0 });
                await Press(window, conflicts.Finish, () => conflicts.State is null or { Unresolved: 1 });
            }
            await Until(() => workspace.Bar.IsVisible);
            Assert.Equal("Create Orchard workspace|Add the sidebar|Show files as a tree|Narrow the sidebar|Widen the sidebar|Add a menu", Subjects);
            Assert.StartsWith("Edited the commits of main_line.", workspace.BarText.Text);
            Assert.True(workspace.BarAction.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CombinedCommitsCanBeSeparatedAgain()
    {
        var (window, workspace) = await OpenAsync();
        try
        {
            var edit = await EditAsync(window, workspace, "HEAD~2");
            Choose(edit, "Add a menu");
            Click(edit.Combine);
            Click(edit.Combine);
            Assert.False(edit.Combine.IsEnabled || edit.Down.IsEnabled || edit.Up.IsEnabled);
            Assert.Equal("Show files as a tree\n\nWiden the sidebar\n\nAdd a menu", edit.MessageBox.Text);
            Click(edit.Separate);
            Assert.Equal(["Add a menu: new ID", "Widen the sidebar: into the one below", "Show files as a tree: combined"], Rows(edit.Order));
            Choose(edit, "Widen the sidebar");
            Assert.Equal("Show files as a tree\n\nWiden the sidebar", edit.MessageBox.Text);
            Click(edit.Separate);
            Assert.All(Rows(edit.Order), row => Assert.EndsWith(": stays the same", row));

            // A message cannot be empty, and Escape leaves the text before it closes the edit.
            edit.MessageBox.Focus();
            edit.MessageBox.Text = " ";
            Assert.Equal(("Every commit needs a message.", false), (edit.Blocked.Text, edit.Apply.IsEnabled));
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.True(edit.IsVisible && edit.Order.IsKeyboardFocusWithin);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.False(edit.IsVisible);
            Assert.Equal("", Kept);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ChangedFilesAndAMovedBranchAreNoticed()
    {
        var (window, workspace) = await OpenAsync();
        try
        {
            var edit = await EditAsync(window, workspace, "HEAD~1");
            Click(edit.Up);
            Write("README.md", "edited\n");
            await RefreshAsync(window, workspace);
            Assert.Equal(("Commit, stash or discard your changes first.", false), (edit.Blocked.Text, edit.Apply.IsEnabled));
            Git("checkout", "--", "README.md");
            await Press(window, edit.Again, () => !edit.Again.IsVisible);
            // The plan is still there.
            Assert.Equal(["Widen the sidebar", "Add a menu"], edit.Order.Items.Cast<EditRow>().Select(row => row.Subject));

            // Staged behind the screen, so the edit itself has to notice.
            var old = Head;
            Write(".git/hooks/pre-rebase", "#!/bin/sh\necho not on my watch >&2\nexit 1\n");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(At(".git/hooks/pre-rebase"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            await Press(window, edit.Apply, () => edit.Problem.IsVisible);
            Assert.Equal(("Git could not edit the commits. Everything is as it was.", true), (edit.Problem.Text, edit.Problem.Detail!.Contains("not on my watch")));
            Assert.Equal((old, ""), (Head, Kept));

            Git("commit", "--quiet", "--allow-empty", "-m", "Elsewhere");
            await RefreshAsync(window, workspace);
            Assert.False(edit.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task AReasonAgainstEditingIsShownAtTheCommitAndOnlyOneQuestionIsOpen()
    {
        var (window, workspace) = await OpenAsync();
        try
        {
            var edit = await EditAsync(window, workspace, "HEAD~1");
            await Press(window, workspace.HistoryView.Details.ResetButton, () => workspace.ResetReview.IsVisible);
            Assert.False(edit.IsVisible);
            await Press(window, workspace.HistoryView.Details.EditButton, () => edit.IsVisible);
            Assert.False(workspace.ResetReview.IsVisible);
            await Press(window, edit.Cancel, () => !edit.IsVisible);

            Write("README.md", "edited\n");
            var details = workspace.HistoryView.Details;
            await Press(window, details.EditButton, () => details.Problem.IsVisible);
            Assert.Equal("Cannot edit from here. Commit, stash or discard your changes first.", details.Problem.Text);
        }
        finally { window.Close(); }
    }

    // An editor that answers as it is told, and otherwise as Git does.
    private sealed class Told(Func<EditResult> answer) : ICommitEditor
    {
        private readonly GitWriter _git = new(GitReader.Discover()!);
        public Task<EditRange> ReadRangeAsync(Repository trustedRoot, string first, CancellationToken token) => _git.ReadRangeAsync(trustedRoot, first, token);
        public Task<EditForecast> ForecastAsync(Repository trustedRoot, EditRange range, IReadOnlyList<EditStep> steps, CancellationToken token) =>
            Task.FromResult(new EditForecast(false));
        public Task<EditResult> EditAsync(Repository trustedRoot, EditRequest request, CancellationToken token) => Task.FromResult(answer());
        public Task<StoppedEdit?> StoppedAsync(Repository trustedRoot, CancellationToken token) => Task.FromResult<StoppedEdit?>(null);
        public Task<EditResult> CheckAsync(Repository trustedRoot, StoppedEdit edit, CancellationToken token) => Task.FromResult(answer());
        public Task UndoEditAsync(Repository trustedRoot, EditUndo undo, CancellationToken token) => Task.CompletedTask;
    }

    [AvaloniaTheory]
    [InlineData("unknown")]
    [InlineData("hook")]
    [InlineData("differs")]
    [InlineData("canceled")]
    public async Task WhatIsNotAsPlannedIsSaid(string what)
    {
        var kept = new RecoveryRef("refs/repolark/recovery/x", Head, RecoveryKind.Rebase, null);
        var (window, workspace) = await OpenAsync();
        try
        {
            workspace.CommitEditor = new Told(() => what switch
            {
                "unknown" => throw new EditUnknownException(kept, "disk full"),
                "hook" => throw new MessageRefusedException("no ticket"),
                "canceled" => throw new OperationCanceledException(),
                _ => new(EditEnd.Done, kept) { Differs = "There is 1 commit instead of 2." }
            });
            var edit = await EditAsync(window, workspace, "HEAD~1");
            Click(edit.Up);
            await Until(() => Fact(edit, "Conflicts").StartsWith("Not known", StringComparison.Ordinal));
            edit.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            switch (what)
            {
                case "unknown":
                    await Until(() => workspace.Problem.IsVisible);
                    Assert.False(edit.IsVisible);
                    Assert.Contains($"{Head[..8]} is kept", workspace.Problem.Text);
                    break;
                case "hook":
                    await Until(() => edit.Problem.IsVisible && edit.Problem.Detail == "no ticket");
                    Assert.Equal("The commit-msg hook refused a message. Nothing was changed.", edit.Problem.Text);
                    break;
                case "canceled":
                    await Until(() => workspace.Message == "Edit canceled. Nothing was changed.");
                    break;
                default:
                    await Until(() => workspace.Bar.IsVisible);
                    Assert.Contains("Not all is as planned: There is 1 commit instead of 2.", workspace.BarText.Text);
                    Assert.False(workspace.BarAction.IsVisible);
                    break;
            }
            await Until(() => !workspace.IsBusy);
        }
        finally { window.Close(); }
    }
}
