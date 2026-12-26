using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class LineAuthorsTests
{
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Press(Window window, Key key, PhysicalKey physical) => window.KeyPress(key, RawInputModifiers.None, physical, null);

    private static string Id(int index) => index.ToString("x8").PadRight(40, 'c');

    private static Commit Commit(int index, string author) =>
        new(Id(index), [Id(index + 1)], author, "2026-06-12", $"Change {index}") { When = new(2026, 6, 12, 9, 0, 0, TimeSpan.Zero) };

    // Runs of 4, 1, 3 and 2 lines over and over, by three commits.
    private static LineAuthors Sample(int lines = 400)
    {
        Commit[] commits = [Commit(1, "Avery Chen"), Commit(2, "Zoë Ōtsuka-Montgomery of Trondheim"), Commit(3, "Bo")];
        var ranges = new List<LineRange>();
        for (int start = 1, i = 0; start <= lines; i++)
        {
            var count = Math.Min(new[] { 4, 1, 3, 2 }[i % 4], lines - start + 1);
            ranges.Add(new(commits[i % 3], start, count, i % 3 == 1 ? "src/Old.cs" : "src/New.cs", start + 10));
            start += count;
        }
        return new(Enumerable.Range(1, lines).Select(n => n % 5 == 0 ? "" : $"\tvar value{n} = Compute({n}); // line {n}").ToArray(), ranges);
    }

    private sealed class Lines : ILineAuthorReader
    {
        public List<(string Commit, string Path, CancellationToken Token)> Asked { get; } = [];
        public Func<CancellationToken, Task<LineAuthors>> Answer { get; set; } = _ => Task.FromResult(Sample());

        public Task<LineAuthors> LineAuthorsAsync(Repository trustedRoot, string commitId, string path, CancellationToken token)
        {
            Asked.Add((commitId, path, token));
            return Answer(token);
        }
    }

    private static async Task<(MainWindow Window, WorkspaceView Workspace, Lines Lines, WindowTests.Reader Reader)> OpenAsync(
        ThemePreference theme = ThemePreference.Light, params FileChange[] files)
    {
        var reader = new WindowTests.Reader { Files = files };
        var window = new MainWindow(reader, settings: new SettingsStore { State = new() { Theme = theme } });
        window.Show();
        await window.OpenAsync(new("Projects/Orchard"));
        var workspace = window.ActiveView!.Workspace;
        var lines = new Lines();
        workspace.LineReader = lines;
        return (window, workspace, lines, reader);
    }

    // Opens a file of a commit in the history, up to its diff.
    private static async Task ShowCommitDiff(MainWindow window, WorkspaceView workspace)
    {
        workspace.Nav.SelectedIndex = 1;
        var history = workspace.HistoryView;
        await WindowTests.WaitFor(() => !workspace.IsBusy && history.History.ItemCount > 0);
        window.UpdateLayout();
        history.History.SelectedIndex = 3;
        await WindowTests.WaitFor(() => !workspace.IsBusy && history.Details.IsVisible);
        await ShowDiff(window, workspace);
    }

    private static async Task ShowDiff(MainWindow window, WorkspaceView workspace)
    {
        var details = workspace.HistoryView.Details;
        details.CommitFiles.SelectedIndex = 0;
        await WindowTests.WaitFor(() => !workspace.IsBusy && details.CommitDiff.IsVisible);
        window.UpdateLayout();
    }

    private static async Task<LineAuthorsView> Shown(MainWindow window, WorkspaceView workspace)
    {
        await WindowTests.WaitFor(() => workspace.HistoryView.Top is LineAuthorsView { Model.Reading: false });
        window.UpdateLayout();
        return Assert.IsType<LineAuthorsView>(workspace.HistoryView.Top);
    }

    private static ScrollViewer Scroller(ListBox list) => list.GetVisualDescendants().OfType<ScrollViewer>().First();

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task OpensACommitFromALineAndComesBackToTheSamePlace(ThemePreference theme)
    {
        var (window, workspace, lines, reader) = await OpenAsync(theme);
        try
        {
            await ShowCommitDiff(window, workspace);
            var history = workspace.HistoryView;
            var details = history.Details;
            var at = (Commit)details.DataContext!;
            var path = details.CommitFiles.Open!.Path;
            Assert.True(workspace.CommitLineAuthors.IsEffectivelyVisible);
            Assert.True(workspace.CommitLineAuthors.IsEffectivelyEnabled);
            WindowTests.Capture(window, $"{theme}-line-authors-button");
            Click(workspace.CommitLineAuthors);
            var view = await Shown(window, workspace);
            Assert.Equal((at.Id, path), (lines.Asked[0].Commit, lines.Asked[0].Path));
            Assert.Equal("400 lines from 3 commits", view.Count.Text);
            Assert.Equal($"The file at commit {at.ShortId}, with the commit that last changed each line.", view.CaptionText.Text);
            Assert.Equal("← History", view.BackButton.Content);
            Assert.False(details.IsVisible);

            // Only the rows in view exist, and only the first line of a run names its commit.
            Assert.InRange(view.Lines.GetRealizedContainers().Count(), 10, 80);
            Assert.Equal([1, 5, 6, 9, 11], view.Model.Rows.Where(row => row.StartsRun).Take(5).Select(row => row.Number));
            var names = view.Lines.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.IsEffectivelyVisible && text.Text == "Avery Chen").ToArray();
            Assert.Equal(view.Lines.GetRealizedContainers().Select(c => (LineRow)c.DataContext!).Count(r => r.StartsRun && r.Commit.Author == "Avery Chen"),
                names.Length);

            // The keyboard alone goes down the file.
            Assert.True(view.Lines.IsKeyboardFocusWithin);
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            await WindowTests.WaitFor(() => !workspace.IsBusy && details.IsVisible);
            Assert.Equal(1, view.Lines.SelectedIndex);
            Assert.Equal("Change 1", ((Commit)details.DataContext!).Subject);
            var opened = details.DataContext;
            for (var i = 0; i < 2; i++) Press(window, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(3, view.Lines.SelectedIndex);
            Assert.False(workspace.IsBusy); // Still the same commit.
            Assert.Same(opened, details.DataContext);
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            await WindowTests.WaitFor(() => !workspace.IsBusy && ((Commit)details.DataContext!).Subject == "Change 2");
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-line-authors");
            Press(window, Key.End, PhysicalKey.End);
            window.UpdateLayout();
            Assert.Equal(399, view.Lines.SelectedIndex);
            Press(window, Key.PageUp, PhysicalKey.PageUp);
            window.UpdateLayout();
            Assert.InRange(view.Lines.SelectedIndex, 340, 395);
            Assert.True(view.Lines.ContainerFromIndex(view.Lines.SelectedIndex)!.IsFocused);
            Press(window, Key.PageDown, PhysicalKey.PageDown);
            Assert.Equal(399, view.Lines.SelectedIndex);
            Press(window, Key.PageUp, PhysicalKey.PageUp);
            window.UpdateLayout();
            await WindowTests.WaitFor(() => !workspace.IsBusy);

            var (index, offset) = (view.Lines.SelectedIndex, Scroller(view.Lines).Offset);
            Assert.True(offset.Y > 0);
            await ShowDiff(window, workspace);
            Assert.Equal("← Lines", history.Back.Content);
            Click(history.Back);
            window.UpdateLayout();
            Assert.True(view.IsEffectivelyVisible);
            Assert.Equal(offset, Scroller(view.Lines).Offset);
            Assert.False(details.IsVisible);
            Press(window, Key.Up, PhysicalKey.ArrowUp);
            await WindowTests.WaitFor(() => !workspace.IsBusy && details.IsVisible);
            Assert.Equal(index - 1, view.Lines.SelectedIndex);

            // From an older commit's diff the lines of that version go on top, and Back takes them away.
            offset = Scroller(view.Lines).Offset;
            await ShowDiff(window, workspace);
            var older = ((Commit)details.DataContext!).Id;
            Click(workspace.CommitLineAuthors);
            await WindowTests.WaitFor(() => lines.Asked.Count == 2);
            var second = await Shown(window, workspace);
            Assert.NotSame(view, second);
            Assert.Equal(older, lines.Asked[1].Commit);
            Assert.Equal("← Lines", second.BackButton.Content);
            Click(second.BackButton);
            await WindowTests.WaitFor(() => !workspace.IsBusy && details.IsVisible);
            window.UpdateLayout();
            Assert.Same(view, history.Top);
            Assert.Equal((index - 1, offset), (view.Lines.SelectedIndex, Scroller(view.Lines).Offset));
            Click(view.BackButton);
            await WindowTests.WaitFor(() => !workspace.IsBusy && details.IsVisible);
            Assert.Null(history.Top);
            Assert.Equal(3, history.History.SelectedIndex);
            Assert.Empty(reader.Writes);
        }
        finally
        {
            window.Close();
        }
    }

    // Opening a commit that is not the selected one closes the lists, so the lines have to name theirs in time.
    [AvaloniaFact]
    public async Task TheLinesStayWhileTheirOwnCommitIsOpened()
    {
        var (window, workspace, _, _) = await OpenAsync();
        try
        {
            await ShowCommitDiff(window, workspace);
            Click(workspace.CommitLineAuthors);
            var view = await Shown(window, workspace);
            var (history, details) = (workspace.HistoryView, workspace.HistoryView.Details);
            var named = new List<bool>();
            ((ICommitList)view).CommitSelected += commit => named.Add(Equals(((ICommitList)view).Selected?.Commit, commit));
            view.Lines.ScrollIntoView(200);
            window.UpdateLayout();
            view.Lines.SelectedIndex = 200;
            // On to other commits while the first is still being read.
            view.Lines.SelectedIndex = 204;
            view.Lines.SelectedIndex = 206;
            var commit = ((LineRow)view.Lines.SelectedItem!).Commit;
            await WindowTests.WaitFor(() => !workspace.IsBusy && Equals(details.DataContext, commit));
            Assert.Same(view, history.Top);
            Assert.All(named, Assert.True);
            Assert.NotEmpty(named);
            window.UpdateLayout();
            var offset = Scroller(view.Lines).Offset;
            Assert.True(offset.Y > 0);

            await ShowDiff(window, workspace);
            Assert.Same(view, history.Top);
            Click(history.Back);
            window.UpdateLayout();
            Assert.True(view.IsEffectivelyVisible);
            Assert.Equal(offset, Scroller(view.Lines).Offset);
            Assert.True(view.Lines.ContainerFromIndex(206)!.IsFocused);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ShowsAWorkingFileAsItIsInHead(ThemePreference theme)
    {
        var (window, workspace, lines, reader) = await OpenAsync(theme,
            new("src/New.cs", "RM", "src/Old.cs"), new("notes.txt", "??"), new("added.txt", "AM"));
        try
        {
            lines.Answer = _ => Task.FromResult(new LineAuthors(["one", "two", "three"],
                [new(Commit(1, "Avery Chen"), 1, 2, "src/Old.cs", 1) { Boundary = true, MayBeOlder = true }, new(Commit(2, "Bo"), 3, 1, "src/Old.cs", 3)]));
            var files = workspace.LocalView.FileList;
            async Task Select(string path)
            {
                files.SelectedItem = files.Items.OfType<ChangeEntry>().First(e => e.File.Path == path);
                await WindowTests.WaitFor(() => !workspace.IsBusy);
                window.UpdateLayout();
            }
            await Select("notes.txt");
            Assert.False(workspace.WorkingLineAuthors.IsVisible);
            await Select("added.txt");
            Assert.False(workspace.WorkingLineAuthors.IsVisible);
            await Select("src/New.cs");
            Assert.True(workspace.WorkingLineAuthors.IsEffectivelyVisible);
            WindowTests.Capture(window, $"{theme}-line-authors-changes");
            Click(workspace.WorkingLineAuthors);
            var view = await Shown(window, workspace);
            Assert.Equal((reader.Head, "src/Old.cs"), (lines.Asked[0].Commit, lines.Asked[0].Path));
            Assert.Equal($"The file at HEAD, commit {reader.Head![..8]}. Uncommitted changes are not included.", view.CaptionText.Text);
            Assert.True(view.ShallowNote.IsEffectivelyVisible);
            Assert.Equal("Oldest here", view.Model.Rows[0].Age);
            Assert.StartsWith("Line 2, Avery Chen, Oldest here, 00000001: two", view.Model.Rows[1].ToString());
            Assert.EndsWith("line 2 of src/Old.cs", view.Model.Rows[1].Tip);
            WindowTests.Capture(window, $"{theme}-line-authors-shallow");

            // The lines stay when the branch moves, and no longer claim to be at HEAD.
            reader.Head = "33333333";
            workspace.Reload();
            await WindowTests.WaitFor(() => !workspace.IsBusy && view.Model.Moved);
            Assert.Contains("which was HEAD when you opened this", view.CaptionText.Text);
            Assert.Equal(3, view.Lines.ItemCount);
            Click(view.BackButton);
            Assert.True(workspace.LocalView.IsVisible);
            Assert.Equal(0, workspace.Nav.SelectedIndex);
            Assert.Null(workspace.HistoryView.Top);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(LinesUnavailable.Missing, "Commit 00000000 has no file with this name.")]
    [InlineData(LinesUnavailable.Submodule, "This is a submodule. Open its own repository to see who changed its files.")]
    [InlineData(LinesUnavailable.SymbolicLink, "This is a symbolic link, so it has no lines of its own.")]
    [InlineData(LinesUnavailable.Binary, "This is a binary file, so it has no lines to show.")]
    [InlineData(LinesUnavailable.TooLarge, "This file is too large to show here. The limit is 2 MiB or 50,000 lines.")]
    [InlineData(null, "This file is empty.")]
    public async Task SaysWhyThereAreNoLines(LinesUnavailable? reason, string text)
    {
        var model = new LineAuthorsViewModel(_ => Task.FromResult(new LineAuthors([], []) { Unavailable = reason }),
            commit => HistoryRow.Create(new(commit, 0, -1, [], []), null, null), "f", Id(0), TestContext.Current.CancellationToken);
        var view = new LineAuthorsView(model, "← History");
        var window = new Window { Content = view, Width = 700, Height = 400 };
        window.Show();
        try
        {
            ((ICommitList)view).FocusList();
            await model.ReadCommand.ExecuteAsync(null);
            window.UpdateLayout();
            Assert.Equal(text, view.Notice.Text);
            Assert.True(view.Notice.IsEffectivelyVisible);
            Assert.False(view.Lines.IsVisible);
            Assert.False(view.NoticeBar.IsVisible);
            Assert.True(view.BackButton.IsFocused);
            WindowTests.Capture(window, $"line-authors-{reason?.ToString() ?? "Empty"}");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ADeletedFileOffersNoLines()
    {
        var (window, workspace, _, _) = await OpenAsync();
        try
        {
            await ShowCommitDiff(window, workspace);
            var details = workspace.HistoryView.Details;
            var shown = (Commit)details.DataContext!;
            details.Show(shown, [new("gone.txt", "D."), new("kept.txt", "M.")], null, []);
            details.CommitFiles.SelectedIndex = 0;
            await WindowTests.WaitFor(() => !workspace.IsBusy && details.CommitDiff.IsVisible);
            Assert.False(workspace.CommitLineAuthors.IsEnabled);
            Assert.StartsWith("This commit deleted the file", (string)ToolTip.GetTip(workspace.CommitLineAuthors)!);
            Assert.True(ToolTip.GetShowOnDisabled(workspace.CommitLineAuthors));
            Assert.True(workspace.CommitFileHistory.IsEnabled);
            details.CommitFiles.SelectedIndex = 1;
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            Assert.True(workspace.CommitLineAuthors.IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task LeavingTheTabOrViewStopsTheReadAndComingBackStartsAgain()
    {
        var (window, workspace, lines, _) = await OpenAsync();
        try
        {
            await ShowCommitDiff(window, workspace);
            lines.Answer = async token =>
            {
                await Task.Delay(Timeout.Infinite, token);
                throw new InvalidOperationException();
            };
            Click(workspace.CommitLineAuthors);
            await WindowTests.WaitFor(() => lines.Asked.Count == 1);
            var view = (LineAuthorsView)workspace.HistoryView.Top!;
            window.UpdateLayout();
            Assert.True(view.CancelRead.IsEffectivelyVisible);
            Assert.False(workspace.IsBusy); // The rest of the repository stays usable.

            // Another view of the same repository.
            workspace.Nav.SelectedIndex = 0;
            Assert.True(lines.Asked[0].Token.IsCancellationRequested);
            await WindowTests.WaitFor(() => !view.Model.Reading);
            workspace.Nav.SelectedIndex = 1;
            await WindowTests.WaitFor(() => lines.Asked.Count == 2);

            // Another tab.
            var tab = window.ActiveView!;
            await window.OpenAsync(new("Projects/Other"));
            Assert.NotSame(tab, window.ActiveView);
            Assert.True(lines.Asked[1].Token.IsCancellationRequested);
            await WindowTests.WaitFor(() => !view.Model.Reading);
            lines.Answer = _ => Task.FromResult(Sample(10));
            await window.OpenAsync(new("Projects/Orchard"));
            Assert.Same(tab, window.ActiveView);
            await WindowTests.WaitFor(() => view.Lines.ItemCount == 10);
            Assert.Equal(3, lines.Asked.Count);

            // A finished file is not read again.
            workspace.Nav.SelectedIndex = 0;
            workspace.Nav.SelectedIndex = 1;
            Assert.Equal(3, lines.Asked.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ShowsCancelAndFailureInTheList()
    {
        var (window, workspace, lines, _) = await OpenAsync();
        try
        {
            await ShowCommitDiff(window, workspace);
            lines.Answer = async token =>
            {
                await Task.Delay(Timeout.Infinite, token);
                throw new InvalidOperationException();
            };
            Click(workspace.CommitLineAuthors);
            await WindowTests.WaitFor(() => lines.Asked.Count == 1);
            var view = (LineAuthorsView)workspace.HistoryView.Top!;
            window.UpdateLayout();
            view.CancelRead.Focus();
            view.CancelRead.Command!.Execute(null);
            await Shown(window, workspace);
            Assert.True(view.BackButton.IsFocused);
            Assert.True(view.NoticeBar.IsEffectivelyVisible);
            // Stopped on purpose, so it stays that way.
            workspace.Nav.SelectedIndex = 0;
            workspace.Nav.SelectedIndex = 1;
            Assert.Single(lines.Asked);

            lines.Answer = _ => throw new GitException("Git command failed.", "fatal: bad object");
            view.Again.Command!.Execute(null);
            await Shown(window, workspace);
            Assert.Equal("Cannot read the line authors.", view.Problem.Text);
            Assert.Equal("fatal: bad object", view.Problem.Detail);
            Assert.Null(workspace.HistoryView.Problem.Text);

            lines.Answer = _ => Task.FromResult(Sample());
            view.Again.Focus();
            view.Again.Command!.Execute(null);
            await Shown(window, workspace);
            Assert.False(view.Problem.IsVisible);
            Assert.False(view.NoticeBar.IsVisible);
            Assert.Equal(400, view.Lines.ItemCount);
            Assert.True(view.Lines.IsKeyboardFocusWithin);
            Click(view.BackButton);
            Assert.Null(workspace.HistoryView.Top);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ALateAnswerNeverReplacesANewerOne()
    {
        var waiting = new List<(TaskCompletionSource<LineAuthors> Answer, CancellationToken Token)>();
        // Answers even after it was canceled, as Git can when it had just finished.
        Task<LineAuthors> Read(CancellationToken token)
        {
            waiting.Add((new(), token));
            return waiting[^1].Answer.Task;
        }
        var model = new LineAuthorsViewModel(Read, commit => HistoryRow.Create(new(commit, 0, -1, [], []), null, null), "f", Id(0),
            TestContext.Current.CancellationToken);
        var first = model.ReadCommand.ExecuteAsync(null);
        model.Leave();
        model.Return();
        Assert.Equal([true, false], waiting.Select(w => w.Token.IsCancellationRequested));
        waiting[1].Answer.SetResult(Sample(7));
        waiting[0].Answer.SetResult(Sample(20));
        await first;
        await WindowTests.WaitFor(() => !model.Reading);
        Assert.Equal(7, model.Rows.Count);
        Assert.False(model.Stopped);

        // An answer that comes after Cancel is dropped too.
        model = new(Read, commit => HistoryRow.Create(new(commit, 0, -1, [], []), null, null), "f", Id(0), TestContext.Current.CancellationToken);
        var only = model.ReadCommand.ExecuteAsync(null);
        model.Cancel();
        waiting[2].Answer.SetResult(Sample(7));
        await only;
        Assert.Empty(model.Rows);
        Assert.True(model.Stopped);
    }

    [AvaloniaFact]
    public async Task FollowsTheDiffSettingsAndFitsANarrowPane()
    {
        var endless = new string('x', 2 * 1024 * 1024);
        var commit = Commit(1, "Avery Chen");
        var model = new LineAuthorsViewModel(_ => Task.FromResult(new LineAuthors(["\tone two", endless], 
                [new(commit, 1, 2, "f", 1)])),
            c => HistoryRow.Create(new(c, 0, -1, [], []), null, null), "f", Id(0), TestContext.Current.CancellationToken);
        var view = new LineAuthorsView(model, "← History");
        var window = new Window { Content = view, Width = 420, Height = 400 };
        window.Show();
        try
        {
            await model.ReadCommand.ExecuteAsync(null);
            view.Lines.SelectedIndex = 0;
            window.UpdateLayout();
            string Code() => ((LineRow)view.Lines.Items[0]!).Code;
            Assert.Equal("    one two", Code());
            var opened = 0;
            ((ICommitList)view).CommitSelected += _ => opened++;
            view.TabWidth = 2;
            view.ShowSpaces = true;
            Assert.Equal("→ one·two", Code());
            Assert.Equal((0, 0), (view.Lines.SelectedIndex, opened));
            Assert.InRange(((LineRow)view.Lines.Items[1]!).Code.Length, 5000, 5100);
            window.UpdateLayout();
            // The age gives way to the name.
            Assert.DoesNotContain(view.Lines.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == ((LineRow)view.Lines.Items[0]!).Age);
            Assert.True(Scroller(view.Lines).Extent.Width <= Scroller(view.Lines).Viewport.Width);
            view.Wrap = false;
            window.UpdateLayout();
            Assert.True(Scroller(view.Lines).Extent.Width > Scroller(view.Lines).Viewport.Width);
            view.Lines.SelectedIndex = 1;
            Assert.Equal(0, opened); // The same commit.
            WindowTests.Capture(window, "line-authors-narrow");
        }
        finally
        {
            window.Close();
        }
    }
}
