using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace RepoLark.Desktop;

// The home tab: every known repository in one table.
public partial class RepositoriesView : UserControl
{
    public RepositoriesView() => InitializeComponent();

    internal event Action<RepositoryItem>? OpenRequested;
    internal event Action<RepositoryItem>? ForgetRequested;
    internal event Action<RepositoryItem>? PinRequested;

    private static RepositoryItem ItemOf(object? sender) => (RepositoryItem)((Control)sender!).DataContext!;

    private void OpenItem(object? sender, RoutedEventArgs e) => OpenRequested?.Invoke(ItemOf(sender));

    // Pinning moves the row, which replaces its button. Focus follows it, so the keyboard can carry on from there.
    private void PinItem(object? sender, RoutedEventArgs e)
    {
        var item = ItemOf(sender);
        var keyboard = ((Control)sender!).Classes.Contains(":focus-visible");
        PinRequested?.Invoke(item);
        UpdateLayout();
        if (List.ContainerFromItem(item) is { } row)
            row.GetVisualDescendants().OfType<ToggleButton>().FirstOrDefault()?.Focus(keyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified);
    }

    private void ForgetItem(object? sender, RoutedEventArgs e) => ForgetRequested?.Invoke(ItemOf(sender));
}
