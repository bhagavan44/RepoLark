using Avalonia.Headless.XUnit;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public sealed class FolderTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-folders-");

    public void Dispose() => _root.Delete(recursive: true);

    private string At(params string[] parts) => Path.Combine([_root.FullName, .. parts]);

    private string Repository(params string[] parts)
    {
        Directory.CreateDirectory(Path.Combine(At(parts), ".git"));
        return At(parts);
    }

    private static RepositoryStatus Status => new("main", "", [], "00000000");

    [Fact]
    public void AFolderTrustsWhatIsInItUntilTheUserSaysOtherwise()
    {
        var one = Repository("code", "one");
        var store = new Store();
        var state = new AppState(store);
        Assert.False(state.IsTrusted(state.Get(one)));

        state.AddFolder(At("code"));
        Assert.True(state.IsTrusted(state.Get(one)));
        Assert.Equal("one", Assert.Single(state.Found([one])).Name);
        Assert.Empty(state.Found([one]));
        var two = Repository("code", "two"); // Added later.
        Assert.True(state.IsTrusted(state.Get(two)));
        state.Found([one, two]);

        var removed = state.Get(two);
        state.Forget(removed);
        Assert.False(state.IsTrusted(state.Get(two)));
        Assert.Empty(state.Found([one, two])); // It does not come back.
        Assert.Equal([two], store.State.Excluded);
        Assert.False(new AppState(store).IsTrusted(new(two)));
        state.Restore(removed);
        Assert.True(state.IsTrusted(removed));

        state.Remember(state.Get(Repository("elsewhere")), Status);
        var gone = state.RemoveFolder(At("code"));
        Assert.Equal(["one", "two"], gone.Select(r => r.Name).Order());
        Assert.False(state.IsTrusted(state.Get(one)));
        Assert.Equal("elsewhere", Assert.Single(state.Repositories).Name); // Trusted on its own.
        state.RestoreFolder(At("code"), gone);
        Assert.Equal(3, state.Repositories.Count);
    }

    [Fact]
    public void ARepositoryThatLeftItsFolderLeavesTheList()
    {
        var one = Repository("code", "one");
        var two = Repository("code", "two");
        var store = new Store();
        var state = new AppState(store);
        state.AddFolder(At("code"));
        state.Found([one, two]);
        state.TogglePin(state.Get(two));
        state.Found([]);
        Assert.Equal(["two"], state.Repositories.Select(r => r.Name)); // Pinned ones stay.

        // A saved entry whose folder is no longer trusted is dropped before Git can run in it.
        var forged = new Store { State = new() { Repositories = [new(one, false, default, FromFolder: true)] } };
        Assert.Empty(new AppState(forged).Repositories);
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task AsksBeforeTrustingAFolderThenListsWhatIsInIt(ThemePreference theme)
    {
        Repository("code", "orchard");
        Repository("code", "team", "meadow");
        var store = new Store();
        var reader = new WindowTests.Reader { Files = [] };
        var window = new MainWindow(reader, store, new SettingsStore { State = new() { Theme = theme } });
        window.Show();
        try
        {
            var panel = window.AddingFolder;
            await panel.OpenAsync(At("code"));
            window.UpdateLayout();
            Assert.True(window.FolderPanel.IsVisible);
            Assert.False(window.Home.IsEffectivelyEnabled);
            Assert.Equal(("2 repositories found.", null), (panel.Summary, panel.Warning));
            Assert.Equal(["orchard", Path.Combine("team", "meadow")], panel.Found);
            Assert.Empty(store.State.Folders); // Nothing is trusted or read yet.
            Assert.Empty(reader.Summaries);
            WindowTests.Capture(window, $"{theme}-folder-confirm");

            panel.ConfirmCommand.Execute(null);
            await WindowTests.WaitFor(() => window.Shell.State.Repositories.Count == 2 && reader.Summaries.Count == 2);
            Assert.False(window.FolderPanel.IsVisible);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-folder-listed");

            // Opening one needs no prompt, and Clone starts in the folder.
            await window.OpenAsync(new(At("code", "orchard")));
            Assert.False(window.ActiveView!.Trust.IsVisible);
            window.Cloning.Open();
            Assert.Equal(At("code"), window.Cloning.Parent);
            window.Cloning.CancelCommand.Execute(null);

            window.Shell.OpenSettings();
            var settings = (SettingsViewModel)window.Settings.DataContext!;
            settings.Section = settings.Sections.Single(s => s.Name == "Safety");
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-folder-safety");
            var trusted = settings.Groups.SelectMany(g => g.Rows).OfType<ActionRow>().Single(r => r.Label == At("code"));
            await trusted.Run.ExecuteAsync(null);
            Assert.Empty(window.Shell.State.Repositories);
            Assert.DoesNotContain(window.Shell.Tabs, t => t is RepositoryTab);
            settings.UndoCommand.Execute(null);
            Assert.Equal(2, window.Shell.State.Repositories.Count);

            settings.Section = settings.Sections.Single(s => s.Name == "General");
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-folder-general");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnlyReviewedAndApprovedTreesAreReadAndRestored()
    {
        var one = Repository("code", "one");
        var two = Repository("code", "two");
        foreach (var path in new[] { one, two })
            File.WriteAllText(Path.Combine(path, ".git", "HEAD"), "ref: refs/heads/main");
        var store = new Store();
        var reader = new WindowTests.Reader { Files = [] };
        var window = new MainWindow(reader, store);
        window.Show();
        try
        {
            await window.ReviewAsync([At("code"), one]);
            var review = Assert.IsType<ScanReview>(window.ScanPanel.DataContext);
            Assert.Equal(2, review.Choices.Count);
            Assert.Equal(0, reader.Calls);
            Assert.Empty(reader.Summaries);
            Assert.Empty(store.State.Repositories);
            foreach (var choice in review.Choices) choice.Selected = true;
            void Click(Avalonia.Controls.Button button) =>
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Click(window.ReviewSelection);
            await WindowTests.WaitFor(() => window.ScanTrust.TrustButton.IsEnabled);
            Assert.Equal(0, reader.Calls);
            Click(window.ScanTrust.TrustButton);
            await WindowTests.WaitFor(() => window.ScanTrust.TrustButton.IsEnabled && window.ScanTrust.Folder == two);
            Click(window.ScanTrust.CancelButton);
            Assert.Equal(1, reader.Calls);
            Assert.Equal(["one"], reader.Summaries);
            var restored = new AppState(store);
            Assert.Equal(one, Assert.Single(restored.Repositories).Path);
            Assert.Empty(restored.Folders);
            Assert.False(restored.IsTrusted(restored.Get(two)));
            Assert.Equal("ref: refs/heads/main", File.ReadAllText(Path.Combine(two, ".git", "HEAD")));
            await window.ReviewAsync([At("code")]);
            var choiceLeft = Assert.Single(review.Choices);
            choiceLeft.Selected = true;
            File.Delete(Path.Combine(two, ".git", "HEAD"));
            Assert.Null(review.Approve(choiceLeft.Candidate));
            Assert.Equal(1, reader.Calls);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task WarnsAboutAFolderThatHoldsFarMoreThanProjects()
    {
        var folder = new FolderViewModel();
        var opening = folder.OpenAsync(Path.GetPathRoot(_root.FullName)!);
        Assert.NotNull(folder.Warning);
        Assert.False(folder.ConfirmCommand.CanExecute(null));
        folder.CancelCommand.Execute(null);
        await opening;
        Assert.False(folder.IsOpen);
    }
}
