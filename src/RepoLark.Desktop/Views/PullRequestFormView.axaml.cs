using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// What the user typed for a branch. It stays when the form closes or the host fails.
internal sealed record PullRequestText(HostedRepository? Target, string Branch, string Title, string Description, bool IsDraft);

// A pull request to look at and write before it is sent, under the repository header.
public partial class PullRequestFormView : UserControl
{
    private enum Stage
    {
        // Something is missing, or it is still being read.
        Waiting,
        Form, Sending, Unknown
    }

    private Stage _stage;
    private HostedRepository? _source;
    private string _branch = "";
    private bool _filling, _moved;
    private Action? _act;

    public PullRequestFormView()
    {
        InitializeComponent();
        foreach (var box in new[] { BranchBox, TitleBox })
            box.PropertyChanged += (_, e) =>
            {
                if (e.Property != TextBox.TextProperty || _filling) return;
                Update();
                if (box == BranchBox) TargetChanged?.Invoke();
            };
    }

    internal event Action? CreateRequested;
    internal event Action? CheckRequested;
    internal event Action? CloseRequested;
    // The commits to show depend on it.
    internal event Action? TargetChanged;

    internal HostedProject? Target => TargetBox.SelectedItem as HostedProject;
    internal string TargetBranch => BranchBox.Text?.Trim() ?? "";
    internal bool IsForm => _stage is not Stage.Waiting;
    internal PullRequestText Typed => new(Target?.Repository, TargetBranch, TitleBox.Text ?? "", DescriptionBox.Text ?? "", DraftBox.IsChecked == true);

    // Keeps the view below usable: the fields scroll, and the buttons under them stay in sight.
    internal void Fit(double height)
    {
        var compact = height < 600;
        Card.Padding = new(compact ? 12 : 16);
        Parts.Spacing = compact ? 6 : 10;
        Scroller.MaxHeight = Math.Clamp(height - 390, 120, 420);
        Compare.ListHeight = Math.Clamp(height - 560, 86, 160);
    }

    // Says what is missing or what is going on. The action is what helps, such as Push.
    internal void ShowWaiting(string title, string text)
    {
        _stage = Stage.Waiting;
        Title.Text = title;
        Body.Text = text;
        IsVisible = true;
        Offer(null, null);
        Problem.Text = null;
        Update();
    }

    internal void Offer(string? action, Action? run)
    {
        Act.Content = action;
        Act.IsVisible = action != null;
        _act = run;
    }

    internal void ShowForm(HostedRepository source, string branch, string commit, IReadOnlyList<HostedProject> targets, PullRequestText text)
    {
        (_stage, _moved) = (Stage.Form, false);
        (_source, _branch) = (source, branch);
        Title.Text = $"New pull request from {branch}";
        Body.Text = $"{source.Path}:{branch} is at {commit[..Math.Min(7, commit.Length)]} on {RemoteHost.Name(source.Type)}, the same as here.";
        _filling = true;
        TargetBox.ItemsSource = targets;
        TargetBox.SelectedItem = targets.FirstOrDefault(target => target.Repository.IsSame(text.Target)) ?? targets[0];
        BranchBox.Text = text.Branch;
        TitleBox.Text = text.Title;
        DescriptionBox.Text = text.Description;
        DraftBox.IsChecked = text.IsDraft;
        _filling = false;
        Compare.IsVisible = false;
        Offer(null, null);
        Problem.Text = null;
        Update();
    }

    internal bool Sending
    {
        get => _stage == Stage.Sending;
        set
        {
            _stage = value ? Stage.Sending : Stage.Form;
            Update();
        }
    }

    // It may be there. The host is asked before it can be sent again.
    internal void ShowUnknown(string text)
    {
        _stage = Stage.Unknown;
        Problem.Text = text;
        Update();
    }

    internal void ShowMoved(string text)
    {
        _moved = true;
        Problem.Text = text;
        Update();
    }

    // What it would bring in. Null when the target is not known here.
    internal void ShowCommits(BranchComparison? comparison, string? note)
    {
        Compare.IsVisible = comparison is { Behind: > 0 };
        if (comparison != null) Compare.Show(comparison with { Ahead = 0, OnlyOurs = [] }, "", _branch);
        Note.Text = note;
        Note.IsVisible = !string.IsNullOrEmpty(note);
    }

    private string? Wrong()
    {
        if (TargetBranch.Length == 0) return "Enter the branch to merge into.";
        if (BranchNames.Check(TargetBranch, []) is { } reason) return reason;
        return Target is { } target && target.Repository.IsSame(_source) && TargetBranch == _branch ? "A branch cannot be merged into itself." : null;
    }

    private void Update()
    {
        var wrong = _stage == Stage.Waiting ? null : Wrong();
        TargetProblem.Text = wrong;
        TargetProblem.IsVisible = wrong != null;
        Scroller.IsVisible = _stage != Stage.Waiting;
        Fields.IsEnabled = _stage == Stage.Form;
        Create.IsVisible = _stage is Stage.Form or Stage.Sending && !_moved;
        Create.IsEnabled = _stage == Stage.Form && wrong == null && !string.IsNullOrWhiteSpace(TitleBox.Text);
        Create.Content = _stage == Stage.Sending ? "Creating…" : DraftBox.IsChecked == true ? "Create draft" : "Create pull request";
        Check.IsVisible = _stage == Stage.Unknown;
        Cancel.Content = _stage == Stage.Unknown ? "Close" : "Cancel";
    }

    private void TargetChosen(object? sender, SelectionChangedEventArgs e)
    {
        if (_filling || Target is not { } target) return;
        // Another repository has its own main branch.
        if (target.DefaultBranch is { } branch && branch != TargetBranch) BranchBox.Text = branch;
        else
        {
            Update();
            TargetChanged?.Invoke();
        }
    }

    private void DraftChanged(object? sender, RoutedEventArgs e) => Update();
    private void CreateClicked(object? sender, RoutedEventArgs e) => CreateRequested?.Invoke();
    private void CheckClicked(object? sender, RoutedEventArgs e) => CheckRequested?.Invoke();
    private void ActClicked(object? sender, RoutedEventArgs e) => _act?.Invoke();
    private void CancelClicked(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    // Escape closes it from any of its controls.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        CloseRequested?.Invoke();
        e.Handled = true;
    }
}
