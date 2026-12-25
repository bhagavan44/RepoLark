using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

public partial class BranchesView : UserControl
{
    public BranchesView()
    {
        InitializeComponent();
        // Rows take Enter to open and close themselves, so it is read on the way down.
        Refs.AddHandler(KeyDownEvent, RefKeyDown, RoutingStrategies.Tunnel);
    }

    internal event Action<string>? SwitchRequested;
    internal event Action? CleanupRequested;
    // A branch is wanted from this one, or from a tag. The control gets the focus back.
    internal event Action<BranchStart, Control>? StartRequested;

    private void LocalStartClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BranchRow row } button)
            StartRequested?.Invoke(new(row.Tip, "refs/heads/" + row.Name), button);
    }

    private void RefStartClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: RefNode { Start: { } start } } button) StartRequested?.Invoke(start, button);
    }

    private void RefKeyDown(object? sender, KeyEventArgs e)
    {
        // Enter on a button inside a row presses that button.
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || e.Source is Button
            || Refs.SelectedItem is not RefNode { Start: { } start }) return;
        StartRequested?.Invoke(start, Refs.TreeContainerFromItem(Refs.SelectedItem) ?? Refs);
        e.Handled = true;
    }

    private void SwitchClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BranchRow row }) SwitchRequested?.Invoke(row.Name);
    }

    private void CleanupClicked(object? sender, RoutedEventArgs e) => CleanupRequested?.Invoke();
}
