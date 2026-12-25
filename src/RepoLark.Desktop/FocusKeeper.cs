using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace RepoLark.Desktop;

// Gives the keyboard a place again when the control that had it goes away or is turned off, such as a button that
// closed its own card, or one that waits while Git runs. Whatever takes the focus itself comes first.
internal sealed class FocusKeeper
{
    private readonly Window _window;
    private Control? _last;
    // Where it was, as a control that is taken out no longer knows.
    private Visual[] _around = [];
    private NavigationMethod _method;
    private Control? _awaited;

    public FocusKeeper(Window window)
    {
        _window = window;
        window.AddHandler(InputElement.GotFocusEvent, Note, RoutingStrategies.Bubble, handledEventsToo: true);
        window.AddHandler(InputElement.LostFocusEvent, (_, e) =>
        {
            if (e.NewFocusedElement == null) Dispatcher.UIThread.Post(Restore, DispatcherPriority.Background);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void Note(object? sender, FocusChangedEventArgs e)
    {
        Await(null);
        if (e.Source is not Control control || control == _window) return;
        (_last, _around, _method) = (control, control.GetVisualAncestors().ToArray(), e.NavigationMethod);
    }

    private void Restore()
    {
        // The system takes the focus along with the window, and brings it back.
        if (_last == null || !_window.IsActive || !_window.IsVisible) return;
        if (_window.FocusManager?.GetFocusedElement() is Control now && now != _window) return;
        if ((IsShown(_last) ? _last : Near()) is not { } target) return;
        if (!target.IsEffectivelyEnabled) Await(target);
        // Without a ring for someone who clicked.
        else target.Focus(_method == NavigationMethod.Pointer ? NavigationMethod.Unspecified : NavigationMethod.Tab);
    }

    private static bool IsShown(Visual visual) => visual.IsEffectivelyVisible && TopLevel.GetTopLevel(visual) != null;

    // The first stop in the smallest part around it that is still on screen.
    private Control? Near() => _around.Where(IsShown).Select(part => part.GetVisualDescendants().OfType<Control>()
        .FirstOrDefault(c => c is { Focusable: true, IsTabStop: true, IsEffectivelyVisible: true, TemplatedParent: null })).FirstOrDefault(c => c != null);

    private void Await(Control? control)
    {
        if (_awaited != null) _awaited.PropertyChanged -= Changed;
        _awaited = control;
        if (_awaited != null) _awaited.PropertyChanged += Changed;
    }

    private void Changed(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != InputElement.IsEffectivelyEnabledProperty) return;
        Await(null);
        Dispatcher.UIThread.Post(Restore, DispatcherPriority.Background);
    }
}
