using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;
using RepoLark.Desktop;
using RepoLark.Git;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop.Tests;

public sealed class RepositoryOrganizationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-organize-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        // Git leaves its objects read-only.
        foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories)) file.Attributes = FileAttributes.Normal;
        TestFolder.Delete(_root);
    }

    // Enough of a repository to be located and trusted. No Git runs in it: these tests use a fake reader.
    private string Fake(string name)
    {
        var folder = Path.Combine(_root.FullName, name);
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(folder, ".git")).FullName, "HEAD"), "ref: refs/heads/main\n");
        return folder;
    }

    private static SavedRepository Saved(string path, string? group = null, bool pinned = false) =>
        new(path, pinned, DateTimeOffset.UnixEpoch, Target: RepositoryInspector.Locate(path), Group: group);

    private static void Git(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private static string[] Rows(MainWindow window) =>
        window.Home.List.Items.Cast<RepositoryItem>().Select(r => r.Name).ToArray();

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public async Task DisplayNameSurvivesRestartAndCanReturnToTheFolderName()
    {
        var path = Fake("atlas");
        var database = Path.Combine(_root.FullName, "workspace.db");
        var store = await SqliteWorkspaceStore.OpenAsync(database, Token);
        await store.SaveAsync(new WorkspaceState { Repositories = [Saved(path), Saved(Fake("birch"))] });
        var window = new MainWindow(new WindowTests.Reader { Files = [] }, store);
        window.Show();
        try
        {
            var home = window.Home;
            var state = window.Shell.State;
            var item = state.Get(path);
            window.UpdateLayout();
            var more = home.List.GetVisualDescendants().OfType<Button>()
                .Single(button => button.DataContext == item && button.Flyout is MenuFlyout);
            var menu = (MenuFlyout)more.Flyout!;
            menu.ShowAt(more);
            menu.Items.OfType<MenuItem>().Single(action => action.Header as string == "Rename…")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Hide();
            Assert.Equal("atlas", home.DisplayNameBox.Text);
            home.DisplayNameBox.Text = " ";
            Click(home.RenameSave);
            Assert.True(home.RenamePanel.IsVisible);
            home.DisplayNameBox.Text = "  Atlas API  ";
            Click(home.RenameSave);
            Assert.False(home.RenamePanel.IsVisible);
            Assert.Equal("atlas", item.Repository.Name);
            window.Shell.AllRepositories.Query = "API";
            Assert.Equal(["Atlas API"], Rows(window));
            await store.FlushAsync();
            var reopened = new AppState(await SqliteWorkspaceStore.OpenAsync(database, Token));
            Assert.Equal("Atlas API", reopened.Get(path).Name);

            home.OpenRename(item);
            WindowTests.Capture(window, "rename-repository");
            Click(home.RenameReset);
            Assert.Empty(Rows(window));
            Assert.Equal("atlas", item.Name);
            await store.FlushAsync();
            Assert.Null((await SqliteWorkspaceStore.OpenAsync(database, Token)).Load().Repositories[0].DisplayName);

            state.Rename(item, "birch");
            Assert.NotEqual(item.ActionName, state.Repositories[1].ActionName);
            state.Rename(item, null);
            Assert.All(state.Repositories, entry => Assert.Null(entry.Location));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FiftyProjectsShowEveryDirtyOneAfterARestartAndKeepTheirFiltersAcrossATab()
    {
        var paths = Enumerable.Range(0, 50).Select(i => Path.Combine(_root.FullName, $"project-{i:00}")).ToArray();
        foreach (var path in paths)
            Git(Directory.CreateDirectory(path).FullName, "init", "--quiet", "--template=", "--initial-branch=main");
        var dirty = paths.Where((_, i) => i % 7 == 0).ToArray();
        foreach (var path in dirty) File.WriteAllText(Path.Combine(path, "note.txt"), "new\n");
        Git(dirty[0], "add", "note.txt");
        var database = Path.Combine(_root.FullName, "workspace.db");
        var store = await SqliteWorkspaceStore.OpenAsync(database, Token);
        await store.SaveAsync(new WorkspaceState
        {
            Repositories = [.. paths.Select((path, i) => Saved(path, i < 20 ? "Work" : null))]
        });

        for (var run = 0; run < 2; run++)
        {
            store = await SqliteWorkspaceStore.OpenAsync(database, Token);
            if (run == 1) Assert.All(store.Load().Repositories, r => Assert.NotNull(r.CheckedAt));
            var window = new MainWindow(new GitReader(GitReader.Discover()!), store);
            window.Show();
            var home = window.Home;
            var all = window.Shell.AllRepositories;
            for (var i = 0; i < 3000 && window.Shell.State.Repositories.Any(r => r.Status == null); i++)
                await Task.Delay(10, Token);
            Assert.All(window.Shell.State.Repositories, r => Assert.Null(r.Problem));

            home.Filters.SelectedIndex = 2; // Uncommitted
            Assert.Equal(dirty.Select(Path.GetFileName).Order(), Rows(window).Order());
            var staged = window.Shell.State.Get(dirty[0]);
            Assert.Equal(("1 file", "1 staged"), (staged.FilesText, staged.ChangeCounts));
            Assert.Equal("1 untracked", window.Shell.State.Get(dirty[1]).ChangeCounts);

            home.Group.SelectedItem = all.Groups.Single(g => g.Name == "Work");
            home.Search.Text = "project-1";
            Assert.Equal(["project-14"], Rows(window));
            window.UpdateLayout();
            WindowTests.Capture(window, "organize-filtered");

            window.OpenFolder(paths[14]);
            await WindowTests.WaitFor(() => window.ActiveView?.Workspace.IsBusy == false);
            window.Shell.ShowHome();
            Assert.Equal(["project-14"], Rows(window));
            Assert.Equal(("Work", "Uncommitted", "project-1"), (all.Group!.Name, all.Filter.Label, all.Query));
            window.Shell.Close(window.Shell.Tabs[1]);
            window.Close();
            await store.FlushAsync();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task LocateAsksForTrustAgainAndForgetCleansUpTabsAndGroups(ThemePreference theme)
    {
        var atlas = Fake("atlas");
        var birch = Fake("birch");
        var store = new Store
        {
            State = new()
            {
                Repositories = [Saved(atlas, "Work", pinned: true), Saved(birch, "Personal")],
                OpenTabs = [atlas, birch]
            }
        };
        // One moves away. The other is replaced: its .git now leads elsewhere.
        var moved = Path.Combine(_root.FullName, "atlas-moved");
        Directory.Move(atlas, moved);
        var elsewhere = Path.Combine(Fake("other"), ".git");
        Directory.Delete(Path.Combine(birch, ".git"), recursive: true);
        File.WriteAllText(Path.Combine(birch, ".git"), "gitdir: " + elsewhere);
        var reader = new WindowTests.Reader { Files = [] };
        var window = new MainWindow(reader, store);
        window.Show();
        window.ThemeChoice = theme;
        try
        {
            var home = window.Home;
            var state = window.Shell.State;
            var old = state.Get(atlas);
            var replaced = state.Get(birch);
            Assert.Equal(("Folder not found", true, "Locate…"), (old.Problem, old.IsMissing, old.ActionText));
            Assert.Equal(("Folder changed", true, "Open in tab"), (replaced.Problem, replaced.IsUnavailable, replaced.ActionText));
            Assert.DoesNotContain("birch", reader.Summaries);
            home.Filters.SelectedIndex = 7; // Missing
            Assert.Equal(["atlas", "birch"], Rows(window));
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-organize-missing");

            await window.LocateAsync(old, _root.FullName);
            Assert.False(window.LocatePanel.IsVisible);
            Assert.Contains("is not a Git repository", home.Problem.Text);

            await window.LocateAsync(old, moved);
            Assert.True(window.LocatePanel.IsVisible);
            Assert.False(home.IsEnabled);
            Assert.Null(home.Problem.Text);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-organize-locate");
            Click(window.LocateTrust.CancelButton); // Declined.
            Assert.False(window.LocatePanel.IsVisible);
            Assert.True(home.IsEnabled);
            Assert.Equal([atlas, birch], state.Repositories.Select(r => r.Path));
            Assert.DoesNotContain("atlas-moved", reader.Summaries);

            await window.LocateAsync(old, moved);
            Click(window.LocateTrust.TrustButton);
            await WindowTests.WaitFor(() => !window.LocatePanel.IsVisible);
            var found = state.Get(moved);
            Assert.Equal([birch, moved], state.Repositories.Select(r => r.Path));
            Assert.Equal((true, "Work", null), (found.IsPinned, found.Group, found.Problem));
            Assert.True(state.IsTrusted(found));
            // Its tab is back where it was.
            Assert.Equal([moved], window.Shell.Tabs.OfType<RepositoryTab>().Select(t => t.Item.Path));
            Assert.Equal([moved], store.State.OpenTabs);

            window.OpenFolder(birch); // Its tab asks for trust again.
            Assert.True(window.ActiveView!.Trust.IsVisible);
            window.Shell.Forget(replaced);
            Assert.Equal([moved], window.Shell.Tabs.OfType<RepositoryTab>().Select(t => t.Item.Path));
            Assert.Equal([moved], store.State.Repositories.Select(r => r.Path));
            Assert.Equal([moved], store.State.OpenTabs);
            Assert.Equal(["All groups", "Work", "No group"], window.Shell.AllRepositories.Groups.Select(g => g.Label));
            Assert.True(Directory.Exists(birch)); // Forgetting never deletes files.
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public void GroupsAreSetFromTheTableAndLeaveWithTheirLastMember(ThemePreference theme)
    {
        var store = new Store { State = new() { Repositories = [Saved(Fake("atlas")), Saved(Fake("birch")), Saved(Fake("cedar"))] } };
        var window = new MainWindow(new WindowTests.Reader { Files = [] }, store);
        window.Show();
        window.ThemeChoice = theme;
        try
        {
            var home = window.Home;
            var all = window.Shell.AllRepositories;
            Assert.False(home.Group.IsVisible);
            foreach (var item in window.Shell.State.Repositories.Take(2)) item.IsSelected = true;
            Click(home.GroupSelected);
            Assert.True(home.GroupPanel.IsVisible);
            Assert.False(home.GroupSave.Command!.CanExecute(null));
            home.GroupName.Text = "  Work ";
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-organize-group");
            home.GroupSave.Command.Execute(null);
            Assert.False(home.GroupPanel.IsVisible);
            Assert.Equal(["Work", "Work", null], store.State.Repositories.Select(r => r.Group));
            Assert.True(home.Group.IsVisible);

            home.Group.SelectedItem = all.Groups.Single(g => g.Label == "No group");
            Assert.Equal(["cedar"], Rows(window));
            home.Group.SelectedItem = all.Groups.Single(g => g.Label == "Work");
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-organize-grouped");
            window.Shell.State.SetGroup(window.Shell.State.Repositories.ToArray(), null);
            Assert.False(home.Group.IsVisible);
            Assert.Equal("All groups", ((GroupChoice)home.Group.SelectedItem!).Label);
            Assert.Equal(["atlas", "birch", "cedar"], Rows(window));
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void UnknownIsNotCleanAndAGroupedFolderRepositoryStaysListed()
    {
        var folder = _root.FullName;
        var state = new AppState(new Store { State = new() { Folders = [folder] } });
        var one = Fake("one");
        var two = Fake("two");
        state.Found([one, two]);
        var item = state.Get(one);
        Assert.Equal(("Unknown", false, true, "Never checked"), (item.FilesText, item.IsClean, item.IsStale, item.CheckedText));
        item.Apply(new(new("main", "", [new("a", "UU"), new("b", "MM"), new("c", "??")]), null, null));
        Assert.Equal(("3 files", false, true), (item.FilesText, item.IsStale, item.HasConflicts));
        Assert.Equal("1 conflict · 1 staged · 1 unstaged · 1 untracked", item.ChangeCounts);
        item.Problem = "Cannot read status"; // The last result stays, marked as old.
        Assert.Equal(("3 files", true, "Checked just now"), (item.FilesText, item.IsStale, item.ChangesNote));

        state.SetGroup([item], "Work");
        state.SetGroup([state.Get(two)], "work");
        Assert.Equal(["Work", "Work"], state.Repositories.Select(r => r.Group));
        state.SetGroup([state.Get(two)], " ");
        state.Found([]);
        Assert.Equal(["one"], state.Repositories.Select(r => r.Name));
    }
}
