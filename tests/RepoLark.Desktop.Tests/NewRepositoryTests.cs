using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public sealed class NewRepositoryTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-new-");

    public void Dispose() => _root.Delete(recursive: true);

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root.FullName, name)).FullName;

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    // Makes only the files that say a folder is a repository.
    private sealed class Initializer : IRepositoryInitializer
    {
        public List<NewRepository> Made { get; } = [];
        public Exception? Error { get; set; }
        public bool Wait { get; set; }

        public Task<string> DefaultBranchAsync(CancellationToken token) => Task.FromResult("trunk");

        public async Task InitializeAsync(NewRepository repository, CancellationToken token)
        {
            repository.Verify?.Invoke();
            if (Wait) await Task.Delay(Timeout.Infinite, token);
            if (Error != null) throw Error;
            Directory.CreateDirectory(Path.Combine(repository.Folder, ".git"));
            File.WriteAllText(Path.Combine(repository.Folder, ".git", "HEAD"), $"ref: refs/heads/{repository.Branch}\n");
            Made.Add(repository);
        }
    }

    private static WindowTests.Reader Reader() => new() { Files = [], Branch = new("trunk", "No upstream", [], null) };

    private static MainWindow Show(Store store, WindowTests.Reader reader, IRepositoryInitializer initializer,
        ThemePreference theme = ThemePreference.Light)
    {
        var window = new MainWindow(reader, store, new SettingsStore { State = new() { Theme = theme } });
        window.Initializer = initializer;
        window.Show();
        window.UpdateLayout();
        return window;
    }

    private static async Task TypeFolderAsync(MainWindow window, string folder)
    {
        window.NewRepository.Folder = folder;
        await window.NewRepository.Checking;
        window.UpdateLayout();
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task MakesARepositoryAndOpensItsChangesOnce(ThemePreference theme)
    {
        var folder = Folder("new project ünïcode");
        var taken = Folder("taken");
        File.WriteAllText(Path.Combine(taken, "notes.txt"), "mine");
        var store = new Store();
        var initializer = new Initializer();
        var window = Show(store, Reader(), initializer, theme);
        try
        {
            var home = window.Home;
            var panel = window.NewRepository;
            Assert.True(home.New.IsEnabled && home.FirstNew.IsEffectivelyEnabled);
            window.Width = window.MinWidth;
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-home-empty-minimum");

            Click(home.New);
            await WindowTests.WaitFor(() => panel.Branch == "trunk");
            Assert.True(home.NewPanel.IsVisible);
            Assert.False(home.Page.IsEnabled);
            Assert.False(panel.CreateCommand.CanExecute(null));

            await TypeFolderAsync(window, taken);
            Assert.Equal("This folder is not empty. Choose an empty one.", panel.FolderProblem);
            Assert.False(panel.CreateCommand.CanExecute(null));
            WindowTests.Capture(window, $"{theme}-new-taken");

            await TypeFolderAsync(window, folder);
            panel.Branch = "not valid";
            Assert.NotNull(panel.BranchProblem);
            Assert.Null(panel.Approval);
            Assert.False(panel.CreateCommand.CanExecute(null));
            panel.Branch = "trunk";
            Assert.Contains(panel.Destination!, panel.Approval);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-new-ready");
            Assert.Empty(initializer.Made); // Nothing is made before the button.

            await panel.CreateCommand.ExecuteAsync(null);
            Assert.False(panel.IsOpen);
            var made = Assert.Single(initializer.Made);
            Assert.Equal((panel.Destination, "trunk"), (made.Folder, made.Branch));
            await WindowTests.WaitFor(() => window.ActiveView?.Workspace.Repository != null);
            window.UpdateLayout();
            Assert.False(window.ActiveView!.Trust.IsVisible);
            Assert.True(window.ActiveView.Workspace.LocalView.IsEffectivelyVisible);
            Assert.Equal(made.Folder, Assert.Single(store.State.Repositories).Path);
            Assert.Equal([made.Folder], store.State.OpenTabs);
            WindowTests.Capture(window, $"{theme}-new-opened");
        }
        finally
        {
            window.Close();
        }

        var again = Show(store, Reader(), initializer, theme);
        try
        {
            Assert.Single(again.Shell.State.Repositories);
            Assert.Single(again.Shell.Tabs.OfType<RepositoryTab>());
        }
        finally
        {
            again.Close();
        }
    }

    [AvaloniaFact]
    public async Task SaysWhatFailedAndListsNothing()
    {
        var initializer = new Initializer { Error = new GitException("Git command failed.", "fatal: no room") };
        var reader = Reader();
        var store = new Store();
        var window = Show(store, reader, initializer);
        try
        {
            var panel = window.NewRepository;
            await panel.OpenAsync();
            await TypeFolderAsync(window, Folder("one"));

            await panel.CreateCommand.ExecuteAsync(null);
            Assert.Equal(("Git command failed.", "fatal: no room"), (panel.Error, panel.ErrorDetail));
            Assert.Equal("Git command failed.", window.Home.NewPanel.Error.Text);
            Assert.True(panel.CreateCommand.CanExecute(null)); // Nothing was made, so it can be tried again.

            initializer.Error = new UnauthorizedAccessException();
            await panel.CreateCommand.ExecuteAsync(null);
            Assert.Equal("RepoLark cannot write to that folder.", panel.Error);

            (initializer.Error, initializer.Wait) = (null, true);
            var running = panel.CreateCommand.ExecuteAsync(null);
            Assert.True(panel.IsRunning);
            panel.CancelCommand.Execute(null);
            await running;
            Assert.True(panel.IsOpen);
            Assert.Equal("Stopped. No repository was made.", panel.Error);

            // Made, but the status read that registers it fails.
            (initializer.Wait, reader.Branch, reader.Files, reader.FailStatus) = (false, null, null, true);
            await panel.CreateCommand.ExecuteAsync(null);
            Assert.Single(initializer.Made);
            Assert.Contains("select Add repository", panel.Error);
            Assert.False(panel.CreateCommand.CanExecute(null));
            Assert.Empty(store.State.Repositories);
            Assert.Empty(window.Shell.Tabs.OfType<RepositoryTab>());

            panel.CancelCommand.Execute(null);
            Assert.False(panel.IsOpen);
            Assert.True(window.Home.Page.IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }
}
