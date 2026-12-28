using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.Desktop.Tests;

// Making, reading, applying and popping stashes in the window with Git itself, in a repository made for the test.
public sealed class StashTests : IClassFixture<GitRepositoryTemplate>, IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-stash-ui-");

    public StashTests(GitRepositoryTemplate template) => template.Initialize(_root.FullName, Prepare);

    private void Prepare()
    {
        Git("init", "--quiet", "--initial-branch=main", "--template=");
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks") })
            Git("config", key, value);
        Write("src/Sidebar.cs", "a\nb\nc\nd\ne\n");
        Write("docs/guide.md", "guide\n");
        Git("add", "--all");
        Git("commit", "--quiet", "-m", "Create Orchard workspace");
    }

    public void Dispose() => TestFolder.Delete(_root);

    private string At(string path) => Path.Combine(_root.FullName, path);

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
        File.WriteAllText(At(path), text);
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

    private void Mixed()
    {
        Write("src/Sidebar.cs", "staged\nb\nc\nd\ne\n");
        Git("add", "--all");
        Write("src/Sidebar.cs", "staged\nb\nc\nd\nedited\n");
        Write("docs/guide.md", "longer guide\n");
        Write("notes/ideas.txt", "ideas\n");
    }

    private async Task<(MainWindow Window, WorkspaceView Workspace)> OpenAsync(ThemePreference theme = ThemePreference.Light,
        double height = 900)
    {
        var window = new MainWindow(new GitReader(GitReader.Discover()!), settings: new SettingsStore { State = new() { Theme = theme } }) { Height = height };
        window.Show();
        await window.OpenAsync(new(_root.FullName));
        var workspace = window.ActiveView!.Workspace;
        workspace.Writer = new GitWriter(GitReader.Discover()!);
        await Until(() => !workspace.IsBusy);
        // Turns the buttons on, as the writer came after the first read.
        workspace.Reload();
        await Until(() => !workspace.IsBusy);
        workspace.Nav.SelectedIndex = 3;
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

    private static async Task SelectAsync(MainWindow window, WorkspaceView workspace, int index)
    {
        var stashes = workspace.Stashes;
        stashes.StashList.SelectedIndex = index;
        var id = ((StashItem)stashes.StashList.SelectedItem!).Entry!.Id;
        await Until(() => stashes.Details.IsVisible && ((Commit)stashes.Details.DataContext!).Id == id);
        window.UpdateLayout();
    }

    private static string[] Rows(StashFormView form) => form.Files.Items.Cast<StashedFile>().Select(file => file.Automation).ToArray();
    private static string[] Facts(StashFormView form) => form.Facts.Items.Cast<RefFact>().Skip(1).Select(fact => fact.Automation).ToArray();

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task AStashIsReviewedMadeReadPoppedAndUndone(ThemePreference theme)
    {
        Mixed();
        var before = Git("status", "--porcelain");
        var (window, workspace) = await OpenAsync(theme);
        try
        {
            var (stashes, form) = (workspace.Stashes, workspace.StashForm);
            await Press(window, stashes.Create, () => form.IsVisible);
            Assert.Equal("Stash your changes on main?", form.Title.Text);
            Assert.Equal(["docs/guide.md, Unstaged", "src/Sidebar.cs, Staged + edits", "notes/ideas.txt, Untracked. Stays here"], Rows(form));
            Assert.Equal("2 files go in the stash, 1 with staged changes", form.FilesTitle.Text);
            Assert.Equal((false, true), (form.Untracked, form.MessageBox.IsFocused));
            WindowTests.Capture(window, $"{theme}-stash-create");
            form.UntrackedBox.IsChecked = true;
            Assert.Equal("notes/ideas.txt, Untracked", Rows(form)[2]);
            Assert.StartsWith("3 files go in the stash", form.FilesTitle.Text);

            // Another file since has to be seen first, and what was typed stays.
            form.MessageBox.Text = "--all of it";
            Write("notes/more.txt", "more\n");
            workspace.Reload();
            await Until(() => form.Again.IsVisible && !workspace.IsBusy);
            Assert.False(form.Accept.IsVisible);
            File.Delete(At("notes/more.txt"));
            await Press(window, form.Again, () => form.Accept.IsVisible);
            Assert.Equal(("--all of it", true), (form.Message, form.Untracked));
            await Press(window, form.Accept, () => workspace.Bar.IsVisible);
            Assert.Equal("Stashed 3 files as “--all of it”.", workspace.BarText.Text);
            Assert.False(form.IsVisible);
            Assert.Equal("", Git("status", "--porcelain"));
            var id = Git("rev-parse", "stash@{0}");

            await SelectAsync(window, workspace, 0);
            var details = stashes.Details;
            Assert.Equal("3 changed files · 1 staged · 1 untracked", details.Comparison.Text);
            Assert.StartsWith("On main · ", details.Attribution.Text);
            WindowTests.Capture(window, $"{theme}-stash-details");
            foreach (var (path, lines) in new[] { ("notes/ideas.txt", new[] { "+ideas" }), ("src/Sidebar.cs", ["Staged", "+staged", "Not staged", "+edited"]) })
            {
                details.CommitFiles.SelectedItem = details.CommitFiles.Items.Cast<ChangeEntry>().Single(entry => entry.File.Path == path);
                await Until(() => details.CommitDiff.IsVisible && details.CommitDiff.DiffPath.Text == path && details.CommitDiff.HasContent);
                var shown = details.CommitDiff.DiffLines.Items.Cast<DiffRow>().Select(row => row.Line.Text).ToArray();
                Assert.Equal(lines, shown.Where(lines.Contains));
            }
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-stash-diff");
            details.ClearDiff();
            window.UpdateLayout();

            await Press(window, stashes.Pop, () => form.IsVisible);
            Assert.Equal("Pop “--all of it” on main?", form.Title.Text);
            Assert.True(form.Cancel.IsFocused);
            Assert.Equal([$"Branch: main at {Git("rev-parse", "HEAD")[..8]}", "Conflicts: None expected",
                "Staged: The staged changes in 1 file are staged again."], Facts(form));
            WindowTests.Capture(window, $"{theme}-stash-pop");
            await Press(window, form.Accept, () => workspace.Bar.IsVisible);
            Assert.Equal((before, ""), (Git("status", "--porcelain"), Git("stash", "list")));
            Assert.Equal("Popped “--all of it”.", workspace.BarText.Text);
            Assert.True(stashes.NoStashes.IsEffectivelyVisible);
            Assert.False(details.IsVisible);
            await Press(window, workspace.BarAction, () => workspace.BarText.Text == "Undone. The stash is back in the list.");
            Assert.Equal((id, ""), (Git("rev-parse", "stash@{0}"), Git("status", "--porcelain")));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task APopWithConflictsKeepsTheStashAndSpeaksOfNoMerge(ThemePreference theme)
    {
        Write("src/Sidebar.cs", "stashed\nb\nc\nd\ne\n");
        Git("stash", "push", "--quiet", "-m", "Try the wide sidebar");
        Write("src/Sidebar.cs", "committed\nb\nc\nd\ne\n");
        Git("commit", "--quiet", "-am", "Narrow the sidebar");
        var id = Git("rev-parse", "stash@{0}");
        var (window, workspace) = await OpenAsync(theme);
        try
        {
            var form = workspace.StashForm;
            await SelectAsync(window, workspace, 0);
            await Press(window, workspace.Stashes.Pop, () => form.IsVisible);
            Assert.Contains("Conflicts: Expected in 1 file, for you to resolve. The stash is kept.", Facts(form));
            Assert.Equal(["src/Sidebar.cs, Conflict"], Rows(form));
            Assert.Equal("Pop and resolve", form.Accept.Content);
            WindowTests.Capture(window, $"{theme}-stash-pop-conflict");
            var view = workspace.LocalView.Conflicts;
            await Press(window, form.Accept, () => view.IsEffectivelyVisible);
            Assert.Equal(("1 of 1 file left to resolve", "The stash is still in the list. Resolve each file, then commit."),
                (view.Title.Text, view.Hint.Text));
            Assert.Equal((false, false), (view.Finish.IsVisible, view.Abort.IsVisible));
            Assert.Equal("Take the stash", Assert.Single(view.Files.Items.Cast<ConflictRow>()).Take);
            Assert.False(workspace.Bar.IsVisible);
            Assert.Equal(id, Git("rev-parse", "stash@{0}"));
            await Until(() => !workspace.IsBusy);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-stash-conflicts");

            // Nothing more can be applied until this is resolved.
            workspace.Nav.SelectedIndex = 3;
            await Press(window, workspace.Stashes.Apply, () => workspace.Stashes.Problem.IsVisible);
            Assert.Equal("Cannot apply a stash now. Resolve the conflicts first.", workspace.Stashes.Problem.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task TheReviewedStashIsAppliedWhateverItsPlaceIsByThen(ThemePreference theme)
    {
        foreach (var name in new[] { "one", "two" })
        {
            Write($"docs/{name}.md", $"{name}\n");
            Git("add", "--all");
            Git("stash", "push", "--quiet", "-m", "Same words");
        }
        var first = Git("rev-parse", "stash@{1}");
        var (window, workspace) = await OpenAsync(theme, height: 640);
        try
        {
            var form = workspace.StashForm;
            await SelectAsync(window, workspace, 1);
            await Press(window, workspace.Stashes.Apply, () => form.IsVisible);

            // Another program makes one more, so this one moves down.
            Write("docs/three.md", "three\n");
            Git("add", "--all");
            Git("stash", "push", "--quiet", "-m", "Same words");
            workspace.Reload();
            await Until(() => !workspace.IsBusy && workspace.Stashes.StashList.ItemCount == 3);
            Assert.Equal((first, 2, 2), (workspace.Stashes.Selected!.Id, workspace.Stashes.Selected.Position, workspace.Stashes.StashList.SelectedIndex));
            Assert.True(form.Accept.IsVisible);

            // A local file in the way blocks it until it is looked at again.
            Write("docs/one.md", "precious\n");
            workspace.Reload();
            await Until(() => !workspace.IsBusy && form.Again.IsVisible);
            await Press(window, form.Again, () => form.Blocked.Text!.StartsWith("The stash would write over docs/one.md", StringComparison.Ordinal));
            Assert.False(form.Accept.IsVisible);
            Assert.Equal(["docs/one.md, Already here"], Rows(form));
            WindowTests.Capture(window, $"{theme}-stash-blocked");
            File.Delete(At("docs/one.md"));
            await Press(window, form.Again, () => form.Accept.IsVisible);
            await Press(window, form.Accept, () => workspace.Bar.IsVisible);
            Assert.Equal("Applied “Same words”. The stash is kept.", workspace.BarText.Text);
            Assert.Equal("A  docs/one.md", Git("status", "--porcelain"));
            Assert.Equal(3, Git("stash", "list").Split('\n').Length);

            // With something staged, the staged part cannot come back as such, and that is said first.
            await SelectAsync(window, workspace, 0);
            await Press(window, workspace.Stashes.Pop, () => form.IsVisible);
            Assert.Equal("Staged: The staged changes in 1 file come back unstaged, because you have staged other changes.", Facts(form)[^1]);
            Assert.Equal("Pop without staging", form.Accept.Content);

            // Gone in the meantime. It cannot be done, and another question closes this one.
            Git("stash", "drop", "--quiet", "stash@{0}");
            workspace.Reload();
            await Until(() => !workspace.IsBusy && form.Blocked.IsVisible);
            Assert.Equal("This stash is no longer in the list.", form.Blocked.Text);
            Assert.False(workspace.Stashes.Details.IsVisible);
            workspace.AskForName("main", null);
            Assert.False(form.IsVisible);
            await Press(window, workspace.Stashes.Create, () => form.IsVisible);
            Assert.False(workspace.RefForm.IsVisible);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.False(form.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheSplitViewButtonWorksOnAStashDiffAndIsRemembered()
    {
        Mixed();
        Git("stash", "push", "--quiet");
        var (window, workspace) = await OpenAsync();
        try
        {
            window.Width = 1800;
            window.UpdateLayout();
            await SelectAsync(window, workspace, 0);
            var details = workspace.Stashes.Details;
            var diff = details.CommitDiff;
            details.CommitFiles.SelectedItem = details.CommitFiles.Items.Cast<ChangeEntry>().Single(entry => entry.File.Path == "docs/guide.md");
            await Until(() => diff.IsVisible && diff.HasContent);
            window.UpdateLayout();
            Assert.Equal((false, true), (diff.SplitLines.IsChecked, diff.SplitLines.IsEnabled));

            foreach (var split in new[] { true, false })
            {
                diff.SplitLines.IsChecked = split;
                diff.SplitLines.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => diff.DiffLines.Items.OfType<SplitRow>().Any() == split);
                Assert.Equal(split, window.Shell.State.Settings.SplitDiffs);
            }
        }
        finally { window.Close(); }
    }

    // What Git would rarely do.
    private sealed class Stasher(GitWriter git) : IStasher
    {
        public StashMade? Made { get; set; }
        public StashApplied? Applied { get; set; }
        public Task<StashScope> PreviewStashAsync(Repository root, CancellationToken token) => git.PreviewStashAsync(root, token);
        public Task<StashPreview> PreviewApplyAsync(Repository root, StashEntry stash, CancellationToken token) => git.PreviewApplyAsync(root, stash, token);
        public Task<StashMade> StashAsync(Repository root, StashRequest request, CancellationToken token) =>
            Made is { } made ? Task.FromResult(made) : throw new GitException("Git command failed.", "disk is full");
        public Task<StashApplied> ApplyAsync(Repository root, StashPreview reviewed, bool pop, CancellationToken token) => Task.FromResult(Applied!);
        public Task UndoApplyAsync(Repository root, StashUndo undo, CancellationToken token) => Task.CompletedTask;
    }

    [AvaloniaFact]
    public async Task WhatGitCouldNotFinishIsSaidAndNeverCalledDone()
    {
        Git("stash", "store", "-m", "On main: Kept", MakeOne());
        Mixed();
        var (window, workspace) = await OpenAsync();
        try
        {
            var form = workspace.StashForm;
            var writer = new Stasher(new GitWriter(GitReader.Discover()!));
            workspace.StashWriter = writer;
            await Press(window, workspace.Stashes.Create, () => form.IsVisible);
            await Press(window, form.Accept, () => form.Problem.IsVisible);
            Assert.Equal(("Git could not make the stash. Your changes are as they were.", "disk is full"), (form.Problem.Text, form.Problem.Detail));
            var entry = new StashEntry(Git("rev-parse", "HEAD"), 0, "On main: Half");
            foreach (var (result, text) in new (StashMade, string)[]
                     {
                         (new(entry) { Left = ["docs/guide.md"] }, "docs/guide.md is still changed here as well."),
                         (new(entry) { Missing = ["docs/guide.md"] }, "It is missing docs/guide.md."),
                         (new(null), "Git stopped before it made a stash"),
                         (new(null) { Unchecked = true }, "could not check what it did")
                     })
            {
                writer.Made = result;
                if (!form.IsVisible) await Press(window, workspace.Stashes.Create, () => form.IsVisible);
                await Press(window, form.Accept, () => workspace.Problem.IsVisible);
                Assert.Contains(text, workspace.Problem.Text);
                Assert.False(workspace.Bar.IsVisible);
            }

            Git("reset", "--quiet", "--hard");
            workspace.Reload();
            await Until(() => !workspace.IsBusy);
            await SelectAsync(window, workspace, 0);
            foreach (var (result, text) in new (StashApplied, string)[]
                     {
                         (new(StashEnd.Partial) { Missing = ["x.txt"] }, "Git did not put back x.txt. The stash is kept."),
                         (new(StashEnd.Kept), "but it is still in the list"),
                         (new(StashEnd.Unchecked), "could not check what it did. The stash is kept.")
                     })
            {
                writer.Applied = result;
                await Press(window, workspace.Stashes.Pop, () => form.IsVisible);
                await Press(window, form.Accept, () => workspace.Problem.IsVisible);
                Assert.Contains(text, workspace.Problem.Text);
                Assert.False(workspace.Bar.IsVisible);
            }
        }
        finally
        {
            window.Close();
        }

        string MakeOne()
        {
            Write("docs/guide.md", "kept\n");
            var id = Git("stash", "create");
            Git("reset", "--quiet", "--hard");
            return id;
        }
    }
}
