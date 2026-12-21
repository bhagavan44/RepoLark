using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace RepoLark.Desktop;

public partial class QuickJumpView : UserControl
{
    public QuickJumpView()
    {
        InitializeComponent();
        // Tunnel, so the arrows move the selection before the text box takes them for the caret.
        AddHandler(KeyDownEvent, Keys, RoutingStrategies.Tunnel);
        List.AddHandler(TappedEvent, (_, e) =>
        {
            if ((e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is JumpResult result)
                Chosen?.Invoke(result);
        });
    }

    internal event Action<JumpResult>? Chosen;

    private QuickJumpViewModel? Model => DataContext as QuickJumpViewModel;

    internal void FocusSearch() => Input.Focus();

    private void Keys(object? sender, KeyEventArgs e)
    {
        if (Model is not { } model || e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key is Key.Down or Key.Up)
        {
            model.Step(e.Key == Key.Down ? 1 : -1);
            if (model.Selected != null) List.ScrollIntoView(model.Selected);
        }
        else if (e.Key == Key.Enter && model.Selected != null) Chosen?.Invoke(model.Selected);
        else return;
        e.Handled = true;
    }
}
