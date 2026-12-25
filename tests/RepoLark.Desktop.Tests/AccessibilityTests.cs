using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;
using RepoLark.Infrastructure;
using RepoLark.Tests;
using static RepoLark.Desktop.Tests.AccessibilitySample;

namespace RepoLark.Desktop.Tests;

// Opens every view, menu, review and form in a repository made for the test, and audits what is on screen.
public class AccessibilityTests
{
    private static async Task Closed(AccessibilityAudit audit, MainWindow window, string where, Func<bool> closed)
    {
        audit.Press(PhysicalKey.Escape);
        for (var i = 0; i < 200 && !closed(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        if (!closed()) audit.Report($"[keyboard] {where}: Escape does not close it");
        audit.Require(closed(), $"{where} stayed open");
        await IdleAsync(window);
    }

    // Opens a card twice: once to look at it and go back to what opened it, and once more with that gone.
    private static async Task CardAsync(AccessibilityAudit audit, MainWindow window, string where, Control card, Func<Control?> opener, Func<Task> open,
        int? elsewhere = null)
    {
        var workspace = window.ActiveView!.Workspace;
        var view = workspace.Nav.SelectedIndex;
        await open();
        if (!card.IsKeyboardFocusWithin) audit.Report($"[focus] {where}: opening it leaves the focus on {audit.Focused?.ToString() ?? "nothing"}");
        audit.Look(where);
        if (card.IsKeyboardFocusWithin) audit.Walk(where);
        await Closed(audit, window, where, () => !card.IsVisible);
        if (opener() is { } from && audit.Focused != from) audit.Report($"[focus] {where}: closing it leaves the focus on {audit.Focused?.ToString() ?? "nothing"}, not on {from.Name ?? from.ToString()}");
        if (!await PlacedAsync(audit)) audit.Report($"[focus] {where}: closing it leaves the focus nowhere");
        if (elsewhere is not { } other) return;
        await open();
        workspace.Nav.SelectedIndex = other;
        await IdleAsync(window);
        if (!card.IsVisible) return;
        card.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "Cancel").Focus(NavigationMethod.Tab);
        await Closed(audit, window, where, () => !card.IsVisible);
        if (!await PlacedAsync(audit)) audit.Report($"[focus] {where}: with its opener gone, closing it leaves the focus nowhere");
        workspace.Nav.SelectedIndex = view;
        await IdleAsync(window);
    }

    // A control that waits for Git gets the focus back when it is ready.
    private static async Task<bool> PlacedAsync(AccessibilityAudit audit)
    {
        for (var i = 0; i < 200 && !audit.HasPlace; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        return audit.HasPlace;
    }

    private static async Task ViewAsync(MainWindow window, int view)
    {
        window.ActiveView!.Workspace.Nav.SelectedIndex = view;
        await IdleAsync(window);
        await IdleAsync(window);
    }

    private static void StartAt(Control control) => Assert.True(control.Focus(NavigationMethod.Tab), $"{control.Name} does not take the focus");

    private static async Task CommitAsync(MainWindow window, int index)
    {
        await ViewAsync(window, 1);
        var history = window.ActiveView!.Workspace.HistoryView;
        await Until(() => history.History.ItemCount > index);
        history.History.SelectedIndex = index;
        var id = ((HistoryRow)history.History.Items[index]!).Commit.Id;
        await Until(() => history.Details.IsVisible && history.Details.DataContext is Commit commit && commit.Id == id);
        await IdleAsync(window);
    }

    // An audit that finds nothing says nothing, so it is shown one of each first.
    [AvaloniaFact]
    public async Task TheAuditFindsWhatIsWrong()
    {
        var window = await ShowAsync();
        try
        {
            var audit = new AccessibilityAudit(window);
            var panel = (Panel)window.Home.Add.Parent!;
            panel.Children.Add(new Button { Width = 30 });
            panel.Children.Add(new TextBlock { Text = "Too faint", Foreground = Avalonia.Media.Brushes.Gray });
            panel.Children.Add(new Border { ClipToBounds = true, Width = 20, Child = new TextBlock { Width = 90, Text = "Cut off here" } });
            panel.Children.Add(new TextBlock { Width = 40, Text = "Shortened without a tooltip", TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
            panel.Children.Add(new Panel { Children = { new Button { Content = "Under" }, new Button { Content = "Over" } } });
            var dot = new Border { Width = 9, Height = 9 };
            dot.Bind(Border.BackgroundProperty, dot.GetResourceObservable("Deleted"));
            panel.Children.Add(new Panel { Children = { dot } });
            var hold = new Button { Content = "Hold" };
            hold.KeyDown += (_, e) => e.Handled = e.Key == Key.Tab;
            panel.Children.Add(hold);
            await IdleAsync(window);
            audit.Look("sample");
            StartAt(window.Home.FirstOpen);
            audit.Walk("sample");
            Assert.All(new[] { "name", "contrast", "clipped", "shortened", "overlap", "color", "trap" },
                kind => Assert.Contains(audit.Problems, problem => problem.StartsWith($"[{kind}]", StringComparison.Ordinal)));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task HomeAndItsPanels()
    {
        using var sample = new AccessibilitySample();
        var window = await ShowAsync();
        var audit = new AccessibilityAudit(window);
        try
        {
            audit.Look("first launch");
            StartAt(window.Home.FirstOpen);
            audit.Walk("first launch");
        }
        finally { window.Close(); }

        var missing = Path.Combine(sample.Folder, "missing");
        var store = new Store
        {
            State = new()
            {
                Repositories =
                [
                    new(sample.Local, true, DateTimeOffset.UtcNow, Target: RepositoryInspector.Locate(sample.Local), Group: "Work"),
                    new(missing, false, DateTimeOffset.UtcNow, Target: new(missing, missing + "/.git", missing + "/.git"))
                ]
            }
        };
        window = await ShowAsync(store);
        audit = new(window);
        try
        {
            var home = window.Home;
            var items = window.Shell.AllRepositories.Items;
            await Until(() => items.Count == 2 && items.All(i => i.Status != null || i.Problem != null));
            await IdleAsync(window);
            StartAt(home.Search);
            audit.Look("repositories");
            audit.Walk("repositories");
            foreach (var item in items) item.IsSelected = true;
            await IdleAsync(window);
            audit.Look("selected repositories");
            audit.Walk("selected repositories");

            await Press(window, home.Fetch, () => home.FetchPanel.Start.IsEffectivelyEnabled);
            await PanelAsync(audit, window, "fetch review", home.FetchPanel, () => home.FetchPanel.IsVisible);
            await Press(window, home.GroupSelected, () => home.GroupPanel.IsVisible);
            await PanelAsync(audit, window, "group", home.GroupPanel, () => home.GroupPanel.IsVisible);
            await Press(window, home.Clone, () => home.ClonePanel.IsVisible);
            await PanelAsync(audit, window, "clone", home.ClonePanel, () => home.ClonePanel.IsVisible);
            await Press(window, home.New, () => home.NewPanel.IsVisible);
            await PanelAsync(audit, window, "new repository", home.NewPanel, () => home.NewPanel.IsVisible);

            await window.AddingFolder.OpenAsync(sample.Folder);
            await PanelAsync(audit, window, "trust a folder", window.FolderPanel, () => window.FolderPanel.IsVisible);
            _ = window.ReviewAsync([sample.Folder]);
            await IdleAsync(window);
            await PanelAsync(audit, window, "scan", window.ScanPanel, () => window.ScanPanel.IsVisible);
            await window.LocateAsync(items.Single(i => i.IsMissing), sample.Remote + "/../other/../orchard");
            await PanelAsync(audit, window, "locate", window.LocatePanel, () => window.LocatePanel.IsVisible);
        }
        finally { window.Close(); }
        audit.Verify();
    }

    private static async Task PanelAsync(AccessibilityAudit audit, MainWindow window, string where, Control panel, Func<bool> open)
    {
        await IdleAsync(window);
        if (!panel.IsKeyboardFocusWithin) audit.Report($"[focus] {where}: opening it leaves the focus on {audit.Focused?.ToString() ?? "nothing"}");
        audit.Look(where);
        if (panel.IsKeyboardFocusWithin) audit.Walk(where);
        await Closed(audit, window, where, () => !open());
        if (!await PlacedAsync(audit)) audit.Report($"[focus] {where}: closing it leaves the focus nowhere");
    }

    [AvaloniaFact]
    public async Task TrustSettingsWorkflowsAndMenus()
    {
        using var sample = new AccessibilitySample();
        ShellScript.Write(Path.Combine(sample.Local, ".git", "hooks", "pre-commit"), "exit 0");
        var window = await ShowAsync();
        var audit = new AccessibilityAudit(window);
        try
        {
            window.OpenFolder(sample.Local);
            var trust = window.ActiveView!.Trust;
            await Until(() => trust.TrustButton.IsEnabled);
            await IdleAsync(window);
            if (trust.HooksButton.IsVisible) await Press(window, trust.HooksButton, () => trust.HookPanel.IsVisible);
            StartAt(trust.CancelButton);
            audit.Look("trust");
            audit.Walk("trust");
            await window.ActiveView.TrustAsync();
            await IdleAsync(window);

            window.TitleBar.Menu.Flyout?.ShowAt(window.TitleBar.Menu);
            await IdleAsync(window);
            audit.Look("application menu");
            window.TitleBar.Menu.Flyout?.Hide();

            StartAt(window.ActiveView.Workspace.Refresh);
            audit.Press(PhysicalKey.K, RawInputModifiers.Control);
            window.TitleBar.JumpView.Input.Text = "o";
            await IdleAsync(window);
            audit.Look("quick jump");
            await Closed(audit, window, "quick jump", () => !window.TitleBar.JumpFlyout.IsOpen);
            if (!await PlacedAsync(audit)) audit.Report("[focus] quick jump: closing it leaves the focus nowhere");

            await Press(window, window.ActiveView.Workspace.Fetch, () => ((ActivityViewModel)window.StatusBar.ActivityList.DataContext!).HasFinished);
            StartAt(window.StatusBar.Activity);
            window.StatusBar.ActivityFlyout.ShowAt(window.StatusBar.Activity);
            await IdleAsync(window);
            audit.Look("activity");
            await Closed(audit, window, "activity", () => !window.StatusBar.ActivityFlyout.IsOpen);
            if (!await PlacedAsync(audit)) audit.Report("[focus] activity: closing it leaves the focus nowhere");

            window.Shell.OpenSettings();
            await IdleAsync(window);
            var settings = (SettingsViewModel)window.Settings.DataContext!;
            foreach (var section in settings.Sections)
            {
                settings.Section = section;
                await IdleAsync(window);
                StartAt(window.Settings.Search);
                audit.Look($"settings {section.Name}");
                audit.Walk($"settings {section.Name}");
            }

            window.Shell.OpenWorkflows();
            await IdleAsync(window);
            audit.Look("no workflow");
            var setup = (WorkflowSetupViewModel)window.Workflows.DataContext!;
            window.Workflows.TemplateList.GetVisualDescendants().OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await IdleAsync(window);
            audit.Look("workflow");
            StartAt(window.Workflows.Done);
            audit.Walk("workflow");
            window.Shell.CloseWorkflows();
            window.Shell.ShowHome();
            window.Shell.ShowsReleaseFlow = true;
            await IdleAsync(window);
            audit.Look("release flow");
            StartAt(window.ReleaseFlow.SetUp);
            audit.Walk("release flow");
        }
        finally { window.Close(); }
        audit.Verify();
    }

    [AvaloniaFact]
    public async Task NoticesAboveTheTabsAndLockAdvice()
    {
        using var sample = new AccessibilitySample();
        var (window, workspace) = await sample.OpenAsync();
        var audit = new AccessibilityAudit(window);
        try
        {
            // A lock that another Git left behind, and Git's own words about it.
            sample.Write(".git/index.lock", "");
            workspace.LocalView.FileList.SelectedIndex = 0;
            await IdleAsync(window);
            workspace.LocalView.FileList.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab);
            audit.Press(PhysicalKey.Space);
            ErrorNote? Shown() => workspace.GetVisualDescendants().OfType<ErrorNote>().FirstOrDefault(n => n.IsEffectivelyVisible);
            await Until(() => Shown() != null, "nothing said that the repository is locked");
            await IdleAsync(window);
            Assert.Contains(Shown()!.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == ErrorNote.LockAdvice);
            if (!await PlacedAsync(audit)) audit.Report("[focus] locked repository: the focus is nowhere");
            StartAt(workspace.Refresh);
            audit.Look("locked repository");
            audit.Walk("locked repository");
            File.Delete(Path.Combine(sample.Local, ".git", "index.lock"));

            window.Notify(StartUp.Describe(WorkspaceProblem.Damaged, Path.Combine(sample.Folder, "workspace.db")));
            await ViewAsync(window, 1);
            StartAt(workspace.Refresh);
            audit.Look("startup problem");
            audit.Walk("startup problem");
            window.Notify(StartUp.Interrupted([OperationKind.Commit])!);
            window.Shell.ShowHome();
            await IdleAsync(window);
            StartAt(window.Home.Search);
            audit.Look("two startup notices");
            audit.Walk("two startup notices");
            await Press(window, window.DismissNotice, () => !window.Notices.IsVisible);
            if (!await PlacedAsync(audit)) audit.Report("[focus] startup notice: dismissing it leaves the focus nowhere");
        }
        finally { window.Close(); }
        audit.Verify();
    }

    [AvaloniaFact]
    public async Task ViewsOfARepository()
    {
        using var sample = new AccessibilitySample();
        var (window, workspace) = await sample.OpenAsync();
        var audit = new AccessibilityAudit(window);
        try
        {
            var changes = workspace.LocalView;
            StartAt(workspace.Refresh);
            audit.Look("changes");
            audit.Walk("changes");
            changes.FileList.SelectedIndex = 1;
            await Until(() => changes.WorkingDiff.HasContent);
            await IdleAsync(window);
            StartAt(workspace.Refresh);
            audit.Look("diff");
            audit.Walk("diff");
            changes.TreeToggle.IsChecked = true;
            await IdleAsync(window);
            audit.Look("changes as a tree");
            changes.TreeToggle.IsChecked = false;

            await ViewAsync(window, 1);
            StartAt(workspace.Refresh);
            audit.Look("history");
            audit.Walk("history");
            await CommitAsync(window, 1);
            StartAt(workspace.Refresh);
            audit.Look("commit");
            audit.Walk("commit");
            var details = workspace.HistoryView.Details;
            details.CommitFiles.SelectedIndex = 0;
            await Until(() => details.CommitDiff.IsVisible);
            await IdleAsync(window);
            audit.Look("commit diff");
            StartAt(workspace.HistoryView.Back);
            audit.Walk("commit diff");
            await Press(window, workspace.HistoryView.Back, () => workspace.HistoryView.Browser.IsVisible);
            if (!await PlacedAsync(audit)) audit.Report("[focus] commit diff: Back leaves the focus nowhere");
            await CommitAsync(window, 1);
            await Press(window, workspace.HistoryView.CompareFrom, () => workspace.HistoryView.ComparePrompt.IsVisible);
            audit.Look("compare from");

            await ViewAsync(window, 2);
            StartAt(workspace.Refresh);
            audit.Look("branches");
            audit.Walk("branches");
            await Press(window, workspace.Branches.RecoverButton, () => workspace.HistoryView.Recover.IsEffectivelyVisible);
            var recover = workspace.HistoryView.Recover;
            await Until(() => recover.Entries.ItemCount > 0);
            recover.Entries.SelectedIndex = 0;
            await IdleAsync(window);
            if (!await PlacedAsync(audit)) audit.Report("[focus] recover: opening it leaves the focus nowhere");
            audit.Look("recover");
            StartAt(recover.Leave);
            audit.Walk("recover");
            await Press(window, recover.Leave, () => !recover.IsEffectivelyVisible);
            if (!await PlacedAsync(audit)) audit.Report("[focus] recover: closing it leaves the focus nowhere");

            await ViewAsync(window, 3);
            workspace.Stashes.StashList.SelectedIndex = 0;
            await Until(() => workspace.Stashes.Details.IsVisible);
            await IdleAsync(window);
            StartAt(workspace.Refresh);
            audit.Look("stashes");
            audit.Walk("stashes");
        }
        finally { window.Close(); }
        audit.Verify();
    }

    [AvaloniaFact]
    public async Task ImagesAndGitLfsFiles()
    {
        using var sample = new AccessibilitySample();
        void Put(string path, byte[] content) => File.WriteAllBytes(Path.Combine(sample.Local, path), content);
        var images = new[] { SkiaSharp.SKColors.SeaGreen, SkiaSharp.SKColors.RoyalBlue }.Select(color => FileContentTests.Draw(900, 600, color)).ToArray();
        Put("icon.png", images[0]);
        Put("broken.png", images[0]);
        Put("model.bin", FileContentTests.Pointer(images[0]));
        Put("drawing.svg", "<svg>\n<a/>\n</svg>\n"u8.ToArray());
        sample.Git(sample.Local, "add", "icon.png", "broken.png", "model.bin", "drawing.svg");
        sample.Git(sample.Local, "commit", "--quiet", "-m", "Add images");
        Put("icon.png", images[1]);
        Put("model.bin", FileContentTests.Pointer(images[1]));
        Put("drawing.svg", "<svg>\n<b/>\n</svg>\n"u8.ToArray());
        Put("broken.png", images[0][..200]);
        var (window, workspace) = await sample.OpenAsync();
        var audit = new AccessibilityAudit(window);
        try
        {
            var changes = workspace.LocalView;
            var diff = changes.WorkingDiff;
            async Task OpenAsync(string path, bool preview = true)
            {
                changes.Select(changes.Model.Files.Single(entry => entry.File.Path == path));
                await Until(() => changes.Open?.File.Path == path && diff.HasContent && !workspace.IsBusy && !diff.Contents.IsReading, path);
                await IdleAsync(window);
                Assert.Equal(preview, diff.ShowsContent);
            }
            void Check(string where)
            {
                StartAt(workspace.Refresh);
                audit.Look(where);
                audit.Walk(where);
            }

            await OpenAsync("icon.png");
            Check("image");
            diff.Contents.Zoom.SelectedIndex = 1;
            await Until(() => !diff.Contents.IsReading);
            await IdleAsync(window);
            Check("image at its actual size");
            // After the image, as Tab used to stay here.
            await OpenAsync("model.bin");
            Check("Git LFS file");
            await OpenAsync("broken.png");
            Check("damaged image");
            await OpenAsync("drawing.svg", preview: false);
            Check("SVG file");
        }
        finally { window.Close(); }
        audit.Verify();
    }

    [AvaloniaFact]
    public async Task FormsForBranchesAndTags()
    {
        using var sample = new AccessibilitySample();
        var (window, workspace) = await sample.OpenAsync();
        var audit = new AccessibilityAudit(window);
        try
        {
            await ViewAsync(window, 2);
            var branches = workspace.Branches;
            Control More(string row) => branches.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == $"More actions for {row}");
            async Task Row(string where, string row, string item, Control card) => await CardAsync(audit, window, where, card, () => More(row),
                () => Choose(window, branches, row, item, () => card.IsVisible), elsewhere: 0);
            await Row("rename branch", "feature/login", "Rename", workspace.RefForm);
            await Row("new tag", "feature/login", "New tag", workspace.RefForm);
            await Row("delete branch", "done", "Delete", workspace.RefReview);
            await Row("delete tag", "v1.0", "Delete tag", workspace.RefReview);
            await Row("merge", "feature/login", "Merge", workspace.MergeReview);
            await CommitAsync(window, 1);
            var from = workspace.HistoryView.Details.BranchButton;
            await CardAsync(audit, window, "new branch", workspace.NewBranch, () => from, () => Press(window, from, () => workspace.NewBranch.IsVisible));

            // The row a card was opened from goes with what the card did.
            await ViewAsync(window, 2);
            await Choose(window, branches, "done", "Delete", () => workspace.RefReview.IsVisible);
            await Press(window, workspace.RefReview.Delete, () => !workspace.RefReview.IsVisible);
            await Until(() => workspace.Bar.IsVisible);
            await IdleAsync(window);
            if (!await PlacedAsync(audit)) audit.Report("[focus] deleted branch: the focus is nowhere");
            audit.Look("undo message");
            await Choose(window, branches, "feature/login", "Rename", () => workspace.RefForm.IsVisible);
            workspace.RefForm.NameBox.Text = "feature/signin";
            workspace.RefForm.NameBox.Focus(NavigationMethod.Tab);
            audit.Press(PhysicalKey.Enter);
            await Until(() => !workspace.RefForm.IsVisible && !workspace.IsBusy);
            await IdleAsync(window);
            if (!await PlacedAsync(audit)) audit.Report("[focus] renamed branch: the focus is nowhere");
        }
        finally { window.Close(); }
        audit.Verify();
    }

    [AvaloniaFact]
    public async Task ReviewsThatRewriteCommits()
    {
        using var sample = new AccessibilitySample();
        var (window, workspace) = await sample.OpenAsync();
        var audit = new AccessibilityAudit(window);
        try
        {
            var details = workspace.HistoryView.Details;
            await CommitAsync(window, 2);
            await CardAsync(audit, window, "reset", workspace.ResetReview, () => details.ResetButton,
                () => Press(window, details.ResetButton, () => workspace.ResetReview.IsVisible));
            await Press(window, details.ResetButton, () => workspace.ResetReview.IsVisible);
            workspace.ResetReview.Hard.IsChecked = true;
            await IdleAsync(window);
            audit.Look("hard reset");
            await Press(window, workspace.ResetReview.Cancel, () => !workspace.ResetReview.IsVisible);
            await ViewAsync(window, 0);
            var changes = workspace.LocalView;
            changes.Amend.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => changes.Amend.IsChecked == true && changes.CommitButton.IsEffectivelyEnabled);
            await IdleAsync(window);
            audit.Look("amending");
            await CardAsync(audit, window, "amend", workspace.AmendReview, () => changes.CommitButton,
                () => Press(window, changes.CommitButton, () => workspace.AmendReview.IsVisible), elsewhere: 1);

            // Only from a clean working tree.
            sample.Git(sample.Local, "add", "--all");
            sample.Git(sample.Local, "commit", "--quiet", "-m", "Write ideas down");
            workspace.Reload();
            await IdleAsync(window);
            await CommitAsync(window, 1);
            await CardAsync(audit, window, "edit commits", workspace.EditCommits, () => details.EditButton,
                () => Press(window, details.EditButton, () => {
                    audit.Require(details.Problem.Text == null, $"edit commits: {details.Problem.Text}");
                    return workspace.EditCommits.IsVisible;
                }));
        }
        finally { window.Close(); }
        audit.Verify();
    }

    [AvaloniaFact]
    public async Task FormsForRemotesAndPushing()
    {
        using var sample = new AccessibilitySample();
        sample.Git(sample.Local, "remote", "add", "backup", sample.Remote);
        var (window, workspace) = await sample.OpenAsync();
        var audit = new AccessibilityAudit(window);
        try
        {
            var form = workspace.RemoteForm;
            await ViewAsync(window, 2);
            var remotes = workspace.Branches.RemoteList;
            await CardAsync(audit, window, "add remote", form, () => remotes.Add, () => Press(window, remotes.Add, () => form.IsVisible), elsewhere: 0);
            foreach (var item in new[] { "Rename", "Change address", "Remove" })
                await CardAsync(audit, window, $"{item} remote", form,
                    () => remotes.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "More actions for backup"),
                    () => Choose(window, remotes, "backup", item, () => form.IsVisible), elsewhere: 0);

            workspace.Branches.RemoteList.FocusFetch("backup");
            var push = workspace.PushReview;
            await CardAsync(audit, window, "push", push, () => workspace.SyncButton, () => Press(window, workspace.SyncButton, () => push.IsVisible));
            sample.Git(sample.Local, "branch", "--unset-upstream");
            workspace.Reload();
            await IdleAsync(window);
            await CardAsync(audit, window, "publish", push, () => workspace.SyncButton, () => Press(window, workspace.SyncButton, () => push.IsVisible));
        }
        finally { window.Close(); }
        audit.Verify();
    }

    [AvaloniaFact]
    public async Task PullingAndARefusedPush()
    {
        using var sample = new AccessibilitySample(changes: false);
        sample.Arrive(("README.md", "Orchard\nbegins\n"));
        sample.Git(sample.Local, "fetch", "--quiet");
        var (window, workspace) = await sample.OpenAsync();
        var audit = new AccessibilityAudit(window);
        try
        {
            var pull = workspace.PullReview;
            await CardAsync(audit, window, "pull", pull, () => workspace.SyncButton, () => Press(window, workspace.SyncButton, () => pull.IsVisible));
            sample.Write("src/Tree.cs", "tree\nmine\n");
            sample.Git(sample.Local, "commit", "--quiet", "-am", "Grow the tree");
            workspace.Reload();
            await IdleAsync(window);
            await CardAsync(audit, window, "diverged", pull, () => workspace.SyncButton, () => Press(window, workspace.SyncButton, () => pull.IsVisible));

            // Someone else was first, which only the remote knows.
            sample.Git(sample.Local, "update-ref", "refs/remotes/origin/main", "HEAD~1");
            workspace.Reload();
            await IdleAsync(window);
            await Press(window, workspace.SyncButton, () => workspace.PushReview.IsVisible);
            await Press(window, workspace.PushReview.Push, () => workspace.Refused.IsVisible);
            if (!await PlacedAsync(audit)) audit.Report("[focus] refused push: the focus is nowhere");
            audit.Look("refused push");
            StartAt(workspace.Refused.Pull);
            audit.Walk("refused push");
        }
        finally { window.Close(); }
        audit.Verify();
    }

    [AvaloniaFact]
    public async Task FormsForStashes()
    {
        using var sample = new AccessibilitySample();
        var (window, workspace) = await sample.OpenAsync();
        var audit = new AccessibilityAudit(window);
        try
        {
            var (stashes, form) = (workspace.Stashes, workspace.StashForm);
            await ViewAsync(window, 3);
            await CardAsync(audit, window, "stash changes", form, () => stashes.Create, () => Press(window, stashes.Create, () => form.IsVisible), elsewhere: 0);
            stashes.StashList.SelectedIndex = 0;
            await Until(() => stashes.Details.IsVisible);
            await IdleAsync(window);
            await CardAsync(audit, window, "apply stash", form, () => stashes.Apply, () => Press(window, stashes.Apply, () => form.IsVisible), elsewhere: 0);
        }
        finally { window.Close(); }
        audit.Verify();
    }

    [AvaloniaFact]
    public async Task ConflictsAndTheirResolution()
    {
        using var sample = new AccessibilitySample(changes: false);
        sample.GitExpecting(1, sample.Local, "merge", "feature/login");
        var (window, workspace) = await sample.OpenAsync();
        var audit = new AccessibilityAudit(window);
        try
        {
            var conflicts = workspace.LocalView.Conflicts;
            await Until(() => conflicts.IsEffectivelyVisible);
            StartAt(workspace.Refresh);
            audit.Look("conflicts");
            audit.Walk("conflicts");
            var here = conflicts.Files.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Resolve here…"));
            var resolver = workspace.LocalView.Resolver;
            await Press(window, here, () => resolver.Draft != null);
            await IdleAsync(window);
            if (!resolver.IsKeyboardFocusWithin) audit.Report($"[focus] resolve: opening it leaves the focus on {audit.Focused?.ToString() ?? "nothing"}");
            audit.Look("resolve", foldSidebar: true);
            StartAt(resolver.Cancel);
            audit.Walk("resolve");
            await Press(window, resolver.Edit, () => resolver.Editing);
            if (!resolver.Editor.IsFocused) audit.Report("[focus] resolve: Edit does not put the focus in the text");
            audit.Look("resolve by hand", foldSidebar: true);
            await Press(window, resolver.DropText, () => !resolver.EditArea.IsVisible);
            await Press(window, resolver.Cancel, () => !resolver.IsVisible);
            if (!await PlacedAsync(audit)) audit.Report("[focus] resolve: closing it leaves the focus nowhere");
        }
        finally { window.Close(); }
        audit.Verify();
    }

    [AvaloniaFact]
    public async Task FormsForWorktrees()
    {
        using var sample = new AccessibilitySample();
        var linked = sample.Local + "-linked";
        sample.Git(sample.Local, "worktree", "add", "--quiet", "--detach", linked);
        sample.Git(sample.Local, "worktree", "add", "--quiet", "--detach", sample.Local + "-gone");
        Directory.Delete(sample.Local + "-gone", recursive: true);
        Directory.CreateDirectory(Path.Combine(linked, "bin"));
        var (window, workspace) = await sample.OpenAsync();
        var audit = new AccessibilityAudit(window);
        try
        {
            await ViewAsync(window, 2);
            var list = workspace.Branches.WorktreeList;
            var form = workspace.WorktreeForm;
            await CardAsync(audit, window, "add worktree", form, () => list.Add, () => Press(window, list.Add, () => form.IsVisible && form.Accept.IsEnabled), elsewhere: 0);
            await Press(window, list.Add, () => form.IsVisible);
            form.Fresh.IsChecked = true;
            form.FolderBox.Text = sample.Local;
            await Until(() => form.InputProblem.IsVisible);
            await IdleAsync(window);
            audit.Look("add worktree problem");
            await Press(window, form.Cancel, () => !form.IsVisible);
            var review = workspace.WorktreeReview;
            Control Remove() => list.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == $"Remove worktree {linked}" && b.IsVisible);
            await CardAsync(audit, window, "remove worktree", review, Remove, () => Press(window, (Button)Remove(), () => review.IsVisible), elsewhere: 0);
            await CardAsync(audit, window, "clear worktrees", review, () => list.Clear, () => Press(window, list.Clear, () => review.IsVisible), elsewhere: 0);
        }
        finally { window.Close(); }
        audit.Verify();
    }

    [AvaloniaFact]
    public async Task SubmodulesAndTheirReview()
    {
        using var sample = new AccessibilitySample();
        string InMain(params string[] arguments) => sample.Git(sample.Local, ["-c", "protocol.file.allow=always", .. arguments]);
        InMain("config", "protocol.file.allow", "always");
        foreach (var name in new[] { "seeds", "soil", "tools" })
        {
            sample.Git(sample.Folder, "clone", "--quiet", "--bare", sample.Remote, name + ".git");
            InMain("submodule", "--quiet", "add", $"{sample.Folder}/{name}.git", "libs/" + name);
        }
        sample.Git(Path.Combine(sample.Local, "libs", "tools"), "checkout", "--quiet", "HEAD~1");
        foreach (var name in new[] { "seeds", "soil" })
        {
            InMain("submodule", "--quiet", "deinit", "--force", "libs/" + name);
            Directory.Delete(Path.Combine(sample.Local, ".git", "modules", "libs", name), recursive: true);
        }
        InMain("config", "submodule.libs/seeds.url", $"{sample.Folder}/tools.git");
        Directory.Delete(Path.Combine(sample.Folder, "soil.git"), recursive: true);
        var (window, workspace) = await sample.OpenAsync();
        var audit = new AccessibilityAudit(window);
        try
        {
            await ViewAsync(window, 2);
            var (list, review) = (workspace.Branches.SubmoduleList, workspace.SubmoduleReview);
            list.BringIntoView();
            await IdleAsync(window);
            audit.Look("submodules");
            await CardAsync(audit, window, "update submodules", review, () => list.Update, () => Press(window, list.Update, () => review.IsVisible), elsewhere: 0);
            Control One() => list.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Update submodule libs/tools");
            await CardAsync(audit, window, "blocked submodule", review, One, () => Press(window, (Button)One(), () => review.IsVisible), elsewhere: 0);
            await Press(window, list.Update, () => review.IsVisible);
            foreach (var item in review.Shown.Where(item => item.CanChoose)) item.IsChosen = true;
            await IdleAsync(window);
            audit.Look("submodules chosen");
            review.Confirm.IsChecked = true;
            await Press(window, review.Accept, () => review.Again.IsVisible);
            audit.Look("submodules partly updated");
            audit.Walk("submodules partly updated");
            await Closed(audit, window, "submodules partly updated", () => !review.IsVisible);
            if (!await PlacedAsync(audit)) audit.Report("[focus] submodules partly updated: closing it leaves the focus nowhere");
        }
        finally { window.Close(); }
        audit.Verify();
    }

    [AvaloniaFact]
    public async Task SplitDiffsAndMenusThatOpenOtherPrograms()
    {
        using var sample = new AccessibilitySample();
        sample.Write("src/Tree.cs", $"tree\nleaf\n{new string('x', 200)}\n");
        File.WriteAllBytes(Path.Combine(sample.Local, "data.bin"), [1, 0, 2, 0]);
        sample.Git(sample.Local, "add", "data.bin");
        sample.Git(sample.Local, "commit", "--quiet", "-m", "Add data", "--", "data.bin");
        File.WriteAllBytes(Path.Combine(sample.Local, "data.bin"), [1, 0, 2, 0, 3]);
        var window = await ShowAsync(settings: new SettingsStore { State = new() { SplitDiffs = true, WrapLines = false } });
        (window.Width, window.Height) = (1500, 860);
        await window.OpenAsync(new(sample.Local));
        await IdleAsync(window);
        var workspace = window.ActiveView!.Workspace;
        var audit = new AccessibilityAudit(window);
        try
        {
            var changes = workspace.LocalView;
            var diff = changes.WorkingDiff;
            async Task OpenAsync(string path)
            {
                changes.Select(changes.Model.Files.Single(entry => entry.File.Path == path));
                await Until(() => changes.Open?.File.Path == path && diff.HasContent && !workspace.IsBusy, path);
                await IdleAsync(window);
            }
            async Task MenuAsync(string where, Button button, Func<Avalonia.Controls.Primitives.FlyoutBase?> menu)
            {
                await Press(window, button, () => menu()?.IsOpen == true);
                audit.Look(where);
                await Closed(audit, window, where, () => menu()?.IsOpen != true);
                if (!await PlacedAsync(audit)) audit.Report($"[focus] {where}: closing it leaves the focus nowhere");
            }

            await OpenAsync("src/Tree.cs");
            Assert.Contains(diff.DiffLines.Items, row => row is SplitRow);
            Assert.True(diff.Sideways.IsVisible);
            StartAt(workspace.Refresh);
            audit.Look("split diff");
            audit.Walk("split diff");
            await MenuAsync("open repository", workspace.OpenButton, () => workspace.OpenMenu);
            var file = diff.Tools.Children.OfType<Button>().Single(button => button.Name == "OpenFileButton");
            file.Flyout!.ShowAt(file);
            await IdleAsync(window);
            audit.Look("open file");
            await Closed(audit, window, "open file", () => !file.Flyout.IsOpen);
            await OpenAsync("data.bin");
            var instead = diff.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "OpenInstead");
            Assert.True(diff.ShowsContent);
            Assert.False(instead.IsVisible);
            audit.Look("binary file preview");
            await Press(window, diff.ContentToggle, () => !diff.ShowsContent);
            Assert.True(instead.IsEffectivelyVisible);
            StartAt(workspace.Refresh);
            audit.Look("binary file");
            audit.Walk("binary file");
        }
        finally { window.Close(); }
        audit.Verify();
    }

