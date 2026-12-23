using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace RepoLark.Desktop;

// Every known repository, beside the open one.
public partial class SidebarView : UserControl
{
    public SidebarView()
    {
        InitializeComponent();
        List.PropertyChanged += (_, change) =>
        {
            if (change.Property == ItemsControl.ItemsSourceProperty) RevealActive();
        };
    }

    // A tab switch or filter change can put the current repository outside the realized rows.
    private bool _revealPending;

    internal void RevealActive()
    {
        if (_revealPending) return;
        _revealPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _revealPending = false;
            if (!List.IsEffectivelyVisible || DataContext is not ShellViewModel { ActiveTab: RepositoryTab tab }) return;
            var index = List.Items.IndexOf(tab.Item);
            if (index >= 0) List.ScrollIntoView(index);
        }, DispatcherPriority.Loaded);
    }

    private ShellViewModel Shell => (ShellViewModel)DataContext!;

    internal void ShowCollapsed(bool collapsed)
    {
        SideList.IsVisible = !collapsed;
        Expand.IsVisible = collapsed;
        if (!collapsed) RevealActive();
    }

    // The button pressed is hidden by this, so its opposite takes the focus.
    private void ToggleCollapsed(object? sender, RoutedEventArgs e)
    {
        var collapsing = sender == Collapse;
        var settings = Shell.State.Settings;
        Shell.State.Settings = settings with { SidebarCollapsed = collapsing };
        (collapsing ? Expand : Collapse).Focus();
    }

    private void OpenItem(object? sender, RoutedEventArgs e) => Shell.Open(((RepositoryItem)((Control)sender!).DataContext!).Path);

}
