using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class HistoryActionTests
{
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ActsOnTheCommitBesideTheList(ThemePreference theme)
    {
        var reader = new WindowTests.Reader { Files = [] };
        var window = new MainWindow(reader, settings: new SettingsStore { State = new() { Theme = theme } });
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            var history = workspace.HistoryView;
            var details = history.Details;
            async Task Idle() => await WindowTests.WaitFor(() => !workspace.IsBusy);
            async Task Select(int index)
            {
                history.History.SelectedIndex = index;
                await WindowTests.WaitFor(() => !workspace.IsBusy && details.IsVisible);
                window.UpdateLayout();
            }
            async Task Pick(string branch)
            {
                var menu = Assert.IsType<MenuFlyout>(details.CherryPickButton.Flyout);
                var item = menu.Items.Cast<MenuItem>().Single(i => ((TextBlock)i.Header!).Text == branch);
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Idle();
            }

            workspace.Nav.SelectedIndex = 1;
            await Idle();
            window.UpdateLayout();
            Assert.True(history.NoDetails.IsEffectivelyVisible);
            await Select(1);
            // The list stays beside the details.
            Assert.True(history.History.IsEffectivelyVisible);
            Assert.False(history.Back.IsVisible);
            WindowTests.Capture(window, $"{theme}-history-details");

            Click(details.CopyHash);
            await WindowTests.WaitFor(() => workspace.Bar.IsVisible);
            Assert.Equal(((Commit)details.DataContext!).Id, await window.Clipboard!.TryGetTextAsync());
            Assert.StartsWith("Copied ", workspace.BarText.Text);

            await Pick("main");
            Assert.StartsWith("cherry-pick ", reader.Writes[^1]);
            Assert.EndsWith(" main", reader.Writes[^1]);
            Assert.Contains("switched to it", workspace.BarText.Text);
            Click(workspace.BarAction);
            await Idle();
            Assert.Equal("undo cherry-pick 22222222", reader.Writes[^1]);
            Assert.StartsWith("Cherry-pick undone.", workspace.BarText.Text);

            reader.PickError = new RefusedException("This would conflict, so nothing was changed.");
            await Select(1);
            await Pick("main");
            Assert.Equal("This would conflict, so nothing was changed.", history.Problem.Text);
            Assert.True(history.Problem.IsEffectivelyVisible);
            reader.PickError = null;

            await Select(1);
            var commit = (Commit)details.DataContext!;
            Click(details.RevertButton);
            await Idle();
            Assert.Equal($"revert {commit.ShortId}", reader.Writes[^1]);
            Assert.True(workspace.LocalView.IsVisible);
            Assert.Equal($"Revert \"{commit.Subject}\"", workspace.LocalView.CommitSubject.Text);
            Assert.Contains(commit.Id, workspace.LocalView.CommitDescription.Text);

            // A merge asks which parent it is compared with.
            workspace.LocalView.CommitSubject.Text = workspace.LocalView.CommitDescription.Text = "";
            workspace.Nav.SelectedIndex = 1;
            await Idle();
            await Select(199);
            commit = (Commit)details.DataContext!;
            var writes = reader.Writes.Count;
            Click(details.RevertButton);
            await Idle();
            Assert.Equal(writes, reader.Writes.Count);
            var parents = Assert.IsType<MenuFlyout>(details.RevertButton.Flyout).Items.Cast<MenuItem>().ToArray();
            Assert.Equal([$"Changes since parent 1, {commit.Parents[0][..8]} (merged into)",
                $"Changes since parent 2, {commit.Parents[1][..8]} (merged in)"], parents.Select(p => p.Header));
            WindowTests.Capture(window, $"{theme}-history-merge");
            var onto = Assert.IsType<MenuFlyout>(details.CherryPickButton.Flyout).Items.Cast<MenuItem>()
                .Single(i => ((TextBlock)i.Header!).Text == "main");
            ((MenuItem)onto.Items[1]!).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Idle();
            Assert.Equal($"cherry-pick {commit.ShortId} main parent 2", reader.Writes[^1]);
            await Select(199);
            parents = Assert.IsType<MenuFlyout>(details.RevertButton.Flyout).Items.Cast<MenuItem>().ToArray();
            parents[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Idle();
            Assert.Equal($"revert {commit.ShortId} parent 1", reader.Writes[^1]);
            Assert.Contains($"changes made to {commit.Parents[0]}", workspace.LocalView.CommitDescription.Text);
        }
        finally
        {
            window.Close();
        }
    }
}