    [AvaloniaFact]
    public async Task SearchFileHistoryAndLineAuthors()
    {
        using var sample = new AccessibilitySample();
        var (window, workspace) = await sample.OpenAsync();
        var audit = new AccessibilityAudit(window);
        try
        {
            await ViewAsync(window, 1);
            var (history, details) = (workspace.HistoryView, workspace.HistoryView.Details);
            async Task<ICommitList> ListAsync()
            {
                await Until(() => history.Top is HistorySearchView { Model.Searching: false } or LineAuthorsView { Model.Reading: false });
                await IdleAsync(window);
                return history.Top!;
            }
            async Task CheckAsync(string where, ListBox rows, Button back)
            {
                if (!((Control)history.Top!).IsKeyboardFocusWithin) audit.Report($"[focus] {where}: opening it leaves the focus on {audit.Focused?.ToString() ?? "nothing"}");
                StartAt(workspace.Refresh);
                audit.Look(where);
                audit.Walk(where);
                rows.SelectedIndex = rows.SelectedIndex == 0 ? 1 : 0;
                await Until(() => details.IsVisible && !workspace.IsBusy);
                await IdleAsync(window);
                audit.Look($"{where} commit");
                await Press(window, back, () => history.Top == null);
                if (!await PlacedAsync(audit)) audit.Report($"[focus] {where}: going back leaves the focus nowhere");
            }

            history.HistoryFilter.Text = "sidebar";
            await IdleAsync(window);
            audit.Look("search offer");
            StartAt(history.SearchFilters);
            history.SearchFilters.Flyout!.ShowAt(history.SearchFilters);
            await IdleAsync(window);
            audit.Look("search filters");
            await Closed(audit, window, "search filters", () => !history.SearchFilters.Flyout.IsOpen);
            if (!await PlacedAsync(audit)) audit.Report("[focus] search filters: closing them leaves the focus nowhere");
            StartAt(history.HistoryFilter);
            audit.Press(PhysicalKey.Enter);
            var search = (HistorySearchView)await ListAsync();
            await CheckAsync("search results", search.Results, search.BackButton);
            history.HistoryFilter.Text = "";

            async Task FileAsync()
            {
                await CommitAsync(window, 3);
                details.CommitFiles.SelectedIndex = 0;
                await Until(() => details.CommitDiff is { IsVisible: true, HasContent: true });
                await IdleAsync(window);
            }
            await FileAsync();
            await Press(window, workspace.CommitFileHistory, () => history.Top != null);
            search = (HistorySearchView)await ListAsync();
            await CheckAsync("file history", search.Results, search.BackButton);
            await FileAsync();
            await Press(window, workspace.CommitLineAuthors, () => history.Top != null);
            var lines = (LineAuthorsView)await ListAsync();
            await CheckAsync("line authors", lines.Lines, lines.BackButton);

            // From a changed file, going back leads to the changes.
            foreach (var button in new[] { workspace.WorkingFileHistory, workspace.WorkingLineAuthors })
            {
                await ViewAsync(window, 0);
                workspace.LocalView.Select(workspace.LocalView.Model.Files.Single(entry => entry.File.Path == "src/Sidebar.cs"));
                await Until(() => workspace.LocalView.WorkingDiff.HasContent && !workspace.IsBusy);
                await IdleAsync(window);
                await Press(window, button, () => history.Top != null);
                var list = await ListAsync();
                await Press(window, list is LineAuthorsView of ? of.BackButton : ((HistorySearchView)list).BackButton, () => workspace.LocalView.IsVisible);
                if (!await PlacedAsync(audit)) audit.Report($"[focus] {button.Content} of a changed file: going back leaves the focus nowhere");
            }
        }
        finally { window.Close(); }
        audit.Verify();
    }

