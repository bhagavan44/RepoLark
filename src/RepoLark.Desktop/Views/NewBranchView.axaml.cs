using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Asks for the name of a branch to make at a commit, under the repository header.
public partial class NewBranchView : UserControl
{
    private IReadOnlyList<string> _branches = [];
    private string _on = "";
    private int _changed;
    private bool _ready;
    private Control? _opener;

    public NewBranchView()
    {
        InitializeComponent();
        NameBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) Check();
        };
    }

    // What was shown to the user, and what the branch will be made at. Null while closed.
    internal BranchStart? Start { get; private set; }

    internal event Action<BranchRequest>? CreateRequested;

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
    }

    // Subject is the commit's message when it was picked in the history. Switching to the branch is offered either way.
    internal void Open(BranchStart start, string? subject, Control? opener, bool switching, bool follow)
    {
        _opener = opener;
        Problem.Text = null;
        Title.Text = $"New branch from {start.Name}";
        FollowBox.IsVisible = start.CanFollow;
        FollowText.Text = $"Follow {start.Name}, so Pull and Push use it";
        AutomationProperties.SetName(FollowBox, FollowText.Text);
        FollowBox.IsChecked = start.CanFollow && follow;
        SwitchBox.IsChecked = switching;
        ShowStart(start, subject);
        NameBox.Text = follow ? start.LocalName : null;
        IsVisible = true;
        Check();
        UpdateLayout(); // The first time, the box is not on screen to take the focus until then.
        NameBox.Focus(NavigationMethod.Tab);
        NameBox.SelectAll();
    }

    internal void ShowStart(BranchStart start, string? subject = null)
    {
        Start = start;
        var id = start.Commit[..Math.Min(8, start.Commit.Length)];
        StartText.Text = subject ?? $"Starts at commit {id}";
        ToolTip.SetTip(StartText, subject == null ? start.Commit : $"{start.Commit}\n{subject}");
    }

    // Where the user is now, for what creating the branch will do.
    internal void ShowState(IReadOnlyList<string> branches, string on, int changed)
    {
        (_branches, _on, _changed) = (branches, on, changed);
        Check();
    }

    internal void Close()
    {
        Start = null;
        Problem.Text = null;
        IsVisible = false;
    }

    private void Check()
    {
        var name = NameBox.Text?.Trim() ?? "";
        var problem = name.Length == 0 ? null : BranchNames.Check(name, _branches);
        NameProblem.Text = problem;
        NameProblem.IsVisible = problem != null;
        var switching = SwitchBox.IsChecked == true;
        Create.Content = switching ? "Create and switch" : "Create branch";
        Create.IsEnabled = _ready && name.Length > 0 && problem == null;
        EffectText.Text = !switching ? $"You are on {_on}, and stay there." : _changed == 0 ? $"You are on {_on}."
            : $"You are on {_on}. Your {(_changed == 1 ? "1 changed file comes" : $"{_changed:N0} changed files come")} with you. "
              + "If the switch would write over one, Git refuses and changes nothing.";
    }

    private void ChoiceChanged(object? sender, RoutedEventArgs e) => Check();

    private void Submit()
    {
        Check();
        if (!Create.IsEnabled || Start is not { } start) return;
        CreateRequested?.Invoke(new(NameBox.Text!.Trim(), start)
        {
            Switch = SwitchBox.IsChecked == true, Follow = start.CanFollow && FollowBox.IsChecked == true
        });
    }

    private void CreateClicked(object? sender, RoutedEventArgs e) => Submit();

    private void CancelClicked(object? sender, RoutedEventArgs e)
    {
        Close();
        if (_opener is { IsEffectivelyVisible: true } opener) opener.Focus(NavigationMethod.Tab);
    }

    private void NameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None) Submit();
        else return;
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
