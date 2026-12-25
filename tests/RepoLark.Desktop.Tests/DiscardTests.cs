using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class DiscardTests
{
    private sealed class Store : IDiscardStore
    {
        public string Folder => "discarded";
        public List<(DiscardRecord Record, int Days)> Saved { get; } = [];
        public bool Full { get; set; }

        public Task SaveAsync(Repository repository, DiscardRecord record, int keepDays)
        {
            if (Full) throw new IOException("The disk is full.");
            Saved.Add((record, keepDays));
            return Task.CompletedTask;
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task DiscardingSavesACopyAndOffersUndo(int mode)
    {
        var reader = new WindowTests.Reader { Files = [new("src/Sidebar.cs", "MM"), new("notes.md", "??"), new("src/Tree.cs", "UU")] };
        var store = new Store();
        var settings = new SettingsStore { State = new() { Theme = (ThemePreference)mode } };
        var window = new MainWindow(reader, settings: settings, discards: store);
        window.Show();
        try
        {
            var theme = window.ActualThemeVariant.Key;
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            var view = workspace.LocalView;
            async Task Click(Button button)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WindowTests.WaitFor(() => !workspace.IsBusy);
            }
            async Task OpenFile(int index)
            {
                view.FileList.SelectedIndex = index;
                await WindowTests.WaitFor(() => !workspace.IsBusy && view.WorkingDiff.HasContent);
                window.UpdateLayout();
            }
            Button[] HunkDiscards() => view.WorkingDiff.DiffLines.GetVisualDescendants().OfType<Button>()
                .Where(b => b.Classes.Contains("discard")).ToArray();

            // A conflict is resolved first.
            await OpenFile(2);
            Assert.False(view.WorkingDiff.DiscardButton.IsEnabled);

            await OpenFile(0);
            await Click(view.WorkingDiff.DiscardButton);
            Assert.Equal("discard src/Sidebar.cs", reader.Writes[^1]);
            Assert.Equal(7, Assert.Single(store.Saved).Days);
            Assert.NotNull(reader.Shown!.Staged);
            Assert.NotNull(reader.Shown.Unstaged);
            Assert.Equal(2, view.FileList.ItemCount);
            Assert.True(workspace.Bar.IsVisible);
            Assert.Equal("Discarded changes in src/Sidebar.cs.", workspace.BarText.Text);
            Assert.Equal("Undo", workspace.BarAction.Content);
            WindowTests.Capture(window, $"{theme}-discarded");
            await Click(workspace.BarAction);
            Assert.Equal("restore src/Sidebar.cs", reader.Writes[^1]);
            Assert.Equal(3, view.FileList.ItemCount);
            Assert.Equal("Restored src/Sidebar.cs.", workspace.BarText.Text);
            Assert.False(workspace.BarAction.IsVisible);

            // Only what is not staged.
            await OpenFile(1);
            Assert.False(view.WorkingDiff.DiscardUnstagedButton.IsVisible);
            await OpenFile(0);
            Assert.True(view.WorkingDiff.DiscardUnstagedButton.IsEffectivelyVisible);
            WindowTests.Capture(window, $"{theme}-discard-unstaged");
            await Click(view.WorkingDiff.DiscardUnstagedButton);
            Assert.Equal("discard unstaged src/Sidebar.cs", reader.Writes[^1]);
            Assert.Equal("Discarded unstaged changes in src/Sidebar.cs.", workspace.BarText.Text);
            await Click(workspace.BarAction);
            Assert.Equal("restore src/Sidebar.cs", reader.Writes[^1]);

            // One hunk, staged or not.
            await OpenFile(0);
            await Click(HunkDiscards()[0]);
            Assert.Equal("discard staged hunk src/Sidebar.cs", reader.Writes[^1]);
            Assert.Equal("Discarded one hunk in src/Sidebar.cs.", workspace.BarText.Text);
            reader.Beside = ["src/Sidebar.cs.restored"];
            await Click(workspace.BarAction);
            Assert.Contains("src/Sidebar.cs.restored", workspace.BarText.Text);
            reader.Beside = [];
            await Click(workspace.BarDismiss);
            Assert.False(workspace.Bar.IsVisible);

            // Without a copy, it asks first, and keeping is one key away.
            store.Full = true;
            await OpenFile(1);
            var writes = reader.Writes.Count;
            await Click(view.WorkingDiff.DiscardButton);
            Assert.Equal(writes, reader.Writes.Count);
            Assert.StartsWith("RepoLark could not keep a copy.", workspace.BarText.Text);
            Assert.False(view.CommitProblem.IsVisible);
            await WindowTests.WaitFor(() => workspace.BarKeep.IsFocused);
            WindowTests.Capture(window, $"{theme}-discard-without-copy");
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.False(workspace.Bar.IsVisible);
            Assert.Equal(writes, reader.Writes.Count);
            await Click(view.WorkingDiff.DiscardButton);
            await Click(workspace.BarAction);
            Assert.Equal("discard notes.md", reader.Writes[^1]);
            Assert.Equal("Discarded changes in notes.md.", workspace.BarText.Text);
            Assert.False(workspace.BarAction.IsVisible); // Nothing to undo with.
            store.Full = false;

            // The setting asks every time, and still keeps a copy.
            settings.State = settings.State with { AskBeforeDiscarding = true, KeepDiscardedDays = 30 };
            window.Shell.State.Settings = settings.State;
            await OpenFile(0);
            writes = reader.Writes.Count;
            await Click(view.WorkingDiff.DiscardButton);
            Assert.Equal(writes, reader.Writes.Count);
            Assert.Equal("Discard changes in src/Sidebar.cs?", workspace.BarText.Text);
            await Click(workspace.BarAction);
            Assert.Equal("discard src/Sidebar.cs", reader.Writes[^1]);
            Assert.Equal(30, store.Saved[^1].Days);
            Assert.Equal("Undo", workspace.BarAction.Content);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            WindowTests.Capture(window, $"{theme}-discarded-small");

            // A file that changed since it was shown is left alone.
            settings.State = settings.State with { AskBeforeDiscarding = false };
            window.Shell.State.Settings = settings.State;
            await Click(workspace.BarAction);
            await OpenFile(0);
            reader.WriteError = new StaleDiffException();
            await Click(view.WorkingDiff.DiscardButton);
            Assert.Equal("The file changed since its diff was read. Nothing was discarded.", view.CommitProblem.Text);
            Assert.False(workspace.Bar.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }
}