    // Git and the repository are real here. The host, the vault and the branch on the remote are made up.
    [AvaloniaFact]
    public async Task PullRequestsAndTheirAccount()
    {
        using var sample = new AccessibilitySample(changes: false);
        sample.Write("docs/pull_request_template.md", "## Why\n");
        foreach (var command in new[] { "switch --quiet feature/login", "add docs", "commit --quiet -m Template",
                     "remote add github https://github.com/acme/orchard.git", "update-ref refs/remotes/github/main main",
                     "update-ref refs/remotes/github/feature/login HEAD", "branch --quiet --set-upstream-to=github/feature/login" })
            sample.Git(sample.Local, command.Split(' '));
        using var hub = new FakeGitHub();
        hub.Open.Add(FakeGitHub.Pull(12, "Keep the filter when switching views"));
        hub.Open.Add(FakeGitHub.Pull(9, "Show why a password is refused, and what would be a better one instead of it, in the words of the rule that refused it"));
        var (window, workspace) = await sample.OpenAsync();
        var audit = new AccessibilityAudit(window);
        using var host = new GitHubPullRequests(hub);
        (window.Accounts.Vault, window.Accounts.Hosts) = (new PullRequestTests.Vault(), [host]);
        try
        {
            window.Shell.OpenSettings();
            var settings = (SettingsViewModel)window.Settings.DataContext!;
            settings.Section = settings.Sections.First(section => section.Name == "Hosts");
            await IdleAsync(window);
            var row = settings.Groups.SelectMany(group => group.Rows).OfType<AccountRow>().Single();
            row.OpenCommand.Execute(null);
            await IdleAsync(window);
            StartAt(window.Settings.GetVisualDescendants().OfType<TextBox>().Single(b => b.PlaceholderText == "Access token"));
            audit.Look("connect account");
            audit.Walk("connect account");
            row.Token = "github_pat_audit";
            await row.ConnectCommand.ExecuteAsync(null);
            await IdleAsync(window);
            audit.Look("account");

            await window.OpenAsync(new(sample.Local));
            await IdleAsync(window);
            workspace.Published = new Same();
            await ViewAsync(window, 4);
            var list = workspace.PullRequests;
            await Until(() => list.Model is { IsReading: false, Rows.Count: 2 });
            StartAt(list.Read);
            audit.Look("pull requests");
            audit.Walk("pull requests");
            var form = workspace.PullRequestForm;
            await CardAsync(audit, window, "new pull request", form, () => list.Create, async () =>
            {
                await Press(window, list.Create, () => form.Create.IsEffectivelyEnabled && form.Compare.IsVisible);
                Assert.Equal(("## Why\n", 2), (form.DescriptionBox.Text, form.Compare.Theirs.ItemCount));
            }, elsewhere: 0);
            Assert.Empty(hub.Sent);
        }
        finally { window.Close(); }
        audit.Verify();
    }

