using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RepoLark.Desktop;

// What removing a worktree, or clearing entries, takes away.
internal sealed record WorktreeQuestion(string Title, string Body, string Accept)
{
    public IReadOnlyList<RefFact> Facts { get; init; } = [];
    public string? ListTitle { get; init; }
    public IReadOnlyList<string> Items { get; init; } = [];
    // Has to be ticked first. Null needs nothing.
    public string? Confirm { get; init; }
    public string? Blocked { get; init; }
}

// The last look before a worktree or its entry goes, under the repository header.
public partial class WorktreeReviewView : UserControl
{
    private WorktreeQuestion? _question;
    private bool _ready, _outdated;
    private Control? _opener;

    public WorktreeReviewView() => InitializeComponent();

    // Whether what had to be confirmed was.
    internal event Action<bool>? Accepted;
    internal event Action? ReviewRequested;
    internal event Action? Closed;

    // Off while Git runs.
    internal bool Ready
    {
        set
        {
            _ready = value;
            Check();
        }
    }

    // Keeps the view below usable in a short window.
    internal void Fit(double height)
    {
        var compact = height < 600;
        Card.Padding = new(compact ? 12 : 16);
        Parts.Spacing = compact ? 6 : 10;
        Scroller.MaxHeight = Math.Clamp(height - 340, 84, 340);
        Problem.DetailHeight = Math.Clamp(height - 560, 34, 85);
    }

    internal void Open(WorktreeQuestion question, Control? opener)
    {
        (_question, _opener, _outdated) = (question, opener, false);
        Problem.Text = null;
        Title.Text = question.Title;
        Body.Text = question.Body;
        Facts.ItemsSource = question.Facts;
        ListTitle.Text = question.ListTitle;
        Avalonia.Automation.AutomationProperties.SetName(Items, question.ListTitle ?? "");
        Items.ItemsSource = question.Items;
        ListPart.IsVisible = question.Items.Count > 0;
        Confirm.IsChecked = false;
        ConfirmText.Text = question.Confirm;
        Avalonia.Automation.AutomationProperties.SetName(Confirm, question.Confirm ?? "");
        Accept.Content = question.Accept;
        IsVisible = true;
        Check();
        UpdateLayout(); // The first time, the button is not on screen to take the focus until then.
        Scroller.Offset = default;
        // The safe answer has the focus.
        Cancel.Focus(NavigationMethod.Tab);
    }

    // What was shown is out of date.
    internal void Outdate()
    {
        _outdated = true;
        Check();
    }

    internal void Close()
    {
        if (!IsVisible) return;
        _question = null;
        Problem.Text = null;
        IsVisible = false;
        Closed?.Invoke();
    }

    private void Check()
    {
        if (_question is not { } question) return;
        var possible = question.Blocked == null && !_outdated;
        Blocked.Text = _outdated ? "Something changed since you reviewed this. Review it again." : question.Blocked;
        Blocked.IsVisible = !possible;
        Body.IsVisible = Accept.IsVisible = possible;
        Confirm.IsVisible = possible && question.Confirm != null;
        Again.IsVisible = !possible;
        Again.IsEnabled = Confirm.IsEnabled = _ready;
        Accept.IsEnabled = _ready && possible && (question.Confirm == null || Confirm.IsChecked == true);
        Cancel.Content = possible ? "Cancel" : "Close";
    }

    private void ConfirmChanged(object? sender, RoutedEventArgs e) => Check();

    private void AcceptClicked(object? sender, RoutedEventArgs e)
    {
        Check();
        if (Accept is { IsEnabled: true, IsVisible: true }) Accepted?.Invoke(Confirm.IsChecked == true);
    }

    private void AgainClicked(object? sender, RoutedEventArgs e) => ReviewRequested?.Invoke();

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
