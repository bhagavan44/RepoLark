using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RepoLark.Desktop;

internal sealed record RefFact(string Label, string Value)
{
    public string Automation => $"{Label}: {Value}";
}

// What is known about one branch or tag, before it is deleted.
public partial class RefReviewView : UserControl
{
    private bool _ready;
    private Control? _opener;

    public RefReviewView() => InitializeComponent();

    internal event Action? DeleteRequested;
    internal event Action? Closed;

    // Off while Git runs.
    internal bool Ready
    {
        set
        {
            _ready = value;
            Update();
        }
    }

    // Keeps the view below usable in a short window.
    internal void Fit(double height)
    {
        var compact = height < 600;
        Details.MaxHeight = compact ? 100 : 180;
        Card.Padding = new(compact ? 12 : 16);
        Parts.Spacing = compact ? 6 : 10;
    }

    internal void Open(string title, IReadOnlyList<RefFact> facts, string effect, string accept, string? blocked, Control? opener,
        bool confirm = false)
    {
        _opener = opener;
        Problem.Text = null;
        Title.Text = title;
        Facts.ItemsSource = facts;
        Details.Offset = default;
        Confirm.IsChecked = false;
        Confirm.IsVisible = confirm;
        EffectText.Text = effect;
        Delete.Content = accept;
        IsVisible = true;
        Block(blocked);
        UpdateLayout(); // The first time, the button is not on screen to take the focus until then.
        // The safe answer has the focus.
        Cancel.Focus(NavigationMethod.Tab);
    }

    // Says why it cannot be deleted. Null allows it.
    internal void Block(string? reason)
    {
        if (reason != null) Confirm.IsVisible = false;
        Blocked.Text = reason;
        Blocked.IsVisible = reason != null;
        EffectText.IsVisible = Delete.IsVisible = reason == null;
        Cancel.Content = reason == null ? "Cancel" : "Close";
        Update();
    }

    private void ConfirmationChanged(object? sender, RoutedEventArgs e) => Update();

    private void Update() => Delete.IsEnabled = _ready && !Blocked.IsVisible && (!Confirm.IsVisible || Confirm.IsChecked == true);

    internal void Close()
    {
        if (!IsVisible) return;
        Problem.Text = null;
        IsVisible = false;
        Closed?.Invoke();
    }

    private void DeleteClicked(object? sender, RoutedEventArgs e) => DeleteRequested?.Invoke();

    private void CancelClicked(object? sender, RoutedEventArgs e)
    {
        Close();
        if (_opener is { IsEffectivelyVisible: true } opener) opener.Focus(NavigationMethod.Tab);
    }

    // Escape closes it from any of its controls.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        CancelClicked(this, e);
        e.Handled = true;
    }
}
