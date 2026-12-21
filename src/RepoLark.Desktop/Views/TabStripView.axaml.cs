using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using RepoLark.Core;

namespace RepoLark.Desktop;

public partial class TabStripView : UserControl
{
    public TabStripView()
    {
        InitializeComponent();
        Strip.SelectionChanged += (_, _) => BringActiveTabIntoView();
        Scroller.PointerWheelChanged += ScrollSideways;
    }

    private ShellViewModel Shell => (ShellViewModel)DataContext!;

    // Keyboard switching keeps the focus here, because the old tab's content is hidden.
    internal void FocusActiveTab()
    {
        UpdateLayout();
        Strip.ContainerFromItem(Shell.ActiveTab)?.Focus(NavigationMethod.Directional);
    }

    private void BringActiveTabIntoView()
    {
        if (Strip.SelectedItem is not { } tab) return;
        UpdateLayout(); // A tab that was just opened has no container yet.
        Strip.ContainerFromItem(tab)?.BringIntoView();
    }

    private void ScrollSideways(object? sender, PointerWheelEventArgs e)
    {
        var delta = e.Delta.X != 0 ? e.Delta.X : e.Delta.Y;
        var furthest = Math.Max(0, Scroller.Extent.Width - Scroller.Viewport.Width);
        Scroller.Offset = new Vector(Math.Clamp(Scroller.Offset.X - delta * 60, 0, furthest), 0);
        e.Handled = true;
    }

    private void CloseTab(object? sender, RoutedEventArgs e) => Shell.Close((RepositoryTab)((Control)sender!).DataContext!);

    private void ShowHome(object? sender, RoutedEventArgs e) => Shell.ActiveTab = Shell.Home;

    private void ToggleTheme(object? sender, RoutedEventArgs e) => ThemePicker.SelectedIndex =
        (int)(ActualThemeVariant == ThemeVariant.Dark ? ThemePreference.Light : ThemePreference.Dark);
}
