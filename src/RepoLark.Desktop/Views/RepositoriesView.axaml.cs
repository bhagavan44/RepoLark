using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RepoLark.Desktop;

public partial class RepositoriesView : UserControl
{
    public RepositoriesView() => InitializeComponent();

    internal event Action<RepositoryItem>? OpenRequested;
    internal event Action<RepositoryItem>? ForgetRequested;

    private static RepositoryItem ItemOf(object? sender) => (RepositoryItem)((Control)sender!).DataContext!;

    private void OpenItem(object? sender, RoutedEventArgs e) => OpenRequested?.Invoke(ItemOf(sender));

    private void ForgetItem(object? sender, RoutedEventArgs e) => ForgetRequested?.Invoke(ItemOf(sender));
}
