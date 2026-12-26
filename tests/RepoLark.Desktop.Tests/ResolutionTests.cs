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

// Resolving a conflicted file line by line in the window with Git itself, in a repository made for the test.
public sealed class ResolutionTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-resolve-ui-");

    public ResolutionTests()
    {
        Git(0, "init", "--quiet", "--initial-branch=main", "--template=");
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks") })
            Git(0, "config", key, value);
        Commit("Create Orchard workspace", Text());
        Git(0, "switch", "--quiet", "-c", "feature/pears");
        Commit("Theirs", Text((3, "    var pears = Count(\"pears\");"), (20, "    return pears;"), (30, "    // only theirs"), (45, "    Close(pears);")));
        Git(0, "switch", "--quiet", "main");
        Commit("Mine", Text((3, "    var apples = Count(\"apples\");"), (20, "    return apples;"), (36, "    // only mine"), (45, "    Close(apples);")));
    }

    public void Dispose()
    {
        // Git objects can be read-only on Windows.
        foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _root.Delete(recursive: true);
    }

    private const string Name = "src/Basket.cs";
    private string Full => Path.Combine(_root.FullName, "src", "Basket.cs");
    private string OnDisk => File.ReadAllText(Full);

    private static string Text(params (int Line, string Text)[] changes)
    {
        var lines = Enumerable.Range(1, 50).Select(i => $"    Step({i});").ToArray();
        foreach (var (line, text) in changes) lines[line - 1] = text;
        return string.Concat(lines.Select(line => line + "\n"));
    }

    private void Commit(string message, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full)!);
        File.WriteAllText(Full, text);
        Git(0, "add", "--all");
        Git(0, "commit", "--quiet", "-m", message);
    }

    private string Git(int exit, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = _root.FullName, RedirectStandardOutput = true };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_root.FullName, ".git", "empty.gitconfig");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(exit, process.ExitCode);
        return output.TrimEnd();
    }

    private async Task<(MainWindow Window, WorkspaceView Workspace)> OpenAsync(ThemePreference theme = ThemePreference.Light,
        double width = 1500, double height = 900)
    {
        var window = new MainWindow(new GitReader(GitReader.Discover()!), settings: new SettingsStore { State = new() { Theme = theme } })
            { Width = width, Height = height };
        window.Show();
        await window.OpenAsync(new(_root.FullName));
        var workspace = window.ActiveView!.Workspace;
        workspace.Writer = new GitWriter(GitReader.Discover()!);
        await Until(() => !workspace.IsBusy);
        workspace.Reload();
        await Until(() => !workspace.IsBusy && workspace.LocalView.WorkingDiff.HasContent);
        window.UpdateLayout();
        return (window, workspace);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 1500 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(done());
    }

    private static Button RowButton(WorkspaceView workspace, string content) => workspace.LocalView.Conflicts.Files.GetVisualDescendants()
        .OfType<Button>().Single(button => Equals(button.Content, content) && button.IsEffectivelyVisible);

    private static async Task Press(MainWindow window, Button button, Func<bool>? done = null)
    {
        await Until(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => done?.Invoke() != false && !window.ActiveView!.Workspace.IsBusy);
        window.UpdateLayout();
    }

    private static async Task<ResolveView> Resolve(MainWindow window, WorkspaceView workspace)
    {
        var view = workspace.LocalView.Resolver;
        await Press(window, RowButton(workspace, "Resolve here…"), () => view.Draft != null || workspace.Bar.IsVisible);
        return view;
    }

    private static ResolveRow Row(ListBox list) => (ResolveRow)list.SelectedItem!;

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ConflictsAreChosenSavedMarkedAndFinishedInSeparateSteps(ThemePreference theme)
    {
        Git(1, "merge", "feature/pears");
        var git = OnDisk;
        var (window, workspace) = await OpenAsync(theme);
        try
        {
            var view = await Resolve(window, workspace);
            Assert.True(view.IsEffectivelyVisible);
            Assert.False(workspace.LocalView.WorkingDiff.IsEffectivelyVisible);
            // One thing at a time: the list waits.
            Assert.False(workspace.LocalView.Conflicts.Files.IsEffectivelyEnabled);
            Assert.False(workspace.LocalView.Conflicts.Abort.IsEffectivelyEnabled);
            Assert.Equal(("Yours: main", "Theirs: feature/pears", "3 of 3 conflicts left"),
                (view.MineTitle.Text, view.TheirsTitle.Text, view.LeftText.Text));
            Assert.Equal("Conflict 1 of 3: not resolved", Row(view.Result).Heading);
            Assert.False(view.Save.IsEnabled);
            var labels = view.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToArray();
            Assert.Contains("    var apples = Count(\"apples\");", labels);
            Assert.Contains("    var pears = Count(\"pears\");", labels);

            await Press(window, view.TakeMine);
            Assert.Equal(("Conflict 1 of 3: yours", "2 of 3 conflicts left"), (Row(view.Result).Heading, view.LeftText.Text));
            window.KeyPress(Key.Down, RawInputModifiers.Alt, PhysicalKey.ArrowDown, null);
            Assert.Equal("Conflict 2 of 3: not resolved", Row(view.Sides).Heading);
            window.KeyPress(Key.Down, RawInputModifiers.Alt, PhysicalKey.ArrowDown, null);
            Assert.Equal("Conflict 3 of 3: not resolved", Row(view.Sides).Heading);
            window.KeyPress(Key.Up, RawInputModifiers.Alt, PhysicalKey.ArrowUp, null);
            Assert.Equal("Conflict 2 of 3: not resolved", Row(view.Sides).Heading);
            WindowTests.Capture(window, $"{theme}-resolve");
            view.TheirsFirst.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal("Conflict 2 of 3: theirs, then yours", Row(view.Result).Heading);

            await Press(window, view.Next);
            await Press(window, view.Edit);
            Assert.True(view.Editor.IsEffectivelyVisible);
            Assert.False(view.Save.IsEnabled);
            Assert.Equal("Text for conflict 3", AutomationProperties.GetName(view.Editor));
            view.Editor.Text = "    CloseBoth();\n";
            WindowTests.Capture(window, $"{theme}-resolve-edit");
            await Press(window, view.UseText);
            Assert.StartsWith("All 3 conflicts are decided", view.LeftText.Text);
            WindowTests.Capture(window, $"{theme}-resolve-done");
            Assert.Equal(git, OnDisk);

            await Press(window, view.Save, () => !view.IsVisible);
            var expected = Text((3, "    var apples = Count(\"apples\");"), (20, "    return pears;\n    return apples;"), (30, "    // only theirs"),
                (36, "    // only mine"), (45, "    CloseBoth();"));
            Assert.Equal(expected, OnDisk);
            Assert.StartsWith("UU", Git(0, "status", "--porcelain", "--untracked-files=no"));
            Assert.Equal($"Saved {Name}. Check it, then choose Mark resolved.", workspace.BarText.Text);
            await Press(window, RowButton(workspace, "Mark resolved"), () => workspace.LocalView.Conflicts.State!.Unresolved == 0);
            Assert.Equal(expected.TrimEnd(), Git(0, "show", ":" + Name));
            Assert.True(File.Exists(Path.Combine(_root.FullName, ".git", "MERGE_HEAD")));
            await Press(window, workspace.LocalView.Conflicts.Finish, () => workspace.LocalView.Conflicts.State == null);
            Assert.Equal(expected.TrimEnd(), Git(0, "show", "HEAD:" + Name));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CancelAsksBeforeChoicesAreLostAndLeavesTheFileAlone()
    {
        Git(1, "merge", "feature/pears");
        var git = File.ReadAllBytes(Full);
        var (window, workspace) = await OpenAsync();
        try
        {
            var view = await Resolve(window, workspace);
            // Nothing was chosen, so nothing is asked.
            await Press(window, view.Cancel, () => !view.IsVisible);
            Assert.False(workspace.Bar.IsVisible);
            Assert.True(workspace.LocalView.WorkingDiff.IsEffectivelyVisible);

            await Resolve(window, workspace);
            Assert.True(view.Sides.IsKeyboardFocusWithin);
            await Press(window, view.TakeTheirs);
            Assert.True(view.Sides.IsKeyboardFocusWithin);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Equal($"Throw away your choices for {Name}? The file stays as it is.", workspace.BarText.Text);
            await Press(window, workspace.BarKeep, () => !workspace.Bar.IsVisible);
            Assert.True(view.IsVisible && view.Draft!.Changed);
            await Press(window, view.Undo);
            Assert.False(view.Draft!.Changed);
            await Press(window, view.TakeTheirs);
            await Press(window, view.Cancel, () => workspace.Bar.IsVisible);
            await Press(window, workspace.BarAction, () => !view.IsVisible);
            Assert.Equal(git, File.ReadAllBytes(Full));
            Assert.True(workspace.LocalView.Conflicts.Files.IsEffectivelyEnabled);

            // The other ways are there as before.
            foreach (var other in new[] { "Keep mine", "Take feature/pears", "Open in editor", "Mark resolved" })
                Assert.True(RowButton(workspace, other).IsEffectivelyEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AStaleSaveKeepsTheChoicesAndTheOtherEditAndASaveCanBeUndone()
    {
        Git(1, "merge", "feature/pears");
        var git = OnDisk;
        var (window, workspace) = await OpenAsync();
        try
        {
            var view = await Resolve(window, workspace);
            await Press(window, view.TakeMine);
            File.WriteAllText(Full, git + "// elsewhere\n");
            await Press(window, view.Save, () => view.Problem.IsVisible);
            Assert.Contains("changed on disk since you opened it", view.Problem.Text);
            Assert.True(view.IsVisible && view.Draft!.Changed);
            Assert.Equal(git + "// elsewhere\n", OnDisk);

            File.WriteAllText(Full, git);
            await Press(window, view.Save, () => !view.IsVisible);
            Assert.Equal($"Saved {Name} with 2 conflicts still marked in it.", workspace.BarText.Text);
            Assert.NotEqual(git, OnDisk);
            // Conflicts that are left are asked about before they are staged.
            await Press(window, RowButton(workspace, "Mark resolved"), () => workspace.BarText.Text!.Contains("still has conflict markers"));
            await Press(window, workspace.BarKeep, () => !workspace.Bar.IsVisible);
            Assert.StartsWith("UU", Git(0, "status", "--porcelain", "--untracked-files=no"));

            // What was saved is gone on with, once the user agrees.
            await Resolve(window, workspace);
            Assert.StartsWith($"{Name} is not as Git left it", workspace.BarText.Text);
            Assert.Null(view.Draft);
            await Press(window, workspace.BarAction, () => view.Draft != null);
            Assert.True(view.StartedFrom.IsVisible);
            Assert.Equal("2 of 2 conflicts left", view.LeftText.Text);
            var half = OnDisk;
            await Press(window, view.TakeTheirs);
            await Press(window, view.Save, () => !view.IsVisible);
            Assert.NotEqual(half, OnDisk);
            await Press(window, workspace.BarAction, () => workspace.BarText.Text!.Contains("as it was before"));
            Assert.Equal(half, OnDisk);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AConflictThatEndsElsewhereKeepsTheChoicesOnScreenButCannotBeSaved()
    {
        Git(1, "merge", "feature/pears");
        var (window, workspace) = await OpenAsync();
        try
        {
            var view = await Resolve(window, workspace);
            await Press(window, view.TakeMine);
            // A refresh alone changes nothing.
            workspace.Reload();
            await Until(() => !workspace.IsBusy);
            Assert.True(view.IsVisible && view.Save.IsEffectivelyEnabled && !view.Problem.IsVisible);

            Git(0, "merge", "--abort");
            workspace.Reload();
            await Until(() => !workspace.IsBusy && view.Problem.IsVisible);
            Assert.False(view.Save.IsEnabled);
            Assert.True(view.Draft!.Changed);
            await Press(window, view.Cancel, () => workspace.Bar.IsVisible);
            await Press(window, workspace.BarAction, () => !view.IsVisible);
            Assert.True(workspace.LocalView.PathFilter.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFileThatCannotBeResolvedHereSaysWhy()
    {
        Git(1, "merge", "feature/pears");
        File.WriteAllText(Full, OnDisk.Replace("return apples", "return edited"));
        var (window, workspace) = await OpenAsync();
        try
        {
            var note = workspace.LocalView.Conflicts.Problem;
            await Press(window, RowButton(workspace, "Resolve here…"), () => note.IsVisible);
            Assert.Contains("do not match the two sides", note.Text);
            Assert.False(workspace.LocalView.Resolver.IsVisible);
            Assert.True(workspace.LocalView.WorkingDiff.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
        Assert.Null(new ConflictRow(new(Name, false) { Markers = 1 }, "", "", true).NotHere);
        foreach (var file in new[] { new ConflictFile(Name, false) { MineDeleted = true }, new(Name, false) { TheirsDeleted = true },
                     new(Name, false) { Binary = true }, new(Name, false) { Binary = true, TooLarge = true } })
            Assert.NotNull(new ConflictRow(file, "", "", true).NotHere);
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task TheSmallestWindowShowsOnePaneAtATime(ThemePreference theme)
    {
        Git(1, "rebase", "feature/pears");
        var (window, workspace) = await OpenAsync(theme, 960, 600);
        try
        {
            var view = await Resolve(window, workspace);
            Assert.Equal("Yours: your commit being replayed", view.MineTitle.Text);
            Assert.StartsWith("Theirs: feature/pears", view.TheirsTitle.Text);
            string Shown() => string.Join('|', view.Sides.GetVisualDescendants().Concat(view.Result.GetVisualDescendants()).OfType<TextBlock>()
                .Where(text => text.Classes.Contains("code") && text.IsEffectivelyVisible).Select(text => text.Text));
            Assert.False(view.SidesPane.IsVisible);
            Assert.False(view.ResultArea.IsVisible);
            Assert.Contains("apples", Shown());
            Assert.DoesNotContain("pears", Shown());
            foreach (var (pane, text) in new[] { (view.TheirsPane, "var pears"), (view.BasePane, "Step(3)"), (view.ResultPane, "Step(2)") })
            {
                view.Panes.SelectedItem = pane;
                window.UpdateLayout();
                Assert.Contains(text, Shown());
                Assert.DoesNotContain("apples", Shown());
                WindowTests.Capture(window, $"{theme}-resolve-small-{((string)pane.Content!).ToLowerInvariant()}");
            }
            Assert.True(view.Result.Bounds.Height >= 66, $"{view.Result.Bounds.Height}");
            // Everything that can be pressed is inside the window and has a name.
            foreach (var button in view.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible && button.Name != null && !button.Name.StartsWith("PART_")))
            {
                var corner = Avalonia.VisualExtensions.TranslatePoint(button, new(button.Bounds.Width, button.Bounds.Height), window)!.Value;
                Assert.True(corner.X <= window.Width && corner.Y <= window.Height, button.Name);
                Assert.True(button.Content is string || AutomationProperties.GetName(button) is { Length: > 0 }, button.Name);
            }
            view.Panes.SelectedItem = view.MinePane;
            await Press(window, view.Edit);
            Assert.True(view.Editor.IsEffectivelyVisible);
            WindowTests.Capture(window, $"{theme}-resolve-small-edit");
            await Press(window, view.DropText);
            Assert.True(view.Sides.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task BothListsScrollTogetherAndMergedLinesCanBeEditedToo()
    {
        Git(1, "merge", "feature/pears");
        var (window, workspace) = await OpenAsync();
        try
        {
            var view = await Resolve(window, workspace);
            var (sides, result) = (Scroller(view.Sides), Scroller(view.Result));
            sides.Offset = new(0, 220);
            window.UpdateLayout();
            Assert.Equal(220, result.Offset.Y);
            result.Offset = new(0, 330);
            window.UpdateLayout();
            Assert.Equal(330, sides.Offset.Y);

            var at = Enumerable.Range(0, view.Result.ItemCount).First(i => ((ResolveRow)view.Result.Items[i]!).Result.Text?.Contains("Step(12)") == true);
            view.Result.SelectedIndex = at;
            Assert.Equal(at, view.Sides.SelectedIndex);
            Assert.False(view.TakeMine.IsEnabled);
            await Press(window, view.Edit);
            Assert.Contains("Step(12)", view.Editor.Text);
            Assert.DoesNotContain("Step(25)", view.Editor.Text);
            view.Editor.Text = view.Editor.Text!.Replace("Step(12);", "Step(12); // checked");
            await Press(window, view.UseText);
            await Press(window, view.Save, () => !view.IsVisible);
            Assert.Contains("    Step(12); // checked\n    Step(13);\n", OnDisk);
        }
        finally
        {
            window.Close();
        }

        static ScrollViewer Scroller(ListBox list) => list.GetVisualDescendants().OfType<ScrollViewer>().First();
    }

    [Fact]
    public void RowsAreMadeOnlyWhenTheyAreLookedAt()
    {
        var lines = Enumerable.Range(1, 400_000).Select(i => $"{i}\n").ToArray();
        var file = new ConflictText("a", GitOperation.Merge, [new(lines, lines) { Merged = lines }, new(["m\n"], ["t\n", "u\n"]),
            new(["old\n"], ["new\n"]) { Merged = ["new\n"] }], new(7, false, "", "", "")) { Stages = "", Disk = [] };
        var drawn = 0;
        var rows = new ResolveRows(new(file), text => { drawn++; return text; });
        Assert.Equal(400_004, rows.Count);
        Assert.Equal(0, drawn);
        Assert.Equal("Conflict 1 of 1: not resolved", rows[400_000].Heading);
        Assert.Equal((400_002, "Yours: no line. Theirs, line 400002: u"), (rows[400_002].Index, rows[400_002].SidesName));
        Assert.Equal(("−", "+", "new", 400_001), (rows[400_003].Mine.Sign, rows[400_003].Theirs.Sign, rows[400_003].Result.Text, rows[400_003].Result.Number));
        Assert.True(drawn < 20);
    }
}
