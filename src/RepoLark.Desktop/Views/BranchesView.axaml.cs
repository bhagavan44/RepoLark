using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RepoLark.Desktop;

public partial class BranchesView : UserControl
{
    public BranchesView() => InitializeComponent();

    internal event Action<string>? SwitchRequested;
    internal event Action? CleanupRequested;

    private void SwitchClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BranchRow row }) SwitchRequested?.Invoke(row.Name);
    }

    private void CleanupClicked(object? sender, RoutedEventArgs e) => CleanupRequested?.Invoke();
}
