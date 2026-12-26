using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;
using Reader = RepoLark.Desktop.Tests.WindowTests.Reader;

namespace RepoLark.Desktop.Tests;

public class WorkflowScreenTests
{
    internal sealed class Workflows : IWorkflowStore
    {
        public IReadOnlyList<Workflow> State { get; set; } = [];
        public IReadOnlyList<Workflow> Load() => State;

        public Task SaveAsync(IReadOnlyList<Workflow> workflows)
        {
            State = workflows;
            return Task.CompletedTask;
        }
    }

    private static string Folder(string name) => Path.Combine(Path.GetTempPath(), "RepoLark-tests", name);

    private static Store Trusted(params string[] names) => new()
    {
        State = new() { Repositories = [.. names.Select(name => new SavedRepository(Folder(name), false, default))] }
    };

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        button.Command?.Execute(button.CommandParameter);
    }

    private static T[] All<T>(Visual root) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Where(control => control.IsEffectivelyVisible).ToArray();

    private static TextBox[] Branches(MainWindow window) =>
        All<TextBox>(window.Workflows).Where(box => box.Classes.Contains("branch")).ToArray();

    private static TextBox[] Days(MainWindow window) =>
        All<TextBox>(window.Workflows).Where(box => box.Classes.Contains("days")).ToArray();

    private static Button[] Stage(MainWindow window, string what) =>
        All<Button>(window.Workflows).Where(button => button.Classes.Contains(what)).ToArray();

    private static CheckBox Repository(MainWindow window, string name) => All<CheckBox>(window.Workflows)
        .Single(box => box.DataContext is AssignRow row && row.Name == name);

    private static string Note(MainWindow window, string name) => ((AssignRow)Repository(window, name).DataContext!).Note;

    private static void Tick(MainWindow window, string name)
    {
        Click(Repository(window, name));
        window.UpdateLayout();
    }

    private static void Add(MainWindow window, string template)
    {
        Click(All<Button>(window.Workflows).Single(b => b.DataContext is WorkflowTemplate t && t.Name == template));
        window.UpdateLayout();
    }

    private static void Undo(MainWindow window)
    {
        Click(window.Workflows.UndoButton);
        window.UpdateLayout();
    }

    private static Reader WithBranches() => new()
    {
        RemoteNames = new()
        {
            ["Orchard"] = ["dev", "staging", "production"],
            ["Meadow"] = ["dev", "production"],
            ["Valley"] = ["main"]
        }
    };

    private static void Open(MainWindow window)
    {
        window.Shell.OpenSettings();
        window.UpdateLayout();
        Click(All<Button>(window.Settings).Single(b => b.Name == "WorkflowsLink"));
        window.UpdateLayout();
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task SetsUpWorkflowsAndSavesAsItGoes(ThemePreference theme)
    {
        var workflows = new Workflows();
        var settings = new SettingsStore { State = new() { Theme = theme } };
        var window = new MainWindow(WithBranches(), Trusted("Orchard", "Meadow", "Valley"), settings, workflows: workflows)
        {
            Width = 1440, Height = 1110
        };
        window.Show();
        try
        {
            Open(window);
            var screen = window.Workflows;
            var model = (WorkflowSetupViewModel)screen.DataContext!;
            Assert.True(screen.IsVisible);
            Assert.False(window.Home.IsVisible);
            Assert.Equal("Changes are saved as you make them", window.StatusBar.Message.Text);
            Assert.True(screen.NoWorkflow.IsVisible);
            Assert.False(screen.ExportButton.IsEnabled);

            Add(window, "Environments");
            var saved = Assert.Single(workflows.State);
            Assert.Equal("Environments", saved.Name);
            Assert.Equal(["dev", "staging", "production"], saved.Stages.Select(s => s.Branch));
            Assert.Equal((CommitTitles.Any, true, MoveBy.ReviewRequest), (saved.CommitTitles, saved.Release.Enabled, saved.MoveBy));
            await WindowTests.WaitFor(() => Note(window, "Orchard").EndsWith("match", StringComparison.Ordinal));
            Assert.Equal("No workflow yet, branches match", Note(window, "Orchard"));
            Assert.Equal("No workflow yet", Note(window, "Valley"));

            Tick(window, "Orchard");
            Tick(window, "Meadow");
            Assert.Equal("All branches found", Note(window, "Orchard"));
            Assert.Equal("No staging branch", Note(window, "Meadow"));
            Assert.Equal("2 repositories", model.Selected!.Count);
            Assert.Equal(2, settings.State.Workflows.Count);
            WindowTests.Capture(window, $"{theme}-workflows");

            // What cannot be used is shown beside it and is not saved.
            Branches(window)[1].Text = "";
            Assert.Equal("Enter a branch name.", model.Selected.Stages[1].Error);
            Assert.Equal("Changes to Environments are not saved until the problem shown is fixed", window.StatusBar.Message.Text);
            Assert.Equal("staging", workflows.State[0].Stages[1].Branch);
            Branches(window)[1].Text = "dev";
            Assert.Equal("dev is already a stage.", model.Selected.Stages[1].Error);
            WindowTests.Capture(window, $"{theme}-workflows-problem");
            Branches(window)[1].Text = "qa";
            Assert.Null(model.Selected.Stages[1].Error);
            Assert.Equal("qa", workflows.State[0].Stages[1].Branch);
            Assert.Equal("Changes are saved as you make them", window.StatusBar.Message.Text);
            Assert.Equal("No qa branch", Note(window, "Orchard"));

            Days(window)[0].Text = "soon";
            Assert.Equal("Enter a number of days from 0 to 3650.", model.Selected.Stages[0].Error);
            Days(window)[0].Text = "30";
            Assert.Equal(30, workflows.State[0].Stages[0].FlagAfterDays);

            screen.MoveChoice.SelectedIndex = 1;
            screen.TitleChoice.SelectedIndex = 0;
            screen.TagFormatBox.Text = "release";
            Assert.NotNull(model.Selected.TagError);
            screen.TagFormatBox.Text = "{major}.{minor}.{patch}";
            Assert.Equal((MoveBy.DirectMerge, CommitTitles.Conventional, "{major}.{minor}.{patch}"),
                (workflows.State[0].MoveBy, workflows.State[0].CommitTitles, workflows.State[0].Release.TagFormat));

            Click(screen.AddStageButton);
            window.UpdateLayout();
            Assert.Equal(4, Branches(window).Length);
            // The new stage has no name yet.
            Assert.Equal(3, workflows.State[0].Stages.Count);
            Branches(window)[3].Text = "hotfix";
            Assert.Equal(4, workflows.State[0].Stages.Count);
            Click(Stage(window, "up")[3]);
            window.UpdateLayout();
            Assert.Equal(["dev", "qa", "hotfix", "production"], workflows.State[0].Stages.Select(s => s.Branch));
            Click(Stage(window, "remove")[2]);
            window.UpdateLayout();
            Assert.Equal("Removed hotfix.", screen.MessageText.Text);
            Assert.Equal(3, workflows.State[0].Stages.Count);
            Undo(window);
            Assert.Equal(["dev", "qa", "hotfix", "production"], workflows.State[0].Stages.Select(s => s.Branch));

            // Moving a repository from another workflow can be taken back.
            Add(window, "Trunk");
            Assert.Equal("Uses Environments", Note(window, "Orchard"));
            Assert.Equal("No workflow yet, branches match", Note(window, "Valley"));
            Tick(window, "Orchard");
            Assert.Equal("Moved Orchard from Environments.", screen.MessageText.Text);
            Assert.Equal("1 repository", model.Selected.Count);
            Undo(window);
            Assert.Equal("Uses Environments", Note(window, "Orchard"));

            screen.WorkflowName.Text = "environments";
            Assert.Equal("Another workflow has this name.", model.Selected.NameError);
            Assert.Equal("Trunk", workflows.State[1].Name);
            screen.WorkflowName.Text = "Trunk";

            model.Selected = model.Drafts[0];
            window.UpdateLayout();
            Click(screen.DeleteWorkflow);
            window.UpdateLayout();
            Assert.Equal("Deleted Environments. Its repositories have no workflow now.", screen.MessageText.Text);
            Assert.Equal("Trunk", Assert.Single(workflows.State).Name);
            Assert.Empty(settings.State.Workflows);
            Undo(window);
            Assert.Equal(["Environments", "Trunk"], workflows.State.Select(w => w.Name));
            Assert.Equal(2, settings.State.Workflows.Count);

            // A team's file.
            var file = Path.Combine(Path.GetTempPath(), $"RepoLark-{Guid.NewGuid():N}.json");
            try
            {
                model.PickExport = () => Task.FromResult<string?>(file);
                model.PickImport = () => Task.FromResult<string?>(file);
                await model.ExportCommand.ExecuteAsync(null);
                Assert.Equal("Saved 2 workflows to a file your team can import.", screen.MessageText.Text);
                Assert.DoesNotContain("Orchard", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));

                await model.ImportCommand.ExecuteAsync(null);
                window.UpdateLayout();
                Assert.True(screen.ImportQuestion.IsVisible);
                Assert.StartsWith("You already have Environments, Trunk.", screen.QuestionText.Text);
                WindowTests.Capture(window, $"{theme}-workflows-import");
                Click(screen.KeepBothImport);
                Assert.Equal(["Environments", "Trunk", "Environments (2)", "Trunk (2)"], workflows.State.Select(w => w.Name));
                Undo(window);
                Assert.Equal(["Environments", "Trunk"], workflows.State.Select(w => w.Name));

                await File.WriteAllTextAsync(file, "{ \"version\": 9 }", TestContext.Current.CancellationToken);
                await model.ImportCommand.ExecuteAsync(null);
                Assert.Equal("The file is version 9. This RepoLark reads version 1. Nothing was changed.", screen.MessageText.Text);
                Assert.Equal(2, workflows.State.Count);
            }
            finally
            {
                File.Delete(file);
            }

            // Done goes back to where the screen was opened from.
            Click(screen.Done);
            Assert.False(screen.IsVisible);
            Assert.True(window.Settings.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task InASmallWindowTheRepositoriesGoUnderTheEditor()
    {
        var workflows = new Workflows { State = [TestEnvironments(MoveBy.ReviewRequest)] };
        var window = new MainWindow(WithBranches(), Trusted("Orchard", "Meadow"), new SettingsStore(), workflows: workflows)
        {
            Width = 960, Height = 600
        };
        window.Show();
        try
        {
            window.Shell.OpenWorkflows();
            window.UpdateLayout();
            await WindowTests.WaitFor(() => Note(window, "Orchard") == "No workflow yet");
            Assert.Equal(1, Grid.GetRow(window.Workflows.Assignments));
            WindowTests.Capture(window, "Light-workflows-small");
        }
        finally
        {
            window.Close();
        }
    }

    private static Workflow TestEnvironments(MoveBy moveBy) =>
        new("w1", "Test environments", [new("s1", "dev", 14), new("s2", "main", 14)]) { MoveBy = moveBy };

    private static AppSettings Following(ThemePreference theme = ThemePreference.Light) =>
        new() { Theme = theme, Workflows = new([new(Folder("Orchard"), "w1")]), AskToReplaceCommits = true };

    private static async Task Click(WorkspaceView workspace, Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WindowTests.WaitFor(() => !workspace.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light, 1100, 720)]
    [InlineData(ThemePreference.Dark, 1100, 720)]
    [InlineData(ThemePreference.Light, 960, 600)]
    public async Task ChangesOnAProtectedBranchCanBeMovedToANewOne(ThemePreference theme, int width, int height)
    {
        var reader = new Reader
        {
            Current = "main",
            Branch = new("main", "origin/main", [], "0000") { Upstream = "origin/main", Ahead = 0, Behind = 0 },
            Files = [new("src/a.cs", "M.")]
        };
        var workflows = new Workflows { State = [TestEnvironments(MoveBy.ReviewRequest)] };
        var window = new MainWindow(reader, Trusted("Orchard"), new SettingsStore { State = Following(theme) },
            workflows: workflows) { RemoteSync = new RemoteWorkTests.Sync(), Width = width, Height = height };
        window.Show();
        try
        {
            window.Shell.Open(Folder("Orchard"));
            var workspace = window.ActiveView!.Workspace;
            await WindowTests.WaitFor(() => !workspace.IsBusy && workspace.Repository != null);
            var view = workspace.LocalView;
            window.UpdateLayout();
            Assert.True(view.ProtectedNotice.IsEffectivelyVisible);
            Assert.StartsWith("main is protected.", view.ProtectedText.Inlines!.Text);
            Assert.True(workspace.BranchLock.IsVisible);
            // The workflow asks for conventional titles.
            Assert.True(view.CommitType.IsVisible);
            view.CommitSubject.Text = "Grow the tree!";
            Assert.True(view.CommitButton.IsEnabled);
            Assert.False(view.CommitPushButton.IsEnabled);
            Assert.Equal("main is protected, so the remote will refuse the push.", view.Model.PushTip);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-{height}-protected");

            Click(view.MoveChanges);
            Assert.Equal("feature/grow-the-tree", view.NewBranchName.Text);
            Assert.Equal("Stay on main", view.StayText.Text);
            window.UpdateLayout();
            Assert.True(view.CommitButton.IsEffectivelyVisible);
            WindowTests.Capture(window, $"{theme}-{height}-protected-name");
            await Click(workspace, view.CreateBranch);
            Assert.Equal("create feature/grow-the-tree", reader.Writes[^1]);
            Assert.Equal("Moved 1 changed file to feature/grow-the-tree.", workspace.BarText.Text);
            Assert.Equal("Grow the tree!", view.CommitSubject.Text);
            await Click(workspace, workspace.BarAction);
            Assert.Equal("create undone feature/grow-the-tree", reader.Writes[^1]);

            // Moving by direct merge protects nothing, and a workflow can leave titles free.
            window.Shell.State.SetWorkflows([TestEnvironments(MoveBy.DirectMerge) with { CommitTitles = CommitTitles.Any }]);
            Assert.False(view.ProtectedNotice.IsVisible);
            Assert.False(workspace.BranchLock.IsVisible);
            Assert.False(view.CommitType.IsVisible);
            Assert.True(view.CommitPushButton.IsEnabled);
            // Without a workflow, the setting decides.
            window.Shell.State.Settings = window.Shell.State.Settings with
            {
                Workflows = new(), CommitTitles = CommitTitles.Conventional
            };
            Assert.True(view.CommitType.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task StageBranchesAreKeptWhenClearingMergedOnes()
    {
        var reader = new Reader
        {
            Current = "topic",
            Report = new("refs/remotes/origin/main", "main",
            [
                new("main", "1") { BaseAhead = 0, BaseBehind = 0 },
                new("dev", "2") { BaseAhead = 0, BaseBehind = 3 },
                new("done", "3") { BaseAhead = 0, BaseBehind = 1 }
            ])
        };
        var workflows = new Workflows { State = [TestEnvironments(MoveBy.ReviewRequest)] };
        var window = new MainWindow(reader, Trusted("Orchard"), new SettingsStore { State = Following() }, workflows: workflows);
        window.Show();
        try
        {
            window.Shell.Open(Folder("Orchard"));
            var workspace = window.ActiveView!.Workspace;
            await WindowTests.WaitFor(() => !workspace.IsBusy && workspace.Repository != null);
            workspace.Nav.SelectedIndex = 2;
            window.UpdateLayout();
            Assert.Equal("1 local branch is already merged into main.", workspace.Branches.MergedText.Text);
            Assert.Equal("done", workspace.Branches.MergedNames.Text);
            WindowTests.Capture(window, "Light-branches-protected");

            // Without the workflow, dev is only another merged branch.
            window.Shell.State.Assign(window.Shell.State.Repositories[0], null);
            Assert.Equal("dev, done", workspace.Branches.MergedNames.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ReplacingIsNeverOfferedOnAProtectedBranch()
    {
        RepositoryStatus Status(int behind) =>
            new("main", "origin/main", [], "a") { Upstream = "origin/main", Ahead = 2, Behind = behind };
        var reader = new Reader { Files = [], Current = "main", Branch = Status(0) };
        var sync = new RemoteWorkTests.Sync { Diverged = "Orchard" };
        sync.Refusals.Enqueue(new SyncException(SyncFailure.Refused, "! [rejected] main (fetch first)"));
        sync.OnFetch = () => reader.Branch = Status(3);
        var workflows = new Workflows { State = [TestEnvironments(MoveBy.ReviewRequest)] };
        var window = new MainWindow(reader, Trusted("Orchard"), new SettingsStore { State = Following() },
            workflows: workflows) { RemoteSync = sync };
        window.Show();
        try
        {
            window.Shell.Open(Folder("Orchard"));
            var workspace = window.ActiveView!.Workspace;
            await WindowTests.WaitFor(() => !workspace.IsBusy && workspace.Repository != null);
            await PushReviewTests.ConfirmAsync(workspace);
            Assert.True(workspace.Refused.IsVisible);
            Assert.False(workspace.Refused.Replace.IsVisible);
            // The same push from a branch nothing protects offers it.
            window.Shell.State.Assign(window.Shell.State.Repositories[0], null);
            Assert.True(workspace.Refused.Replace.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }
}
