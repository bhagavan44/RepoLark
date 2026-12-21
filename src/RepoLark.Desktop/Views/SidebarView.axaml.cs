using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RepoLark.Desktop;

// Every known repository, beside the open one.
public partial class SidebarView : UserControl
{
    public SidebarView() => InitializeComponent();

    private ShellViewModel Shell => (ShellViewModel)DataContext!;

    private void OpenItem(object? sender, RoutedEventArgs e) => Shell.Open(((RepositoryItem)((Control)sender!).DataContext!).Path);

    private void ShowHome(object? sender, RoutedEventArgs e) => Shell.ActiveTab = Shell.Home;
}