    // Azure DevOps has an account for each organization, and says more about a pull request.
    [AvaloniaFact]
    public async Task PullRequestsOnAzureDevOps()
    {
        using var sample = new AccessibilitySample(changes: false);
        foreach (var command in new[] { "switch --quiet feature/login", "remote add azure https://dev.azure.com/contoso/Fruit%20Trees/_git/orchard",
                     "update-ref refs/remotes/azure/main main", "update-ref refs/remotes/azure/feature/login HEAD",
                     "branch --quiet --set-upstream-to=azure/feature/login" })
            sample.Git(sample.Local, command.Split(' '));
        using var hub = new FakeAzure();
        hub.Open.Add(FakeAzure.Pull(12, "Keep the filter when switching views", string.Join(',', FakeAzure.Reviewer("Sam", 10, true, account: "sam@contoso.example"),
            FakeAzure.Reviewer("The team that looks after the fruit trees and all that grows on them", 0, id: FakeAzure.Team, account: "vstfs:///x")), branch: "filter"));
        hub.Policies += "," + FakeAzure.Policy("Work item linking", "rejected", "40e92b44-2fe1-4dd6-b3d8-74a9c21d0c6e");
        var (window, workspace) = await sample.OpenAsync();
        var audit = new AccessibilityAudit(window);
        using var host = new AzurePullRequests(hub);
        (window.Accounts.Vault, window.Accounts.Hosts) = (new PullRequestTests.Vault(), [host]);
        try
        {
            await window.OpenAsync(new(sample.Local));
            await IdleAsync(window);
            window.Shell.OpenSettings();
            var settings = (SettingsViewModel)window.Settings.DataContext!;
            settings.Section = settings.Sections.First(section => section.Name == "Hosts");
            await IdleAsync(window);
            StartAt(window.Settings.GetVisualDescendants().OfType<TextBox>().Single(b => b.PlaceholderText == "dev.azure.com/contoso"));
            var row = settings.Groups.SelectMany(group => group.Rows).OfType<AccountRow>().Single(entry => entry.Label == "dev.azure.com/contoso");
            row.OpenCommand.Execute(null);
            await IdleAsync(window);
            audit.Look("connect organization");
            audit.Walk("connect organization");
            row.Token = "azure_pat_audit";
            await row.ConnectCommand.ExecuteAsync(null);
            await IdleAsync(window);
            audit.Look("organization");

            await window.OpenAsync(new(sample.Local));
            await IdleAsync(window);
            workspace.Published = new Same();
            await ViewAsync(window, 4);
            var list = workspace.PullRequests;
            await Until(() => list.Model is { IsReading: false, Rows.Count: 1 });
            StartAt(list.Read);
            audit.Look("pull requests with policies");
            audit.Walk("pull requests with policies");
            var form = workspace.PullRequestForm;
            await CardAsync(audit, window, "new pull request with reviewers", form, () => list.Create, async () =>
            {
                await Press(window, list.Create, () => form.Create.IsEffectivelyEnabled && form.Compare.IsVisible);
                Assert.Equal(3, form.ReviewerList.ItemCount);
            }, elsewhere: 0);
            Assert.Empty(hub.Sent);
        }
        finally { window.Close(); }
        audit.Verify();
    }

    // The remote is where the last fetch said.
    private sealed class Same : IPublishedBranchReader
    {
        public Task<string?> PublishedTipAsync(Repository trustedRoot, PushRequest request, RemoteAddress address, bool interactive, CancellationToken token) =>
            Task.FromResult<string?>(request.Commit);
    }
}
