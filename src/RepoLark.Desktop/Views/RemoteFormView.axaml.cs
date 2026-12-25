using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RepoLark.Desktop;

// What a change to a remote touches, and what is asked for it.
internal sealed record RemoteQuestion(string Title, string Accept, string Effect)
{
    public IReadOnlyList<RefFact> Facts { get; init; } = [];
    public string? Warning { get; init; }
    // Where the name starts. Null asks for none.
    public string? Name { get; init; }
    // Where the address starts, for fetching and for pushing. Null asks for none. Empty where nothing may be shown.
    public Func<bool, string>? Address { get; init; }
    // Whether there is a push address of its own to choose.
    public bool BothSides { get; init; }
    // Why it cannot be done, for the address chosen.
    public Func<bool, string?> Blocked { get; init; } = _ => null;
    // What is wrong with the text. Empty when there is only nothing to do yet.
    public Func<string, string?> CheckName { get; init; } = _ => null;
    public Func<string, bool, string?> CheckAddress { get; init; } = (_, _) => null;
    public bool Removes { get; init; }
}

// Adds, renames, changes or removes a remote, under the repository header.
public partial class RemoteFormView : UserControl
{
    private RemoteQuestion? _question;
    private string? _stopped;
    private bool _ready, _filling;
    private Control? _opener;

    public RemoteFormView()
    {
        InitializeComponent();
        foreach (var box in new[] { NameBox, AddressBox })
            box.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty && !_filling) Check();
            };
    }

    // The name, the address, and whether that is the one for pushing.
    internal event Action<string, string, bool>? Accepted;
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

    internal string RemoteName => NameBox.Text?.Trim() ?? "";
    internal string Address => AddressBox.Text?.Trim() ?? "";
    internal bool Push => PushSide.IsChecked == true;

    // Keeps the view below usable in a short window.
    internal void Fit(double height)
    {
        var compact = height < 600;
        Card.Padding = new(compact ? 12 : 16);
        Parts.Spacing = compact ? 6 : 10;
        Scroller.MaxHeight = Math.Clamp(height - 470, 84, 260);
        Problem.DetailHeight = Math.Clamp(height - 560, 34, 85);
    }

    internal void Open(RemoteQuestion question, Control? opener)
    {
        (_question, _opener, _stopped) = (question, opener, null);
        Problem.Text = null;
        Title.Text = question.Title;
        Facts.ItemsSource = question.Facts;
        Warning.Text = question.Warning;
        Warning.IsVisible = question.Warning != null;
        Scroller.IsVisible = question.Facts.Count > 0;
        Scroller.Offset = default;
        EffectText.Text = question.Effect;
        Accept.Content = question.Accept;
        Accept.Classes.Set("primary", !question.Removes);
        Accept.Classes.Set("danger", question.Removes);
        _filling = true;
        NameBox.Text = question.Name;
        FetchSide.IsChecked = true;
        AddressBox.Text = question.Address?.Invoke(false);
        _filling = false;
        IsVisible = true;
        Check();
        UpdateLayout(); // The first time, the box is not on screen to take the focus until then.
        var box = NameBox.IsVisible ? NameBox : AddressBox.IsVisible ? AddressBox : null;
        // The safe answer has the focus when there is nothing to type.
        if (box == null) Cancel.Focus(NavigationMethod.Tab);
        else
        {
            box.Focus(NavigationMethod.Tab);
            box.SelectAll();
        }
    }

    // What was shown is out of date.
    internal void Stop(string reason)
    {
        _stopped = reason;
        Check();
    }

    internal void Close()
    {
        if (!IsVisible) return;
        // Nothing that was typed stays behind.
        (_question, _filling) = (null, true);
        NameBox.Text = AddressBox.Text = null;
        _filling = false;
        Problem.Text = null;
        IsVisible = false;
        Closed?.Invoke();
    }

    private void Check()
    {
        if (_question is not { } question) return;
        var blocked = _stopped ?? question.Blocked(Push);
        Blocked.Text = blocked;
        Blocked.IsVisible = blocked != null;
        NameBox.IsVisible = question.Name != null && blocked == null;
        AddressBox.IsVisible = question.Address != null && blocked == null;
        Sides.IsVisible = question.BothSides && _stopped == null;
        EffectText.IsVisible = Accept.IsVisible = blocked == null;
        Cancel.Content = blocked == null ? "Cancel" : "Close";

        var name = !NameBox.IsVisible ? null : RemoteName.Length == 0 ? "" : question.CheckName(RemoteName);
        var address = !AddressBox.IsVisible ? null : Address.Length == 0 ? "" : question.CheckAddress(Address, Push);
        Say(NameProblem, name);
        Say(AddressProblem, address);
        Accept.IsEnabled = _ready && blocked == null && name == null && address == null;

        static void Say(TextBlock line, string? problem)
        {
            line.Text = problem;
            line.IsVisible = !string.IsNullOrEmpty(problem);
        }
    }

    private void SideChanged(object? sender, RoutedEventArgs e)
    {
        if (_filling || _question is not { Address: { } start }) return;
        _filling = true;
        AddressBox.Text = start(Push);
        _filling = false;
        Check();
    }

    private void AcceptClicked(object? sender, RoutedEventArgs e)
    {
        Check();
        if (Accept is { IsEnabled: true, IsVisible: true }) Accepted?.Invoke(RemoteName, Address, Push);
    }

    private void CancelClicked(object? sender, RoutedEventArgs e)
    {
        Close();
        if (_opener is { IsEffectivelyVisible: true } opener) opener.Focus(NavigationMethod.Tab);
    }

    private void BoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
        AcceptClicked(sender, e);
        e.Handled = true;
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
