using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RepoLark.Desktop;

// Asks for the new name of a branch, or the name and message of a tag, under the repository header.
public partial class RefFormView : UserControl
{
    private bool _ready;
    private Control? _opener;
    private Func<string, string?>? _check;
    private Func<string, bool, string>? _effect;

    public RefFormView()
    {
        InitializeComponent();
        foreach (var box in new[] { NameBox, MessageBox })
            box.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty) Check();
            };
    }

    // The name, and the message or null without one.
    internal event Action<string, string?>? Accepted;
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
        MessageBox.Height = compact ? 52 : 84;
    }

    // check says why a name cannot be used, or null. effect says what accepting it does, given the name and whether
    // there is a message. Without a name to start from, a tag is asked for.
    internal void Open(string title, string? name, Func<string, string?> check, Func<string, bool, string> effect, Control? opener)
    {
        var renaming = name != null;
        (_opener, _check, _effect) = (opener, null, null);
        Problem.Text = null;
        Title.Text = title;
        NameBox.PlaceholderText = renaming ? "Branch name" : "Tag name";
        AutomationProperties.SetName(NameBox, renaming ? "New name of the branch" : "Name of the new tag");
        MessageBox.IsVisible = !renaming;
        Accept.Content = renaming ? "Rename branch" : "Create tag";
        (NameBox.Text, MessageBox.Text) = (name, null);
        (_check, _effect) = (check, effect);
        IsVisible = true;
        Check();
        UpdateLayout(); // The first time, the box is not on screen to take the focus until then.
        NameBox.Focus(NavigationMethod.Tab);
        NameBox.SelectAll();
    }

    // The commit the branch or tag is at. Subject is its message when that is known.
    internal void ShowAt(string commit, string? subject)
    {
        AtText.Text = subject ?? $"At commit {commit[..Math.Min(8, commit.Length)]}";
        ToolTip.SetTip(AtText, subject == null ? commit : $"{commit}\n{subject}");
    }

    internal void Close()
    {
        if (!IsVisible) return;
        (_check, _effect) = (null, null);
        Problem.Text = null;
        IsVisible = false;
        Closed?.Invoke();
    }

    // Also called when the repository was read again while the name is being typed.
    internal void Check()
    {
        if (_check == null || _effect == null) return;
        var name = NameBox.Text?.Trim() ?? "";
        var problem = name.Length == 0 ? null : _check(name);
        NameProblem.Text = problem;
        NameProblem.IsVisible = !string.IsNullOrEmpty(problem);
        Accept.IsEnabled = _ready && name.Length > 0 && problem == null;
        EffectText.Text = _effect(name, !string.IsNullOrWhiteSpace(MessageBox.Text));
    }

    private void Submit()
    {
        Check();
        if (!Accept.IsEnabled) return;
        Accepted?.Invoke(NameBox.Text!.Trim(), string.IsNullOrWhiteSpace(MessageBox.Text) ? null : MessageBox.Text);
    }

    private void AcceptClicked(object? sender, RoutedEventArgs e) => Submit();

    private void CancelClicked(object? sender, RoutedEventArgs e)
    {
        Close();
        if (_opener is { IsEffectivelyVisible: true } opener) opener.Focus(NavigationMethod.Tab);
    }

    private void NameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
        Submit();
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
