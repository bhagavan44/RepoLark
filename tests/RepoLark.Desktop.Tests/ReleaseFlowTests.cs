using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class ReleaseFlowTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private sealed class Releases : IReleaseReader
    {
        public Dictionary<string, Func<ReleaseState>> Found { get; } = [];
        public int Reads { get; private set; }

        public Task<ReleaseState> ReleaseStateAsync(Repository repository, Workflow workflow, CancellationToken token)
        {
            Reads++;
            return Task.FromResult(Found[repository.Name]());
        }

        // What each repository lacks on its first stage. One that is not here lacks nothing.
        public Dictionary<string, Func<MissingCheck?>> Lacking { get; } = [];
        public Task<MissingCheck?> MissingCommitsAsync(Repository repository, ReleaseState state, CancellationToken token) =>
            Task.FromResult(Lacking.TryGetValue(repository.Name, out var lacking) ? lacking() : MissingCheck.None);
    }

    private static string Folder(string name) => Path.Combine(Path.GetTempPath(), "RepoLark-tests", name);

    private static PendingChanges Waiting(int count, int days, params string[] subjects) => count == 0
        ? PendingChanges.None
        : new(count, Now.AddDays(-days), Enumerable.Range(0, subjects.Length > 0 ? subjects.Length : count)
            .Select(i => new Commit($"{i + 1:x8}{new string('0', 32)}", [], "Robin", "2026-06-01",
                subjects.Length > 0 ? subjects[i] : $"fix: change {i + 1}")).ToArray());

    private static Workflow Environments(MoveBy moveBy = MoveBy.ReviewRequest) =>
        new("w1", "Test environments", [new("s1", "dev", 14), new("s2", "qa", 7), new("s3", "main", 14)])
            { MoveBy = moveBy, Release = new(true, ReleaseSettings.DefaultTagFormat) };

    private static readonly Workflow Trunk =
        new("w2", "Trunk", [new("s1", "main", 14)]) { Release = new(true, ReleaseSettings.DefaultTagFormat) };

    private static StageWaiting Stage(Workflow workflow, int index, string? next, PendingChanges? changes,
        bool missing = false) => new(workflow.Stages[index], missing ? null : workflow.Stages[index].Branch, next, changes)
    {
        Tip = missing ? null : new string((char)('a' + index), 40),
        NextTip = next == null ? null : new string('e', 40)
    };

    private static Unreleased Since(string? tag, int daysAgo, PendingChanges changes, VersionBump bump = VersionBump.Patch) =>
        new(tag == null ? null : new(tag, TagFormat.Read(ReleaseSettings.DefaultTagFormat, tag)!, Now.AddDays(-daysAgo)),
            changes, bump);

    private static Releases Sample(Workflow environments)
    {
        var releases = new Releases();
        releases.Found["Orchard"] = () => new("origin",
        [
            Stage(environments, 0, "qa", Waiting(5, 2)),
            Stage(environments, 1, "main", Waiting(4, 16, "feat: remember the filter", "fix: retry once", "chore: tidy", "docs: describe it")),
            Stage(environments, 2, null, null)
        ], Since("v2.3.0", 7, PendingChanges.None)) { Web = WebRemote.FromUrl("git@github.com:acme/orchard.git") };
        releases.Found["Meadow"] = () => new("origin",
        [
            Stage(environments, 0, "main", PendingChanges.None),
            Stage(environments, 1, null, null, missing: true),
            Stage(environments, 2, null, null)
        ], Since("v1.18.0", 21, Waiting(2, 9, "feat: show the server message", "fix: round totals"), VersionBump.Minor))
        { Web = WebRemote.FromUrl("https://gitlab.com/acme/meadow.git") };
        releases.Found["Valley"] = () => throw new GitException("Git command failed.", "fatal: unable to read 1234abcd");
        releases.Found["Brook"] = () => new("origin", [Stage(Trunk, 0, null, null)], Since(null, 0, Waiting(3, 0)));
        return releases;
    }

    private static MainWindow Open(Releases releases, Workflow environments, ThemePreference theme = ThemePreference.Light,
        int width = 1440, int height = 1110, List<Uri>? opened = null, List<string>? copied = null,
        RemoteWorkTests.Sync? sync = null, WindowTests.Reader? reader = null, SettingsStore? settings = null)
    {
        string[] names = ["Orchard", "Meadow", "Valley", "Brook", "Docs"];
        var store = new Store
        {
            State = new() { Repositories = [.. names.Select(name => new SavedRepository(Folder(name), false, default))] }
        };
        settings ??= new();
        settings.State = settings.State with
        {
            Theme = theme,
            Workflows = new([new(Folder("Orchard"), "w1"), new(Folder("Meadow"), "w1"),
                new(Folder("Valley"), "w1"), new(Folder("Brook"), "w2")])
        };
        var window = new MainWindow(reader ?? new WindowTests.Reader(), store, settings,
            workflows: new WorkflowScreenTests.Workflows { State = [environments, Trunk] })
        {
            Width = width, Height = height, ReleaseReader = releases, RemoteSync = sync ?? new RemoteWorkTests.Sync()
        };
        window.Releases.Now = () => Now;
        window.Releases.OpenLink = link =>
        {
            opened?.Add(link);
            return Task.FromResult(true);
        };
        window.Releases.CopyToClipboard = text =>
        {
            copied?.Add(text);
            return Task.CompletedTask;
        };
        window.Show();
        window.Home.Pages.SelectedIndex = 1;
        window.UpdateLayout();
        return window;
    }

    private static T[] All<T>(Visual root) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Where(control => control.IsEffectivelyVisible).ToArray();

    private static void Click(MainWindow window, Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
    }

    private static ReleaseRow Row(MainWindow window, string name) =>
        window.Releases.Groups.SelectMany(group => group.Rows).Single(row => row.Item.Name == name);

    private static string Cells(MainWindow window, string name) => string.Join(" | ", Row(window, name).Cells.Skip(1)
        .Select(cell => cell switch
        {
            CountCell { HasCount: true } count => $"{count.Label}, {count.Age}" + (count.IsLate ? " (late)" : ""),
            CountCell count => count.Text,
            LastCell last => $"{last.Version} {last.When}".Trim(),
            ErrorCell error => $"{error.Message} {error.First}",
            _ => "?"
        }));

    private static Button Count(MainWindow window, string repository, int column) => All<Button>(window.ReleaseFlow)
        .Single(b => b.DataContext is CountCell cell && cell.Item.Name == repository && cell.Column == column);

    // Rows that were rebuilt have once been laid out with their text no wider than nothing.
    private static void CountsAreReadable(MainWindow window)
    {
        var texts = All<Button>(window.ReleaseFlow).Where(button => button.DataContext is CountCell)
            .SelectMany(button => button.GetVisualDescendants().OfType<TextBlock>()).ToArray();
        Assert.NotEmpty(texts);
        Assert.All(texts, text => Assert.True(text.Bounds.Width > 20, $"{text.Text} is {text.Bounds.Width} wide"));
    }

    private static async Task Loaded(MainWindow window)
    {
        await WindowTests.WaitFor(() => window.StatusBar.Message.Text?.StartsWith("Compared", StringComparison.Ordinal) == true);
        window.UpdateLayout();
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ShowsWhatWaitsAtEachStageAndOffersTheNextStep(ThemePreference theme)
    {
        List<Uri> opened = [];
        List<string> copied = [];
        var environments = Environments();
        var window = Open(Sample(environments), environments, theme, opened: opened, copied: copied);
        try
        {
            var page = window.ReleaseFlow;
            Assert.True(page.IsVisible);
            Assert.False(window.Home.IsVisible);
            await Loaded(window);
            Assert.Equal("Compared as of each repository's last fetch", window.StatusBar.Message.Text);

            var groups = window.Releases.Groups;
            Assert.Equal(["Test environments", "Trunk"], window.Releases.Tabs.Select(tab => tab.Name));
            Assert.Equal([3, 1], window.Releases.Tabs.Select(tab => tab.Count));
            Assert.Equal("Test environments", Assert.Single(groups).Name);
            Assert.Equal(["Repository", "Waiting on dev", "Waiting on qa", "Unreleased on main", "Last release"],
                groups[0].Header.Select(h => h.Text));
            Assert.Equal(["dev", "qa", "main", "release"], groups[0].Path.Select(step => step.Name));
            Assert.Equal(["Meadow", "Orchard", "Valley"], groups[0].Rows.Select(row => row.Item.Name));
            Assert.Equal("5 for qa, 2 days | 4 for main, Waiting 16 days (late) | All released | v2.3.0 1 week ago",
                Cells(window, "Orchard"));
            Assert.Equal("Nothing | No branch | 2 unreleased, 9 days | v1.18.0 3 weeks ago", Cells(window, "Meadow"));
            Assert.Equal("Cannot compare this repository. fatal: unable to read 1234abcd", Cells(window, "Valley"));
            Assert.Equal("1 repository without a workflow.", window.Releases.LooseTitle);
            Assert.Equal("Docs", window.Releases.LooseNames);
            Assert.Equal([3, 1, 0], window.Releases.Filters.Select(f => f.Count));

            var panel = window.ReleaseFlow;
            Assert.True(panel.NoPick.IsVisible);
            Click(window, Count(window, "Orchard", 1));
            Assert.Equal("Orchard: 4 commits waiting", panel.DetailTitle.Text);
            Assert.Equal(("qa", "main"), (panel.DetailFrom.Text, panel.DetailTo.Text));
            Assert.Equal("The oldest has waited 16 days. This stage is flagged after 7.", panel.Hint.Text);
            Assert.Equal("Create pull request", panel.Act.Content);
            WindowTests.Capture(window, $"{theme}-release-flow");
            Click(window, panel.Act);
            Assert.Equal("https://github.com/acme/orchard/compare/main...qa?expand=1", Assert.Single(opened).AbsoluteUri);
            Click(window, panel.Copy);
            Assert.Equal("- feat: remember the filter (00000001)\n- fix: retry once (00000002)\n- chore: tidy (00000003)\n"
                + "- docs: describe it (00000004)", Assert.Single(copied));
            Assert.Equal("Copied 4 commits.", panel.Note.Text);

            Click(window, Count(window, "Meadow", 2));
            Assert.Equal("Meadow: 2 commits waiting", panel.DetailTitle.Text);
            Assert.Equal(("main", "v1.19.0"), (panel.DetailFrom.Text, panel.DetailTo.Text));
            Assert.Equal("v1.19.0 is suggested because the list includes a feat commit. "
                + "On GitLab, check that the tag is made from main.", panel.Hint.Text);
            Assert.Equal("Draft release v1.19.0", panel.Act.Content);
            Assert.False(panel.Note.IsVisible);
            Click(window, panel.Act);
            Assert.Equal("https://gitlab.com/acme/meadow/-/releases/new?tag_name=v1.19.0", opened[^1].AbsoluteUri);

            // A remote with no page to open still has its list.
            panel.WorkflowTabs.SelectedIndex = 1;
            window.UpdateLayout();
            Assert.Null(window.Releases.Details);
            Assert.Equal("Trunk", Assert.Single(window.Releases.Groups).Name);
            Assert.Equal([1, 0, 0], window.Releases.Filters.Select(f => f.Count));
            Assert.Equal("3 unreleased, Today | No release yet", Cells(window, "Brook"));
            Click(window, Count(window, "Brook", 0));
            Assert.False(panel.Act.IsVisible);
            Assert.True(panel.Copy.IsVisible);
            Assert.Contains("The remote is not a web address, so copy the list.", panel.Hint.Text);

            panel.Filters.SelectedIndex = 1;
            Assert.Empty(window.Releases.Groups);
            panel.WorkflowTabs.SelectedIndex = 0;
            Assert.Equal(0, panel.Filters.SelectedIndex);
            panel.Filters.SelectedIndex = 1;
            window.UpdateLayout();
            Assert.Equal("Orchard", Assert.Single(Assert.Single(window.Releases.Groups).Rows).Item.Name);
            Assert.Equal([3, 1, 0], window.Releases.Filters.Select(f => f.Count));
            Assert.Equal(1, panel.Filters.SelectedIndex);
            panel.Filters.SelectedIndex = 0;
            window.UpdateLayout();
            Assert.Single(window.Releases.Groups);

            // Back to the list, and the same page again the next time.
            panel.Pages.SelectedIndex = 0;
            window.UpdateLayout();
            Assert.True(window.Home.IsVisible);
            Assert.False(panel.IsVisible);
            Assert.Equal(0, window.Home.Pages.SelectedIndex);
            window.Home.Pages.SelectedIndex = 1;
            Assert.True(panel.IsVisible);
            window.Shell.OpenSettings();
            window.Shell.ShowHome();
            Assert.True(panel.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FourWorkflowsShareOneTableAndSelectionSurvivesAReorder()
    {
        var environments = Environments();
        var window = Open(Sample(environments), environments);
        try
        {
            await Loaded(window);
            var state = window.Shell.State;
            var staging = environments with { Id = "w3", Name = "Staging" };
            var hotfix = environments with { Id = "w4", Name = "Hotfixes" };
            state.SetWorkflows([environments, Trunk, staging, hotfix]);
            state.Assign(state.Repositories.Single(item => item.Name == "Meadow"), staging.Id);
            state.Assign(state.Repositories.Single(item => item.Name == "Valley"), hotfix.Id);
            var board = window.Releases;
            await board.LoadAsync();
            var page = window.ReleaseFlow;
            window.UpdateLayout();
            Assert.Equal(4, page.WorkflowTabs.ItemCount);
            WindowTests.Capture(window, "Light-release-flow-four");
            for (var i = 0; i < board.Tabs.Count; i++)
            {
                page.WorkflowTabs.SelectedIndex = i;
                window.UpdateLayout();
                Assert.Equal(board.Tabs[i].Id, Assert.Single(board.Groups).Id);
                Assert.Single(All<Button>(page), b => b.DataContext is ReleaseRow);
            }
            state.SetWorkflows([hotfix, environments, Trunk, staging]);
            await board.LoadAsync();
            Assert.Equal(0, page.WorkflowTabs.SelectedIndex);
            Assert.Equal(hotfix.Id, Assert.Single(board.Groups).Id);
            state.SetWorkflows([environments, Trunk, staging]);
            await board.LoadAsync();
            Assert.Equal(environments.Id, Assert.Single(board.Groups).Id);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FetchRefreshesTheChosenRepositoryAndKeepsItsWorkflow()
    {
        var environments = Environments();
        var releases = Sample(environments);
        var sync = new RemoteWorkTests.Sync { Wait = new() };
        sync.OnFetch = () => releases.Found["Brook"] = () =>
            new("origin", [Stage(Trunk, 0, null, null)], Since(null, 0, Waiting(6, 0)));
        var window = Open(releases, environments, sync: sync);
        try
        {
            await Loaded(window);
            var page = window.ReleaseFlow;
            page.WorkflowTabs.SelectedIndex = 1;
            window.UpdateLayout();
            Button Fetch() => All<Button>(page).Single(b => b.DataContext is ReleaseRow);
            var reads = releases.Reads;
            Click(window, Fetch());
            Assert.True(((ReleaseRow)Fetch().DataContext!).Fetching);
            Assert.Contains("Brook", window.StatusBar.Message.Text);
            sync.Wait.SetResult();
            await WindowTests.WaitFor(() => window.Releases.IsIdle);
            window.UpdateLayout();
            Assert.Equal("Fetched Brook from origin.", window.StatusBar.Message.Text);
            Assert.Equal("Brook origin", Assert.Single(sync.RemotesFetched));
            Assert.Empty(sync.Fetches);
            Assert.Equal(reads + 1, releases.Reads);
            Assert.Equal(1, page.WorkflowTabs.SelectedIndex);
            Assert.StartsWith("6 unreleased", Cells(window, "Brook"));
            sync.SignIn = "Brook";
            Click(window, Fetch());
            await WindowTests.WaitFor(() => window.Releases.FetchProblem != null);
            Assert.Contains("Brook: Sign-in is needed.", window.Releases.FetchProblem);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FetchAllFetchesEveryRepositoryOfTheOpenWorkflowAndSaysWhichFailed()
    {
        var environments = Environments();
        var releases = Sample(environments);
        var sync = new RemoteWorkTests.Sync { Wait = new() };
        var window = Open(releases, environments, sync: sync);
        try
        {
            await Loaded(window);
            var page = window.ReleaseFlow;
            Assert.True(page.FetchAll.IsEnabled);
            page.FetchAll.Focus();
            Click(window, page.FetchAll);
            // Valley cannot be compared, so it has no remote to fetch. Brook is on the other tab.
            Assert.Equal(["Meadow origin", "Orchard origin"], sync.RemotesFetched.Order());
            Assert.False(sync.LastInteractive);
            Assert.Equal("Stop", window.Releases.FetchAllText);
            Assert.Equal("Fetching 2 repositories… 0 fetched", window.StatusBar.Message.Text);
            Assert.True(Row(window, "Orchard").Fetching);
            WindowTests.Capture(window, "Light-release-fetch-all");
            // It stays there to stop the fetch, also when a filter leaves no row.
            Assert.True(page.FetchAll.IsFocused);
            window.Releases.FilterIndex = 2;
            window.UpdateLayout();
            Assert.Empty(window.Releases.Groups);
            Assert.True(page.FetchAll.IsEffectivelyVisible && page.FetchAll.IsEffectivelyEnabled);
            window.Releases.FilterIndex = 0;

            sync.Wait.SetResult();
            await WindowTests.WaitFor(() => window.Releases.IsIdle);
            Assert.Equal("Fetched 2 repositories.", window.StatusBar.Message.Text);
            Assert.Equal("Fetch all", window.Releases.FetchAllText);
            Assert.False(Row(window, "Orchard").Fetching);
            Assert.Null(window.Releases.FetchProblem);
            Assert.Empty(sync.Fetches);

            sync.SignIn = "Orchard";
            Click(window, page.FetchAll);
            await WindowTests.WaitFor(() => window.Releases.IsIdle);
            Assert.Equal("Fetched 1 of 2 repositories.", window.StatusBar.Message.Text);
            Assert.Equal("Orchard: Sign-in is needed.", window.Releases.FetchProblem);
            Assert.True(window.Shell.State.Repositories.Single(item => item.Name == "Orchard").SignInNeeded);

            sync.RemotesFetched.Clear();
            page.WorkflowTabs.SelectedIndex = 1;
            window.UpdateLayout();
            Click(window, page.FetchAll);
            await WindowTests.WaitFor(() => window.Releases.IsIdle);
            Assert.Equal(["Brook origin"], sync.RemotesFetched);
            Assert.Equal("Fetched 1 repository.", window.StatusBar.Message.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FetchAllCanBeStopped()
    {
        var environments = Environments();
        var sync = new RemoteWorkTests.Sync { Wait = new() };
        var window = Open(Sample(environments), environments, sync: sync);
        try
        {
            await Loaded(window);
            Click(window, window.ReleaseFlow.FetchAll);
            Click(window, window.ReleaseFlow.FetchAll);
            await WindowTests.WaitFor(() => window.Releases.IsIdle);
            Assert.Equal("Fetch stopped.", window.Releases.FetchProblem);
            Assert.Equal("Fetched 0 of 2 repositories.", window.StatusBar.Message.Text);
            Assert.True(window.ReleaseFlow.FetchAll.IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    private static readonly string Hotfix = new('1', 40), OnQa = new('2', 40);

    private static MissingCommit Missing(string id, int stage, string subject) =>
        new(new(id, ["0"], "Robin", "2026-06-01", subject), stage);

    // Orchard has one commit on qa and one on main that dev lacks.
    private static Releases Lacking(Workflow environments)
    {
        var releases = Sample(environments);
        releases.Lacking["Orchard"] = () => new(
            [Missing(OnQa, 1, "fix: stop retrying requests that already succeeded"), Missing(Hotfix, 2, "fix: hotfix")], true);
        return releases;
    }

    private static Button Flag(MainWindow window, string repository) => All<Button>(window.ReleaseFlow)
        .Single(button => button.DataContext is NameCell cell && cell.Name == repository);

    private static Button Skip(MainWindow window) => All<Button>(window.ReleaseFlow.Commits)
        .Single(button => button.DataContext is PendingRow);

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task MissingCommitsAreFlaggedListedAndCanBeMarkedNotNeeded(ThemePreference theme)
    {
        List<Uri> opened = [];
        var environments = Environments();
        var settings = new SettingsStore();
        var window = Open(Lacking(environments), environments, theme, opened: opened, settings: settings);
        try
        {
            await Loaded(window);
            var panel = window.ReleaseFlow;
            Assert.Equal([3, 1, 1], window.Releases.Filters.Select(f => f.Count));
            Assert.Equal("2 commits not on dev", ((NameCell)Flag(window, "Orchard").DataContext!).Flag);
            panel.Filters.SelectedIndex = 2;
            window.UpdateLayout();
            Assert.Equal("Orchard", Assert.Single(Assert.Single(window.Releases.Groups).Rows).Item.Name);
            panel.Filters.SelectedIndex = 0;
            window.UpdateLayout();

            Click(window, Flag(window, "Orchard"));
            Assert.Equal("Orchard: 1 commit not on dev", panel.DetailTitle.Text);
            Assert.Equal(("qa", "dev"), (panel.DetailFrom.Text, panel.DetailTo.Text));
            Assert.Equal("This change was made on qa and never reached dev, so a later release could undo it. "
                + "Merge qa into dev to keep it.", panel.Hint.Text);
            Assert.Equal("Create pull request", panel.Act.Content);
            Assert.True(panel.Pick.IsVisible);
            Assert.False(panel.Copy.IsVisible);
            Assert.Contains("1 more is on main.", All<TextBlock>(panel.Panel).Select(text => text.Text));
            WindowTests.Capture(window, $"{theme}-release-missing");
            Click(window, panel.Act);
            Assert.Equal("https://github.com/acme/orchard/compare/dev...qa?expand=1", Assert.Single(opened).AbsoluteUri);

            // Marked as not needed, it goes, and the next stage's commits take its place.
            Click(window, Skip(window));
            Assert.Equal(("main", "dev"), (panel.DetailFrom.Text, panel.DetailTo.Text));
            Assert.Equal($"Marked {OnQa[..7]} as not needed on dev.", panel.Note.Text);
            Assert.Equal(new NotNeededCommit(Folder("Orchard"), OnQa), Assert.Single(settings.State.NotNeeded));
            Assert.Equal("1 commit not on dev", ((NameCell)Flag(window, "Orchard").DataContext!).Flag);

            Click(window, Skip(window));
            Assert.Equal("Orchard: nothing missing", panel.DetailTitle.Text);
            Assert.False(panel.Act.IsVisible);
            Assert.False(panel.Pick.IsVisible);
            Assert.Equal([3, 1, 0], window.Releases.Filters.Select(f => f.Count));

            Click(window, panel.UndoSkip);
            Assert.False(panel.UndoSkip.IsVisible);
            Assert.False(panel.Note.IsVisible);
            Assert.Equal("Orchard: 1 commit not on dev", panel.DetailTitle.Text);
            Assert.Equal(new NotNeededCommit(Folder("Orchard"), OnQa), Assert.Single(settings.State.NotNeeded));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task MergingBackAsksFirst()
    {
        var environments = Environments(MoveBy.DirectMerge);
        var sync = new RemoteWorkTests.Sync();
        var window = Open(Lacking(environments), environments, height: 900, sync: sync);
        try
        {
            await Loaded(window);
            var panel = window.ReleaseFlow;
            Click(window, Flag(window, "Orchard"));
            Assert.Equal("Merge into dev", panel.Act.Content);
            Click(window, panel.Act);
            await WindowTests.WaitFor(() => window.Releases.IsIdle && panel.Question.IsVisible);
            Assert.Equal("Merge qa into dev and push? Everything on qa that dev lacks will move, "
                + "including the commit listed above. qa is kept.", panel.QuestionText.Text);
            Assert.False(panel.Pick.IsVisible);
            Assert.Empty(sync.Merges);

            Click(window, panel.Confirm);
            await WindowTests.WaitFor(() => window.Releases.IsIdle && panel.Note.Text == "Merged qa into dev and pushed.");
            Assert.Equal(new StageMerge("origin", "qa", new string('b', 40), "dev", new string('a', 40)),
                Assert.Single(sync.Merges));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task CherryPickMakesANewBranchInTheRepositorysTab(ThemePreference theme)
    {
        var environments = Environments();
        // With its files given, the fake reads the same clean repository every time.
        var reader = new WindowTests.Reader { Files = [] };
        var window = Open(Lacking(environments), environments, theme, height: 900, reader: reader);
        try
        {
            await Loaded(window);
            var panel = window.ReleaseFlow;
            Click(window, Flag(window, "Orchard"));
            Click(window, panel.Pick);
            Assert.True(panel.PickForm.IsVisible);
            Assert.False(panel.Act.IsVisible);
            Assert.False(panel.Pick.IsVisible);
            Assert.Equal($"cherry-pick/{OnQa[..7]}", panel.BranchName.Text);
            Assert.Equal("Creates it from dev, switches Orchard to it and applies the commit. Nothing is pushed.",
                panel.PickText.Text);
            WindowTests.Capture(window, $"{theme}-release-pick");

            // A stage's name would put the commit straight on the stage.
            panel.BranchName.Text = "main";
            Click(window, panel.ConfirmPick);
            Assert.Equal("main is a stage. Pick a new branch name.", panel.NameProblem.Text);
            panel.BranchName.Text = "a..b";
            Click(window, panel.ConfirmPick);
            Assert.Equal("Git does not allow a branch with that name.", panel.NameProblem.Text);
            Click(window, panel.CancelPick);
            Assert.False(panel.PickForm.IsVisible);
            Assert.Empty(reader.Writes);

            Click(window, panel.Pick);
            panel.BranchName.Text = "fix/hotfix";
            Click(window, panel.ConfirmPick);
            await WindowTests.WaitFor(() => window.ActiveView?.Workspace is { IsBusy: false, BarText.Text: { Length: > 0 } });
            var workspace = window.ActiveView!.Workspace;
            Assert.Equal($"pick {OnQa[..8]} onto fix/hotfix from aaaaaaaa", Assert.Single(reader.Writes));
            Assert.Equal("Created fix/hotfix with 1 commit, and switched to it.", workspace.BarText.Text);
            workspace.BarAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WindowTests.WaitFor(() => reader.Writes.Count == 2);
            Assert.Equal("create undone fix/hotfix", reader.Writes[^1]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ACheckThatFailsOrCannotRunIsSaidSo()
    {
        var environments = Environments();
        var releases = Sample(environments);
        releases.Lacking["Orchard"] = () => throw new GitException("Git command failed.", "fatal: missing blob");
        releases.Lacking["Meadow"] = () => null;
        var window = Open(releases, environments);
        try
        {
            await Loaded(window);
            var texts = All<TextBlock>(window.ReleaseFlow.Groups).Select(text => text.Text).ToArray();
            Assert.Single(texts, "Cannot check for missing commits.");
            // The counts are still there.
            Assert.StartsWith("5 for qa, 2 days |", Cells(window, "Orchard"));
            window.ReleaseFlow.Filters.SelectedIndex = 2;
            window.UpdateLayout();
            Assert.Equal("Missing commits are not checked with this Git. Settings > Git says which version is needed.",
                window.ReleaseFlow.EmptyMessage.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ADirectMergePushesNothingUntilItIsConfirmed(ThemePreference theme)
    {
        var environments = Environments(MoveBy.DirectMerge);
        var sync = new RemoteWorkTests.Sync();
        var releases = Sample(environments);
        var window = Open(releases, environments, theme, width: 1440, height: 900, sync: sync);
        try
        {
            await Loaded(window);
            var panel = window.ReleaseFlow;
            Click(window, Count(window, "Orchard", 1));
            Assert.Equal("Merge into main", panel.Act.Content);
            Assert.False(panel.Question.IsVisible);

            Click(window, panel.Act);
            await WindowTests.WaitFor(() => window.Releases.IsIdle && panel.Question.IsVisible);
            window.UpdateLayout();
            Assert.Equal(["Orchard origin"], sync.RemotesFetched);
            Assert.Equal("Merge qa into main and push? The 4 commits listed above will move, with any merge commits. qa is kept.",
                panel.QuestionText.Text);
            Assert.False(panel.Act.IsVisible);
            Assert.Empty(sync.Merges);
            CountsAreReadable(window);
            WindowTests.Capture(window, $"{theme}-release-merge");

            Click(window, panel.CancelMerge);
            Assert.False(panel.Question.IsVisible);
            Assert.True(panel.Act.IsVisible);
            Assert.Empty(sync.Merges);

            // Selecting something else drops the question.
            Click(window, panel.Act);
            await WindowTests.WaitFor(() => panel.Question.IsVisible);
            Click(window, Count(window, "Orchard", 0));
            Assert.False(panel.Question.IsVisible);
            Assert.Empty(sync.Merges);

            Click(window, Count(window, "Orchard", 1));
            Click(window, panel.Act);
            await WindowTests.WaitFor(() => panel.Question.IsVisible);
            sync.Merge = _ => throw new RefusedException("qa and main conflict in a.cs. Nothing was merged or pushed.");
            Click(window, panel.Confirm);
            await WindowTests.WaitFor(() => window.Releases.IsIdle);
            window.UpdateLayout();
            Assert.Equal("qa and main conflict in a.cs. Nothing was merged or pushed.", panel.Problem.Text);
            Assert.Single(sync.Merges);

            sync.Merge = _ => Task.FromResult(false);
            Click(window, panel.Act);
            await WindowTests.WaitFor(() => panel.Question.IsVisible);
            Assert.Null(panel.Problem.Text);
            Click(window, panel.Confirm);
            await WindowTests.WaitFor(() => window.Releases.IsIdle && panel.Note.Text?.Contains("changed since") == true);

            // It goes through, and the count is gone when read again.
            var orchard = releases.Found["Orchard"];
            sync.Merge = _ =>
            {
                releases.Found["Orchard"] = () =>
                {
                    var before = orchard();
                    return before with
                    {
                        Stages = [before.Stages[0], before.Stages[1] with { Changes = PendingChanges.None }, before.Stages[2]]
                    };
                };
                return Task.FromResult(true);
            };
            Click(window, panel.Act);
            await WindowTests.WaitFor(() => panel.Question.IsVisible);
            Click(window, panel.Confirm);
            await WindowTests.WaitFor(() => window.Releases.IsIdle && panel.Note.Text == "Merged qa into main and pushed.");
            window.UpdateLayout();
            Assert.Equal("Orchard: nothing waiting", panel.DetailTitle.Text);
            Assert.False(panel.Act.IsVisible);
            Assert.Equal(new StageMerge("origin", "qa", new string('b', 40), "main", new string('e', 40)), sync.Merges[^1]);
            Assert.StartsWith("5 for qa, 2 days | Nothing |", Cells(window, "Orchard"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task InASmallWindowTheDetailsGoUnderAndEditShowsTheWorkflow()
    {
        var environments = Environments();
        var window = Open(Sample(environments), environments, width: 960, height: 600);
        try
        {
            await Loaded(window);
            var page = window.ReleaseFlow;
            Assert.Equal(1, Grid.GetRow(page.Aside));
            Click(window, Count(window, "Orchard", 1));
            WindowTests.Capture(window, "Light-release-flow-small");

            page.WorkflowTabs.SelectedIndex = 1;
            window.UpdateLayout();
            Click(window, page.EditWorkflow);
            Assert.True(window.Workflows.IsVisible);
            Assert.Equal("Trunk", ((WorkflowSetupViewModel)window.Workflows.DataContext!).Selected!.Name);
            Click(window, window.Workflows.Done);
            Assert.True(page.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ATableWithManyStagesScrollsSideways()
    {
        string[] branches = ["dev", "test", "qa", "uat", "main"];
        var workflow = Environments() with
        {
            Stages = branches.Select((branch, i) => new Stage($"s{i}", branch, 14)).ToList()
        };
        var releases = Sample(workflow);
        releases.Found["Orchard"] = () => new("origin",
            branches.Select((_, i) => Stage(workflow, i, i < 4 ? branches[i + 1] : null,
                i < 4 ? Waiting(i + 1, 2) : null)).ToList(),
            Since("v2.3.0", 7, Waiting(1, 1)));
        releases.Found["Meadow"] = releases.Found["Orchard"];
        var window = Open(releases, workflow, width: 960, height: 600);
        try
        {
            await Loaded(window);
            var table = All<ScrollViewer>(window.ReleaseFlow.Groups)
                .First(s => s.DataContext is ReleaseGroup { Name: "Test environments" });
            Assert.Equal(360 + 5 * 130, table.Extent.Width, 1d);
            Assert.True(table.Extent.Width > table.Viewport.Width);
            CountsAreReadable(window);
            WindowTests.Capture(window, "Light-release-flow-many");

            // With room for it, it stops scrolling.
            window.Width = 1800;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(table.Viewport.Width > 980, $"window {window.Bounds.Width}, table {table.Viewport.Width}");
            Assert.Equal(table.Viewport.Width, table.Extent.Width, 1d);
            CountsAreReadable(window);
        }
        finally
        {
            window.Close();
        }
    }
}
