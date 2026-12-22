using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RepoLark.Desktop;

// Every known repository, beside the open one.
public partial class SidebarView : UserControl
{
    public SidebarView() => InitializeComponent();

    private ShellViewModel Shell => (ShellViewModel)DataContext!;

    internal void ShowCollapsed(bool collapsed)
    {
        SideList.IsVisible = !collapsed;
        Expand.IsVisible = collapsed;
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
