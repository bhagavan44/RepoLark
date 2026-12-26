using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class HistorySearchTests
{
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    // A bound command runs from the click itself, not from its event.
    private static void Run(Button button) => button.Command!.Execute(null);

    private static string Id(int index) => index.ToString("x8").PadRight(40, 'b');

    private static HistoryMatch Match(int index, FileChange? file = null) =>
        new(new(Id(index), [Id(index + 1)], "Avery Chen", "2026-06-12", $"Match {index}"), file);

    private static HistorySearchPage Page(int start, int count, int? next = null) =>
        new(Enumerable.Range(start, count).Select(i => Match(i)).ToArray(), next);

    private sealed class Searcher : IHistorySearcher
    {
        public List<(HistoryQuery Query, int Start)> Asked { get; } = [];
        public Func<HistoryQuery, int, CancellationToken, Task<HistorySearchPage>> Answer { get; set; } =
            (_, start, _) => Task.FromResult(start == 0 ? Page(0, 200, 200) : Page(200, 5));

        public Task<HistorySearchPage> SearchAsync(Repository trustedRoot, HistoryQuery query, int start, CancellationToken token)
        {
            Asked.Add((query, start));
            return Answer(query, start, token);
        }
    }

    private static async Task<(MainWindow Window, WorkspaceView Workspace, Searcher Searcher, WindowTests.Reader Reader)> OpenAsync(
        ThemePreference theme = ThemePreference.Light, params FileChange[] files)
    {
        var reader = new WindowTests.Reader { Files = files };
        var window = new MainWindow(reader, settings: new SettingsStore { State = new() { Theme = theme } });
        window.Show();
        await window.OpenAsync(new("Projects/Orchard"));
        var workspace = window.ActiveView!.Workspace;
        var searcher = new Searcher();
        workspace.Searcher = searcher;
        return (window, workspace, searcher, reader);
    }

    private static async Task ShowHistory(MainWindow window, WorkspaceView workspace)
    {
        workspace.Nav.SelectedIndex = 1;
        await WindowTests.WaitFor(() => !workspace.IsBusy && workspace.HistoryView.History.ItemCount > 0);
        window.UpdateLayout();
    }

    private static HistorySearchView Results(WorkspaceView workspace) =>
        Assert.IsType<HistorySearchView>(workspace.HistoryView.Top);

    private static async Task<HistorySearchView> Found(WorkspaceView workspace)
    {
        await WindowTests.WaitFor(() => workspace.HistoryView.Top is HistorySearchView { Model.Searching: false });
        ((Window)TopLevel.GetTopLevel(workspace)!).UpdateLayout();
        return Results(workspace);
    }

    private static ScrollViewer Scroller(ListBox list) => list.GetVisualDescendants().OfType<ScrollViewer>().First();

    [AvaloniaFact]
    public async Task ACommitOpenedFromElsewhereIsNotHiddenByTheResults()
    {
        var (window, workspace, _, _) = await OpenAsync();
        try
        {
            await ShowHistory(window, workspace);
            var history = workspace.HistoryView;
            history.HistoryFilter.Text = "layout";
            history.HistoryFilter.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            var results = await Found(workspace);
            results.Results.SelectedIndex = 3;
            await WindowTests.WaitFor(() => !workspace.IsBusy && history.Details.IsVisible);
            Assert.Same(results, history.Top);

            var other = Match(900).Commit;
            await workspace.LoadAsync(workspace.Repository!, selected: other);
            Assert.Null(history.Top);
            Assert.True(history.Details.IsVisible);
            Assert.Equal(other, history.Details.DataContext);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task OpensMatchesAndComesBackToTheSamePlace(ThemePreference theme)
    {
        var (window, workspace, searcher, reader) = await OpenAsync(theme);
        try
        {
            await ShowHistory(window, workspace);
            var history = workspace.HistoryView;
            var details = history.Details;
            Assert.False(history.SearchOffer.IsVisible);
            history.HistoryFilter.Text = "layout #1";
            window.UpdateLayout();
            Assert.True(history.SearchOffer.IsEffectivelyVisible);
            Assert.Empty(searcher.Asked); // Typing filters what is loaded and nothing else.
            var rows = ((HistoryViewModel)history.Browser.DataContext!).VisibleRows;
            history.History.ScrollIntoView(60);
            history.History.SelectedIndex = 60;
            await WindowTests.WaitFor(() => !workspace.IsBusy && details.IsVisible);
            window.UpdateLayout();
            var (offset, opened) = (Scroller(history.History).Offset, (Commit)details.DataContext!);
            Assert.True(offset.Y > 0);
            WindowTests.Capture(window, $"{theme}-search-offer");

            history.HistoryFilter.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            var results = await Found(workspace);
            var asked = Assert.Single(searcher.Asked);
            Assert.Equal([reader.Head], asked.Query.Tips);
            Assert.Equal("layout #1", asked.Query.Text);
            Assert.False(asked.Query.Follow);
            Assert.False(details.IsVisible);
            Assert.False(history.History.IsEffectivelyVisible);
            Assert.False(history.HistoryFilter.IsEffectivelyVisible);
            Assert.Equal("First 200 commits", results.Count.Text);
            Assert.Equal("Message or ID has \"layout #1\"", results.CriteriaText.Text);

            Assert.True(results.More.IsEffectivelyVisible);
            Run(results.More);
            await Found(workspace);
            Assert.Equal(200, searcher.Asked[^1].Start);
            Assert.Equal(asked.Query, searcher.Asked[^1].Query);
            Assert.Equal(205, results.Results.ItemCount);
            Assert.False(results.More.IsVisible);

            results.Results.ScrollIntoView(203);
            results.Results.SelectedIndex = 203;
            await WindowTests.WaitFor(() => !workspace.IsBusy && details.IsVisible);
            window.UpdateLayout();
            Assert.Equal("Match 203", ((Commit)details.DataContext!).Subject);
            WindowTests.Capture(window, $"{theme}-search-results");
            var place = Scroller(results.Results).Offset;
            details.CommitFiles.SelectedIndex = 0;
            await WindowTests.WaitFor(() => !workspace.IsBusy && details.CommitDiff.IsVisible);
            window.UpdateLayout();
            Assert.Equal("← Results", history.Back.Content);
            WindowTests.Capture(window, $"{theme}-search-diff");
            Click(history.Back);
            window.UpdateLayout();
            Assert.True(results.IsEffectivelyVisible);
            Assert.Equal(place, Scroller(results.Results).Offset);

            Click(results.BackButton);
            await WindowTests.WaitFor(() => !workspace.IsBusy && details.IsVisible);
            window.UpdateLayout();
            Assert.Null(history.Top);
            Assert.True(history.History.IsEffectivelyVisible);
            Assert.Equal("layout #1", history.HistoryFilter.Text);
            Assert.Same(rows, history.History.ItemsSource);
            Assert.Equal(60, history.History.SelectedIndex);
            Assert.Equal(offset, Scroller(history.History).Offset);
            Assert.Equal(opened, details.DataContext);
            Assert.Equal("← History", history.Back.Content);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task FiltersByAuthorDateAndPath(ThemePreference theme)
    {
        var (window, workspace, searcher, _) = await OpenAsync(theme);
        try
        {
            await ShowHistory(window, workspace);
            var history = workspace.HistoryView;
            var flyout = Assert.IsType<Flyout>(history.SearchFilters.Flyout);
            flyout.ShowAt(history.SearchFilters);
            window.UpdateLayout();
            var filters = Assert.IsType<SearchFiltersView>(flyout.Content);
            Click(filters.Search);
            Assert.StartsWith("Type a message", filters.Problem.Text);
            filters.Author.Text = "Zoë";
            filters.From.Text = "2026-13-01";
            filters.Path.Text = ":(glob)*";
            Click(filters.Search);
            Assert.StartsWith("Write dates like", filters.Problem.Text);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-search-filters");
            filters.From.Text = "2026-01-31";
            filters.To.Text = "2026-02-01";
            Assert.Empty(searcher.Asked);
            Click(filters.Search);
            var results = await Found(workspace);
            Assert.False(flyout.IsOpen);
            var query = Assert.Single(searcher.Asked).Query;
            Assert.Equal(("Zoë", ":(glob)*"), (query.Author, query.Path));
            Assert.Null(query.Text);
            Assert.Equal(new DateTime(2026, 1, 31), query.From!.Value.LocalDateTime);
            Assert.Equal(new DateTime(2026, 2, 1, 23, 59, 59), query.To!.Value.LocalDateTime);
            Assert.Equal("Author has \"Zoë\" · from 2026-01-31 · to 2026-02-01 · changed :(glob)*", results.CriteriaText.Text);

            // The results have the same filters, and changing them leaves the ones over the history alone.
            Assert.IsType<SearchFiltersView>(((Flyout)results.Filters.Flyout!).Content).Author.Text = "Bo";
            results.SearchText.Focus();
            window.KeyTextInput("again");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Found(workspace);
            Assert.Equal(("again", "Bo"), (searcher.Asked[^1].Query.Text, searcher.Asked[^1].Query.Author));
            Assert.Equal("Zoë", filters.Author.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ShowsTheHistoryOfAFileFromACommitAndFromTheChanges(ThemePreference theme)
    {
        var (window, workspace, searcher, _) = await OpenAsync(theme,
            new("src/New.cs", "RM", "src/Old.cs"), new("notes.txt", "??"));
        try
        {
            searcher.Answer = (_, _, _) => Task.FromResult(new HistorySearchPage(
            [
                Match(1, new("src/Sidebar.cs", "D.")),
                new(new(Id(2), [Id(3), Id(9)], "Avery Chen", "2026-06-12", "Merge"), new("src/Sidebar.cs", "M.")),
                Match(3, new("src/Sidebar.cs", "R.", "src/Panel.cs")), Match(4, new("src/Panel.cs", "M.")),
                Match(5, new("src/Panel.cs", "A.")) with { AtBoundary = true }
            ], null) { Shallow = true });
            await ShowHistory(window, workspace);
            var history = workspace.HistoryView;
            var details = history.Details;
            history.History.SelectedIndex = 3;
            await WindowTests.WaitFor(() => !workspace.IsBusy && details.IsVisible);
            details.CommitFiles.SelectedIndex = 0;
            await WindowTests.WaitFor(() => !workspace.IsBusy && details.CommitDiff.IsVisible);
            window.UpdateLayout();
            Assert.True(workspace.CommitFileHistory.IsEffectivelyVisible);
            // However many tools there are, the path keeps some room.
            var tools = details.CommitDiff.Tools;
            for (var i = 0; i < 4; i++) tools.Children.Add(new Button { Content = "Another long tool" });
            window.UpdateLayout();
            Assert.Equal(0, Grid.GetRow(tools));
            Assert.True(details.CommitDiff.DiffPath.Bounds.Width > 60);
            Assert.True(tools.Bounds.Right <= details.CommitDiff.Header.Bounds.Width);
            tools.Children.RemoveRange(tools.Children.Count - 4, 4);
            var path = details.CommitFiles.Open!.Path;
            Click(workspace.CommitFileHistory);
            var results = await Found(workspace);
            var query = Assert.Single(searcher.Asked).Query;
            Assert.Equal((path, true, null), (query.Path, query.Follow, query.Text));
            Assert.Equal(["Deleted or renamed src/Sidebar.cs", "Merge, differs from every parent · src/Sidebar.cs",
                "Renamed from src/Panel.cs to src/Sidebar.cs", "src/Panel.cs", "Oldest commit here · src/Panel.cs may be older"],
                results.Model.Rows.Select(row => row.Note));
            Assert.True(results.ShallowNote.IsEffectivelyVisible);
            Assert.False(results.SearchText.IsVisible);
            Assert.Equal(path, results.FileTitle.Text);
            results.Results.SelectedIndex = 2;
            await WindowTests.WaitFor(() => !workspace.IsBusy && details.IsVisible);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-file-history");

            // A second list goes on top, and each Back takes one away.
            details.CommitFiles.SelectedIndex = 0;
            await WindowTests.WaitFor(() => !workspace.IsBusy && details.CommitDiff.IsVisible);
            Click(workspace.CommitFileHistory);
            await WindowTests.WaitFor(() => searcher.Asked.Count == 2);
            var second = await Found(workspace);
            Assert.NotSame(results, second);
            Assert.Equal("← Results", second.BackButton.Content);
            Click(second.BackButton);
            await WindowTests.WaitFor(() => !workspace.IsBusy && details.IsVisible);
            Assert.Same(results, history.Top);
            Assert.Equal("Match 3", ((Commit)details.DataContext!).Subject);
            Click(results.BackButton);
            await WindowTests.WaitFor(() => !workspace.IsBusy && details.IsVisible);
            Assert.Equal(3, history.History.SelectedIndex);

            workspace.Nav.SelectedIndex = 0;
            var files = workspace.LocalView.FileList;
            files.SelectedItem = files.Items.OfType<ChangeEntry>().Single(e => e.File.Untracked);
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            Assert.False(workspace.WorkingFileHistory.IsVisible);
            files.SelectedItem = files.Items.OfType<ChangeEntry>().Single(e => e.File.Path == "src/New.cs");
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            Assert.True(workspace.WorkingFileHistory.IsVisible);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-file-history-changes");
            Click(workspace.WorkingFileHistory);
            var working = await Found(workspace);
            Assert.True(history.IsVisible);
            Assert.Equal(1, workspace.Nav.SelectedIndex);
            Assert.Equal("src/Old.cs", searcher.Asked[^1].Query.Path);
            Click(working.BackButton);
            Assert.True(workspace.LocalView.IsVisible);
            Assert.Equal(0, workspace.Nav.SelectedIndex);
            Assert.Equal("src/New.cs", workspace.LocalView.Open!.File.Path);
            Assert.Null(history.Top);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task OffersToSearchAgainWhenTheBranchMoves(ThemePreference theme)
    {
        var (window, workspace, searcher, reader) = await OpenAsync(theme);
        try
        {
            await ShowHistory(window, workspace);
            workspace.HistoryView.HistoryFilter.Text = "x";
            Click(workspace.HistoryView.SearchAll);
            var results = await Found(workspace);
            Assert.True(results.More.IsVisible);

            reader.Head = "33333333";
            workspace.Reload();
            await WindowTests.WaitFor(() => !workspace.IsBusy && results.Model.Moved);
            window.UpdateLayout();
            Assert.True(results.NoticeBar.IsEffectivelyVisible);
            Assert.False(results.More.IsVisible);
            Assert.Equal(200, results.Results.ItemCount);
            WindowTests.Capture(window, $"{theme}-search-moved");
            Run(results.Again);
            await Found(workspace);
            Assert.Equal(["33333333"], searcher.Asked[^1].Query.Tips);
            Assert.False(results.NoticeBar.IsVisible);

            // Git can see the move first, when the next page is asked for.
            searcher.Answer = (query, start, _) => Task.FromResult(query.Tips[0] == "44444444" ? Page(7, 1)
                : new HistorySearchPage([], null) { MovedTo = "44444444" });
            Run(results.More);
            await Found(workspace);
            Assert.True(results.Model.Moved);
            Assert.Equal(200, results.Results.ItemCount);
            Run(results.Again);
            await Found(workspace);
            Assert.Equal("Match 7", Assert.Single(results.Model.Rows).Row.Commit.Subject);

            // Quick jump opens a loaded commit, which needs the plain history.
            workspace.ShowCommit(workspace.LoadedCommits[5]);
            await WindowTests.WaitFor(() => !workspace.IsBusy && workspace.HistoryView.Details.IsVisible);
            Assert.Null(workspace.HistoryView.Top);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ShowsCancelAndFailureInTheList()
    {
        var (window, workspace, searcher, _) = await OpenAsync();
        try
        {
            await ShowHistory(window, workspace);
            searcher.Answer = async (_, _, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                throw new InvalidOperationException();
            };
            workspace.HistoryView.HistoryFilter.Text = "x";
            Click(workspace.HistoryView.SearchAll);
            await WindowTests.WaitFor(() => workspace.HistoryView.Top is HistorySearchView { Model.Searching: true });
            var results = Results(workspace);
            window.UpdateLayout();
            Assert.True(results.CancelSearch.IsEffectivelyVisible);
            Assert.False(workspace.IsBusy); // The rest of the repository stays usable.
            Run(results.CancelSearch);
            await Found(workspace);
            Assert.Equal("The search did not finish.", results.Model.Notice);

            searcher.Answer = (_, _, _) => throw new GitException("Git command failed.", "fatal: bad object");
            Run(results.Again);
            await Found(workspace);
            Assert.Equal("Cannot read the history.", results.Problem.Text);
            Assert.Equal("fatal: bad object", results.Problem.Detail);

            searcher.Answer = (_, _, _) => Task.FromResult(new HistorySearchPage([], null));
            Run(results.Again);
            await Found(workspace);
            Assert.False(results.Problem.IsVisible);
            Assert.True(results.NoMatches.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    // Two commits are compared from the results as they are from the history.
    [AvaloniaFact]
    public async Task ComparesWithAMatch()
    {
        var (window, workspace, _, reader) = await OpenAsync();
        try
        {
            await ShowHistory(window, workspace);
            var history = workspace.HistoryView;
            history.History.SelectedIndex = 0;
            await WindowTests.WaitFor(() => !workspace.IsBusy && history.Details.IsVisible);
            var from = ((Commit)history.Details.DataContext!).Id;
            Click(history.CompareFrom);
            history.HistoryFilter.Text = "x";
            Click(history.SearchAll);
            var results = await Found(workspace);
            Assert.True(history.ComparePrompt.IsEffectivelyVisible);
            results.Results.SelectedIndex = 4;
            await WindowTests.WaitFor(() => !workspace.IsBusy && history.Details.IsVisible);
            Assert.Equal(from, reader.BaseId);
            Assert.Equal("Match 4", ((Commit)history.Details.DataContext!).Subject);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public async Task ALateAnswerNeverReplacesANewerSearch()
    {
        var waiting = new List<(HistoryQuery Query, TaskCompletionSource<HistorySearchPage> Answer, CancellationToken Token)>();
        // Answers even after it was canceled, as Git can when it had just finished.
        Task<HistorySearchPage> Read(HistoryQuery query, int start, CancellationToken token)
        {
            waiting.Add((query, new(), token));
            return waiting[^1].Answer.Task;
        }
        var model = new CommitSearchViewModel(Read, commit => HistoryRow.Create(new(commit, 0, -1, [], []), null, null),
            Id(0), TestContext.Current.CancellationToken);
        var runs = new List<Task>();
        foreach (var text in new[] { "a", "ab", "abc" })
        {
            model.Form.Text = text;
            runs.Add(model.SearchCommand.ExecuteAsync(null));
        }
        Assert.Equal([true, true, false], waiting.Select(w => w.Token.IsCancellationRequested));
        waiting[2].Answer.SetResult(Page(20, 2, 200));
        waiting[0].Answer.SetResult(Page(0, 9));
        waiting[1].Answer.SetException(new IOException());
        await Task.WhenAll(runs);
        Assert.Equal(["Match 20", "Match 21"], model.Rows.Select(r => r.Row.Commit.Subject));
        Assert.Null(model.Problem);
        Assert.False(model.Searching);

        // The same for another page of a search that has been replaced.
        var more = model.MoreCommand.ExecuteAsync(null);
        var next = model.SearchCommand.ExecuteAsync(null);
        waiting[4].Answer.SetResult(Page(40, 1));
        waiting[3].Answer.SetResult(Page(30, 5));
        await Task.WhenAll(more, next);
        Assert.Equal("Match 40", Assert.Single(model.Rows).Row.Commit.Subject);

        // A commit found by its ID is not listed twice.
        var again = model.SearchCommand.ExecuteAsync(null);
        waiting[5].Answer.SetResult(new([Match(1), Match(2), Match(1)], null));
        await again;
        Assert.Equal(2, model.Rows.Count);
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("/etc")]
    [InlineData("a/../../b")]
    public void RefusesAPathOutsideTheRepository(string path)
    {
        var form = new HistorySearchForm { Path = path };
        Assert.Null(form.Build([Id(0)]));
        Assert.StartsWith("Write the path", form.Problem);
        form.Path = "./src/..x";
        Assert.Equal("src/..x", form.Build([Id(0)])!.Path);
        (form.From, form.To) = ("2026-02-02", "2026-02-01");
        Assert.Null(form.Build([Id(0)]));
        form.ClearFiltersCommand.Execute(null);
        form.Text = " one\ntwo ";
        Assert.Equal("one two", form.Build([Id(0)])!.Text);
    }
}
