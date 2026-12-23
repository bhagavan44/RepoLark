using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace RepoLark.Desktop;

// A virtualized list of rows that each hold one button. Tab stops here once and the arrow keys move between rows,
// including to rows that have not been created yet.
public sealed class RowList : ItemsControl, ICustomKeyboardNavigation
{
    // The item of the last focused row. The row's button is recycled when it scrolls away, so the item is kept.
    private object? _stop;

    public RowList() => AddHandler(KeyDownEvent, Move, RoutingStrategies.Tunnel);

    protected override Type StyleKeyOverride => typeof(ItemsControl);

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        // The base remembers the button itself, and Tab gets stuck on a button that has left the list.
        KeyboardNavigation.SetTabOnceActiveElement(this, null);
        if (e.Source is Button { DataContext: { } item }) _stop = item;
    }

    // Tab coming in lands on the remembered row, or else the first one.
    public (bool handled, IInputElement? next) GetNext(IInputElement element, NavigationDirection direction)
    {
        if (direction is not (NavigationDirection.Next or NavigationDirection.Previous)
            || element is Visual visual && this.IsVisualAncestorOf(visual)) return (false, null);
        var button = ButtonAt(_stop == null ? 0 : Math.Max(0, Items.IndexOf(_stop)));
        return (button != null, button);
    }

    private void Move(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Up or Key.Down)
            || e.Source is not Button { DataContext: { } item }) return;
        e.Handled = true;
        ButtonAt(Items.IndexOf(item) + (e.Key == Key.Down ? 1 : -1))?.Focus(NavigationMethod.Directional);
    }

    private Button? ButtonAt(int index)
    {
        if (index < 0 || index >= ItemCount) return null;
        if (ContainerFromIndex(index) == null)
        {
            ScrollIntoView(index);
            UpdateLayout();
        }
        return ContainerFromIndex(index)?.GetVisualDescendants().OfType<Button>().FirstOrDefault();
    }
}
