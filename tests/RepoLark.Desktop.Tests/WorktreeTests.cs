using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;
using RepoLark.Git;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop.Tests;

// Worktrees added and removed in the window with Git itself.
public sealed class WorktreeTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-worktrees-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => TestFolder.Delete(_root);

    private string Main => At("orchard");
    private string At(string name) => Path.Combine(_root.FullName, name);

    private string Git(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_TEST_FSYNC"] = "0";
        start.Environment["GIT_CONFIG_GLOBAL"] = At("empty.gitconfig");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output.Trim();
    }

    private void Prepare()
    {
        Directory.CreateDirectory(Main);
        Git(Main, "init", "--quiet", "--initial-branch=main", "--template=");
        TestConfig.Add(Main, ("user.name", "Fixture"), ("user.email", "test@example.invalid"), ("commit.gpgSign", "false"), ("core.autocrlf", "false"));
        File.WriteAllText(Path.Combine(Main, ".gitignore"), "*.log\nbuild/\n");
        File.WriteAllText(Path.Combine(Main, "readme.txt"), "apples\n");
        Git(Main, "add", "--all");
        Git(Main, "commit", "--quiet", "-m", "Plant the orchard");
        Git(Main, "branch", "feature/login");
        Git(Main, "update-ref", "refs/remotes/origin/review", "HEAD");
    }

    private async Task<(MainWindow Window, WorkspaceView Workspace)> OpenAsync(IWorkspaceStore? store = null)
    {
        var window = new MainWindow(new GitReader(GitReader.Discover()!), store);
        window.Show();
        return (window, await TabAsync(window, Main));
    }

    private static async Task<WorkspaceView> TabAsync(MainWindow window, string path)
    {
        await window.OpenAsync(new(path));
        var workspace = window.ActiveView!.Workspace;
        workspace.Writer = new GitWriter(GitReader.Discover()!);
        workspace.Nav.SelectedIndex = 2;
        await IdleAsync(window, workspace);
        // Turns the buttons on, as the writer came after the first read.
        workspace.Reload();
        await IdleAsync(window, workspace);
        return workspace;
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 1000 && !done(); i++) await Task.Delay(10, Token);
        Assert.True(done());
    }

    private static async Task IdleAsync(MainWindow window, WorkspaceView workspace)
    {
        await Until(() => workspace is { IsBusy: false, Repository: not null });
        window.UpdateLayout();
    }

    private static async Task Press(MainWindow window, WorkspaceView workspace, Button button, Func<bool> done)
    {
        await Until(() => !workspace.IsBusy && button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => done() && !workspace.IsBusy);
        window.UpdateLayout();
    }

    private static async Task Choose(MainWindow window, WorkspaceView workspace, string row, Func<bool> done)
    {
        workspace.Branches.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == $"More actions for {row}")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var menu = workspace.Branches.RowMenu!;
        menu.Items.Cast<MenuItem>().Single(i => (string)i.Header! == "Open in a new worktree…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
        await Until(() => done() && !workspace.IsBusy);
        window.UpdateLayout();
    }

    private static WorktreeRow[] Rows(WorkspaceView workspace)
    {
        static IEnumerable<WorktreeRow> Leaves(WorktreeNode node) => node is WorktreeGroup group
            ? group.Children.SelectMany(Leaves) : [(WorktreeRow)node];
        return workspace.Branches.WorktreeList.Rows.Items.Cast<WorktreeNode>().SelectMany(Leaves).ToArray();
    }

    [AvaloniaFact]
    public void WorktreeFoldersKeepTheirExpansionAndFullPaths()
    {
        var view = new WorktreesView { DataContext = new RefsViewModel { CanAct = true } };
        var window = new Window { Content = view, Width = 750, Height = 450 };
        var tree = new Worktree("checkout") { Branch = "refs/heads/feature/ui/login" };
        try
        {
            view.Show([tree, new Worktree("other") { Head = "abcdef0123456789" }], true, null);
            window.Show();
            window.UpdateLayout();
            WindowTests.Capture(window, "worktree-folders");
            var feature = Assert.IsType<WorktreeGroup>(view.Rows.Items[0]);
            var ui = Assert.IsType<WorktreeGroup>(Assert.Single(feature.Children));
            var row = Assert.IsType<WorktreeRow>(Assert.Single(ui.Children));
            Assert.Equal(("feature", "ui", "login", "checkout"), (feature.Name, ui.Name, row.Label, row.Key));
            Assert.Equal("Detached at abcdef01", Assert.IsType<WorktreeRow>(view.Rows.Items[1]).At);
            Assert.Contains(view.GetVisualDescendants().OfType<Button>(), b => ReferenceEquals(b.DataContext, row) && b.IsEffectivelyEnabled);
            view.GetVisualDescendants().OfType<TreeViewItem>().Single(i => ReferenceEquals(i.DataContext, feature)).IsExpanded = false;
            view.Show([tree], true, null);
            Assert.False(Assert.IsType<WorktreeGroup>(Assert.Single(view.Rows.Items)).IsExpanded);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void TheListShowsOnlyWhenThereIsALinkedWorktree()
    {
        var view = new WorktreesView { DataContext = new RefsViewModel { CanAct = true } };
        var main = new Worktree("checkout") { Branch = "refs/heads/main", IsMain = true };
        view.Show([main], true, null);
        Assert.False(view.Section.IsVisible);
        view.Show([main, new Worktree("other") { Branch = "refs/heads/topic" }], true, null);
        Assert.True(view.Section.IsVisible);
        Assert.Equal("topic", Assert.IsType<WorktreeRow>(Assert.Single(view.Rows.Items)).At);
        view.Show([main], true, null);
        Assert.False(view.Section.IsVisible);
        // A list that cannot be read still says so.
        view.Show(null, true, "Cannot read the worktrees.");
        Assert.True(view.Section.IsVisible);
        Assert.False(view.Tree.IsVisible);
    }

    private static Button Remove(WorkspaceView workspace, string path) => workspace.Branches.WorktreeList.GetVisualDescendants().OfType<Button>()
        .Single(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == $"Remove worktree {path}");

    private static string Facts(ItemsControl facts) => string.Join("\n", facts.Items.Cast<RefFact>().Select(fact => fact.Automation));

    private static void Both(MainWindow window, string name)
    {
        foreach (var theme in new[] { ThemePreference.Light, ThemePreference.Dark })
        {
            window.ThemeChoice = theme;
            window.UpdateLayout();
            WindowTests.Capture(window, $"{name}-{theme.ToString().ToLowerInvariant()}");
        }
    }

    [AvaloniaFact]
    public async Task ABranchOpensInItsOwnWorktreeAndGoesAgainWhileEveryTabKeepsUp()
    {
        Prepare();
        Git(Main, "branch", "sibling");
        Git(Main, "worktree", "add", "--quiet", At("sibling"), "sibling");
        var store = await SqliteWorkspaceStore.OpenAsync(At("workspace.db"), Token);
        var (window, workspace) = await OpenAsync(store);
        try
        {
            workspace.LocalView.Model.Summary = "Draft of main";
            var sibling = await TabAsync(window, At("sibling"));
            window.Shell.ActiveTab = window.Shell.Tabs[1];
            await IdleAsync(window, workspace);
            Assert.Equal([("sibling", "")], Rows(workspace).Select(row => (row.At, row.Note)));

            var form = workspace.WorktreeForm;
            await Choose(window, workspace, "feature/login", () => form.IsVisible);
            await Until(() => form.Accept.IsEnabled);
            var folder = At("orchard-feature-login");
            Assert.Equal(folder, form.Folder);
            Assert.True(form.FolderBox.IsFocused);
            Assert.Contains($"Goes to: {folder}", Facts(form.Facts));
            Assert.Contains($"feature/login, at commit {Git(Main, "rev-parse", "HEAD")[..8]}", Facts(form.Facts));
            Assert.Contains("submodules", Facts(form.Facts));
            Both(window, "worktree-add");
            await Press(window, workspace, form.Accept, () => window.Shell.Tabs.Count == 4 && window.ActiveView!.Workspace != workspace);

            // Its own entry, trusted because the user approved it by name, with its own identity and no draft of another.
            var added = window.ActiveView!.Workspace;
            await IdleAsync(window, added);
            Assert.True(window.ActiveView.Workspace.IsEffectivelyVisible);
            Assert.Equal((folder, Path.Combine(Main, ".git")), (added.Item!.Target!.WorkTree, added.Item.Target.CommonDirectory));
            Assert.NotEqual(workspace.Item!.Target!.GitDirectory, added.Item.Target.GitDirectory);
            Assert.True(string.IsNullOrEmpty(added.LocalView.Model.Summary));
            Assert.Equal("feature/login", added.Branch.Text);
            added.LocalView.Model.Summary = "Draft of login";
            // The tab beside it takes the change in as soon as it shows, with the branch as taken.
            async Task SiblingAsync(int rows, bool free)
            {
                window.Shell.ActiveTab = window.Shell.Tabs[2];
                await Until(() => Rows(sibling).Length == rows && !sibling.IsBusy);
                Assert.Equal(free, BranchTests.Rows(sibling.Branches.Locals).Single(row => row.Name == "feature/login").CanSwitch);
            }
            await SiblingAsync(2, free: false);

            // Back in the first tab, it goes. The branch is taken there, so its menu does not offer it again.
            window.Shell.ActiveTab = window.Shell.Tabs[1];
            await IdleAsync(window, workspace);
            Assert.False(workspace.Branches.OffersWorktree("feature/login"));
            File.WriteAllText(Path.Combine(folder, "keys.log"), "");
            Directory.CreateDirectory(Path.Combine(folder, "build"));
            File.WriteAllText(Path.Combine(folder, "build", "out"), "");
            var refs = Git(Main, "for-each-ref");
            var review = workspace.WorktreeReview;
            await Press(window, workspace, Remove(workspace, folder), () => review.IsVisible);
            Assert.True(review.Cancel.IsFocused);
            Assert.Contains("Branch: feature/login stays", Facts(review.Facts));
            Assert.Contains("Draft of login", Facts(review.Facts));
            Assert.Contains("Its tab closes", Facts(review.Facts));
            Assert.Equal(["build/", "keys.log"], review.Items.Items.Cast<string>());
            Assert.Equal("Delete build/, keys.log too", review.ConfirmText.Text);
            Assert.False(review.Accept.IsEnabled);
            Both(window, "worktree-remove");
            review.Confirm.IsChecked = true;
            await Press(window, workspace, review.Accept, () => !review.IsVisible && !Path.Exists(folder));
            await Until(() => Rows(workspace).Length == 1 && added.Item.IsMissing);

            Assert.Equal(3, window.Shell.Tabs.Count);
            Assert.DoesNotContain(window.Shell.Tabs.OfType<RepositoryTab>(), tab => tab.Item == added.Item);
            Assert.Equal("Folder not found", added.Item.Problem);
            Assert.Equal(refs, Git(Main, "for-each-ref"));
            Assert.Equal("Draft of main", workspace.LocalView.Model.Summary);
            Assert.True(workspace.Branches.OffersWorktree("feature/login"));
            Assert.Contains("feature/login is still here", workspace.BarText.Text);
            workspace.Branches.WorktreeList.BringIntoView();
            Both(window, "worktree-list");
            await SiblingAsync(1, free: true);
        }
        finally { window.Close(); }
        await store.FlushAsync();
    }

    [AvaloniaFact]
    public async Task ANewBranchFollowsTheRemoteOneAndTheFolderIsChecked()
    {
        Prepare();
        Git(Main, "remote", "add", "origin", "https://example.invalid/orchard.git");
        // The list and its button show only once there is a linked worktree.
        Git(Main, "worktree", "add", "--quiet", "--detach", At("spare"));
        var (window, workspace) = await OpenAsync();
        try
        {
            var form = workspace.WorktreeForm;
            var list = workspace.Branches.WorktreeList;
            await Press(window, workspace, list.Add, () => form.IsVisible);
            Assert.True(form.Existing.IsChecked);
            Assert.Equal(["feature/login"], form.Source.Items.Cast<WorktreeSource>().Select(source => source.Text));
            form.Fresh.IsChecked = true;
            Assert.Equal(["main", "feature/login", "origin/review"], form.Source.Items.Cast<WorktreeSource>().Select(source => source.Text));
            form.Source.SelectedIndex = 2;
            Assert.Equal(("review", true, true), (form.NameBox.Text, form.FollowBox.IsVisible, form.FollowBox.IsChecked == true));
            await Until(() => form.Folder == At("orchard-review") && form.Accept.IsEnabled);
            form.NameBox.Text = "main";
            Assert.Contains("already exists", form.InputProblem.Text);
            Assert.False(form.Accept.IsEnabled);
            form.NameBox.Text = "review";

            form.FolderBox.Text = Path.Combine(Main, "inside");
            Assert.False(form.Accept.IsEnabled);
            await Until(() => form.InputProblem.IsVisible);
            Assert.Contains("inside the worktree", form.InputProblem.Text);
            Both(window, "worktree-add-problem");
            // One of the user's own is not replaced when the branch changes.
            form.FolderBox.Text = At("mine");
            form.NameBox.Text = "review-it";
            await Until(() => form.Accept.IsEnabled);
            Assert.Equal(At("mine"), form.Folder);
            await Press(window, workspace, form.Accept, () => window.ActiveView!.Workspace != workspace);
            Assert.Equal("refs/remotes/origin/review", Git(At("mine"), "rev-parse", "--symbolic-full-name", "@{upstream}"));

            // Another question closes this one, and Cancel gives the focus back.
            window.Shell.ActiveTab = window.Shell.Tabs[1];
            await IdleAsync(window, workspace);
            await Press(window, workspace, list.Add, () => form.IsVisible);
            workspace.Nav.SelectedItem = workspace.RemotesNav;
            window.UpdateLayout();
            await Press(window, workspace, workspace.RemoteList.Add, () => workspace.RemoteForm.IsVisible);
            workspace.Nav.SelectedIndex = 2;
            window.UpdateLayout();
            Assert.False(form.IsVisible);
            await Press(window, workspace, list.Add, () => form.IsVisible);
            Assert.False(workspace.RemoteForm.IsVisible);
            await Press(window, workspace, form.Cancel, () => !form.IsVisible);
            Assert.True(list.Add.IsFocused);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task WhatBlocksARemovalIsToldAndALateChangeStopsIt()
    {
        Prepare();
        var tree = At("linked");
        Git(Main, "worktree", "add", "--quiet", tree, "feature/login");
        var (window, workspace) = await OpenAsync();
        try
        {
            var review = workspace.WorktreeReview;
            File.WriteAllText(Path.Combine(tree, "new.txt"), "");
            await Press(window, workspace, Remove(workspace, tree), () => review.IsVisible);
            Assert.Contains("in no commit: new.txt", review.Blocked.Text);
            Assert.False(review.Accept.IsVisible);
            Both(window, "worktree-blocked");
            File.Delete(Path.Combine(tree, "new.txt"));
            await Press(window, workspace, review.Again, () => review.Accept.IsVisible);

            // Something was written after the review. The tab of the worktree comes back as well.
            await TabAsync(window, tree);
            window.Shell.ActiveTab = window.Shell.Tabs[1];
            await IdleAsync(window, workspace);
            File.WriteAllText(Path.Combine(tree, "late.txt"), "");
            await Press(window, workspace, review.Accept, () => review.Problem.Text != null);
            Assert.Contains("late.txt", review.Problem.Text);
            Assert.False(review.Accept.IsVisible);
            Assert.True(File.Exists(Path.Combine(tree, "late.txt")));
            Assert.Contains(window.Shell.Tabs.OfType<RepositoryTab>(), tab => tab.Item.Path == tree);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task MissingEntriesAreClearedAfterAPreview()
    {
        Prepare();
        foreach (var name in new[] { "gone", "locked" }) Git(Main, "worktree", "add", "--quiet", "--detach", At(name));
        Git(At("gone"), "commit", "--quiet", "--allow-empty", "-m", "Loose end");
        Git(Main, "worktree", "lock", "--reason", "on a stick", At("locked"));
        foreach (var name in new[] { "gone", "locked" }) Directory.Delete(At(name), recursive: true);
        var (window, workspace) = await OpenAsync();
        try
        {
            Assert.Equal(["Missing", "Missing · Locked: on a stick"], Rows(workspace).Select(row => row.Note));
            Assert.DoesNotContain(Rows(workspace), row => row.CanRemove);
            var review = workspace.WorktreeReview;
            await Press(window, workspace, workspace.Branches.WorktreeList.Clear, () => review.IsVisible);
            Assert.StartsWith(At("gone"), Assert.Single(review.Items.Items.Cast<string>()));
            Assert.Contains("Loose end", Facts(review.Facts));
            Both(window, "worktree-clear");
            await Press(window, workspace, review.Accept, () => !review.IsVisible);
            Assert.Equal(["Missing · Locked: on a stick"], Rows(workspace).Select(row => row.Note));
            Assert.False(workspace.Branches.WorktreeList.Clear.IsVisible);
            Assert.Contains("refs/repolark/recovery/", Git(Main, "for-each-ref"));
        }
        finally { window.Close(); }
    }

    private sealed class Told(Exception failure) : IWorktreeEditor
    {
        public Task<AddedWorktree> AddWorktreeAsync(Repository trustedRoot, WorktreeRequest request, CancellationToken token) => throw failure;
        public Task<WorktreeRemoval> PreviewRemoveWorktreeAsync(Repository trustedRoot, Repository folder, CancellationToken token) => throw failure;
        public Task<RemovedWorktree> RemoveWorktreeAsync(Repository trustedRoot, Repository folder, WorktreeRemoval reviewed, bool ignoredToo,
            CancellationToken token) => throw failure;
        public Task<IReadOnlyList<MissingWorktree>> MissingWorktreesAsync(Repository trustedRoot, CancellationToken token) => throw failure;
        public Task<ClearedWorktrees> ClearWorktreesAsync(Repository trustedRoot, IReadOnlyList<MissingWorktree> reviewed, CancellationToken token) => throw failure;
    }

    [AvaloniaFact]
    public async Task HalfAWorktreeIsNeverCalledNothing()
    {
        Prepare();
        var (window, workspace) = await OpenAsync();
        try
        {
            workspace.WorktreeEditor = new Told(new WorktreeLeftException("There are files left in /a.", "disk full"));
            var form = workspace.WorktreeForm;
            var ends = new List<OperationState>();
            workspace.State!.Activity.Changed += now =>
            {
                if (now is { IsOver: true, Kind: OperationKind.AddWorktree }) ends.Add(now.State);
            };
            await Choose(window, workspace, "feature/login", () => form.IsVisible);
            await Press(window, workspace, form.Accept, () => form.Problem.Text != null);
            Assert.Equal(("There are files left in /a.", "disk full"), (form.Problem.Text, form.Problem.Detail));

            workspace.WorktreeEditor = new Told(new OperationCanceledException());
            await Press(window, workspace, form.Accept, () => workspace.Message?.Contains("canceled") == true);
            Assert.Equal([OperationState.Uncertain, OperationState.Canceled], ends);
            Assert.True(form.IsVisible);
            Assert.False(Path.Exists(At("orchard-feature-login")));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ARemovalWaitsForABackgroundReadOfTheWorktree()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows cannot start a script in the place of git.exe.");
        Prepare();
        var tree = At("sibling");
        Git(Main, "worktree", "add", "--quiet", "-b", "sibling", tree);
        var (log, gate, script) = (At("started"), At("gate"), At("git-watched"));
        // The first Git in the worktree after the gate is there stays until it is let go.
        ShellScript.Write(script, $"""
            printf '%s|%s\n' "$PWD" "$*" >> '{log}'
            if [ "$PWD" -ef '{tree}' ] && mv '{gate}' '{gate}.open' 2>/dev/null; then read -r go < '{gate}.open'; fi
            exec '{GitReader.Discover()}' "$@"
            """);
        var store = new Store { State = new() { Repositories = [.. new[] { Main, tree }.Select(path => new SavedRepository(path, false, default, Target: RepositoryInspector.Locate(path)))] } };
        var window = new MainWindow(new GitReader(script), store);
        window.Show();
        try
        {
            var workspace = await TabAsync(window, Main);
            workspace.Writer = new GitWriter(script);
            workspace.Reload();
            await IdleAsync(window, workspace);
            await Until(() => window.Shell.State.Repositories.All(item => item.Status != null) && !window.Shell.State.Operations.HasWaiting);
            workspace.Nav.SelectedIndex = 2;
            await IdleAsync(window, workspace);
            var review = workspace.WorktreeReview;
            await Press(window, workspace, Remove(workspace, tree), () => review.IsVisible);
            using (var make = Process.Start("mkfifo", gate)) make.WaitForExit();
            window.RefreshNext();
            await Until(() => File.Exists(gate + ".open"));

            review.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(300, Token);
            Assert.True(Directory.Exists(tree));
            Assert.DoesNotContain(File.ReadAllLines(log), line => line.Contains("worktree remove"));
            window.RefreshNext(); // One that comes too late.
            await File.WriteAllTextAsync(gate + ".open", "go\n", Token);
            await Until(() => !Directory.Exists(tree) && !workspace.IsBusy);
            var item = window.Shell.State.Get(tree);
            await Until(() => item.IsMissing);
            Assert.Equal("Folder not found", item.Problem);
            var lines = File.ReadAllLines(log).ToList();
            Assert.DoesNotContain(lines[lines.FindIndex(line => line.Contains("worktree remove"))..], line => MacPaths.Short(line).StartsWith(tree + "|", StringComparison.Ordinal));
        }
        finally { window.Close(); }
    }
}
