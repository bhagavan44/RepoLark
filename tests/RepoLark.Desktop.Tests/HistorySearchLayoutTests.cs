using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class HistorySearchLayoutTests
{
    // In the smallest window, also with the largest text and with the button that clears the filters.
    [AvaloniaTheory]
    [InlineData(ThemePreference.Light, 100)]
    [InlineData(ThemePreference.Light, 110)]
    [InlineData(ThemePreference.Light, 125)]
    [InlineData(ThemePreference.Dark, 125)]
    public async Task NothingInTheSearchRowCoversAnother(ThemePreference theme, int size)
    {
        var settings = new SettingsStore { State = new() { Theme = theme, InterfaceSize = size } };
        var window = new MainWindow(new WindowTests.Reader { Files = [] }, settings: settings);
        (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            workspace.Nav.SelectedIndex = 1;
            var history = workspace.HistoryView;
            await WindowTests.WaitFor(() => !workspace.IsBusy && history.History.ItemCount > 0);
            foreach (var text in new[] { "", "layout" })
            {
                history.HistoryFilter.Text = text;
                window.UpdateLayout();
                WindowTests.Capture(window, $"{theme}-{size}-search-row-{text.Length}");
                Assert.Equal(text.Length > 0, history.ClearHistoryFilter.IsVisible);
                // Everything in the row, as it is read.
                Control[] parts = [history.HistoryFilter, history.HistoryCount, history.HistoryKind, history.ClearHistoryFilter, history.SearchFilters];
                var places = parts.Where(p => p.IsVisible).Select(p => (p.Name, Place: new Rect(p.Bounds.Size).TransformToAABB(p.TransformToVisual(history.Browser)!.Value))).ToArray();
                Assert.All(places, p => Assert.True(p.Place.X >= 0 && p.Place.Right <= history.Browser.Bounds.Width + 1, $"{p.Name} is cut off at {p.Place}"));
                foreach (var (i, a) in places.Index())
                    foreach (var b in places.Skip(i + 1))
                    {
                        var both = a.Place.Intersect(b.Place);
                        Assert.False(both is { Width: > 1, Height: > 1 }, $"{a.Name} at {a.Place} and {b.Name} at {b.Place}");
                    }
                Assert.True(history.HistoryFilter.Bounds.Width >= 100, "the search box is too narrow to type in");
                Assert.True(history.HistoryCount.Bounds.Width >= 40, "the count is too narrow to read");
                foreach (var stop in parts.Where(p => p is not TextBlock && p.IsVisible)) Assert.True(stop.Focus(NavigationMethod.Tab), stop.Name);
            }
        }
        finally { window.Close(); }
    }
}
