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
    private bool _waited;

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
        if (IsShown(_last) && !_last.IsEffectivelyEnabled && !_waited)
        {
            Await(_last);
            return;
        }
        // Without a ring for someone who clicked.
        var next = IsShown(_last) && _last.IsEffectivelyEnabled ? Selected(_last) : Near();
        var caret = (next as TextBox)?.CaretIndex ?? 0;
        next?.Focus(_method == NavigationMethod.Pointer ? NavigationMethod.Unspecified : NavigationMethod.Tab);
        // Tab selects all of a text, and the next letter would take its place.
        if (next == _last && next is TextBox text) text.SelectionStart = text.SelectionEnd = text.CaretIndex = caret;
    }

    // An arrow key can choose the next item of a list that is turned off right after it, before the focus gets there.
    private static Control Selected(Control last) =>
        last is ListBoxItem { IsSelected: false, Parent: ListBox { SelectionMode: SelectionMode.Single } list }
            && list.ContainerFromIndex(list.SelectedIndex) is { } chosen && IsShown(chosen) ? chosen : last;

    private static bool IsShown(Visual visual) => visual.IsEffectivelyVisible && TopLevel.GetTopLevel(visual) != null;

    // The first stop in the smallest part around it that is still on screen. Never a button, which the next Enter would press.
    private Control? Near() => _around.Where(IsShown).Select(part => part.GetVisualDescendants().OfType<Control>()
        .FirstOrDefault(c => c is not Button and { Focusable: true, IsTabStop: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true, TemplatedParent: null })).FirstOrDefault(c => c != null);

    private void Await(Control? control)
    {
        if (_awaited != null) _awaited.PropertyChanged -= Changed;
        (_awaited, _waited) = (control, false);
        if (control == null) return;
        control.PropertyChanged += Changed;
        // One that stays off, such as Commit when nothing is left to commit, is not worth waiting for.
        DispatcherTimer.RunOnce(() =>
        {
            if (_awaited != control) return;
            _waited = true;
            Restore();
        }, TimeSpan.FromSeconds(1));
    }

    private void Changed(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != InputElement.IsEffectivelyEnabledProperty) return;
        Await(null);
        Dispatcher.UIThread.Post(Restore, DispatcherPriority.Background);
    }
}
