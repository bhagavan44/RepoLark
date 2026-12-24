using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// What a push would send and where, under the repository header. After a push that was cut off, it says so instead.
public partial class PushReviewView : UserControl
{
    private PushPlan? _plan;
    private IReadOnlyList<string> _others = [];
    private bool _filling, _ready, _moved, _reading;

    public PushReviewView()
    {
        InitializeComponent();
        TargetBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty && !_filling) Change();
        };
    }

    // True to make the branch follow the destination.
    internal event Action<bool>? PushRequested;
    // Another remote or branch was chosen. Until it was read, nothing can be pushed.
    internal event Action<string, string>? DestinationChanged;
    internal event Action? ReviewRequested;
    internal event Action? CheckRequested;
    internal event Action? CloseRequested;

    // Off while Git runs. The lists stay usable.
    internal bool Ready
    {
        set
        {
            _ready = Buttons.IsEnabled = Options.IsEnabled = value;
            Update();
        }
    }

    internal string Remote => (RemoteBox.SelectedItem as GitRemote)?.Name ?? "";
    internal string Target => TargetBox.Text?.Trim() ?? "";

    // Keeps the view below usable in a short window: a list that scrolls early.
    internal void Fit(double height)
    {
        var compact = height < 600;
        Card.Padding = new(compact ? 12 : 16);
        Parts.Spacing = compact ? 6 : 10;
        Compare.ListHeight = Math.Clamp(height - 520, 86, 220);
        Problem.DetailHeight = Math.Clamp(height - 560, 34, 85);
    }

    private static string Short(string id) => id[..Math.Min(7, id.Length)];

    // Others are the branches the remote has already. Without a note, the last one stays.
    internal void Open(PushPlan plan, IReadOnlyList<string> others, bool first)
    {
        _plan = plan;
        _others = others;
        (_moved, _reading) = (false, false);
        _filling = true;
        RemoteBox.ItemsSource = plan.Remotes;
        RemoteBox.SelectedItem = plan.Remotes.First(remote => remote.Name == plan.Remote.Name);
        RemoteBox.IsVisible = plan.Remotes.Count > 1;
        ToText.Text = RemoteBox.IsVisible ? "To" : $"To {plan.Remote.Name}/";
        // What is being typed is left alone.
        if (Target != plan.Target) TargetBox.Text = plan.Target;
        if (first) FollowBox.IsChecked = !plan.Follows;
        _filling = false;

        var commits = plan.Comparison.Ahead == 1 ? "1 commit" : $"{plan.Comparison.Ahead:N0} commits";
        Title.Text = plan.Known == null ? $"Publish {plan.Branch} to {plan.Destination}?" : plan.Comparison.Relation switch
        {
            BranchRelation.Ahead => $"Push {commits} to {plan.Destination}?",
            BranchRelation.Equal => plan.SeveralAddresses ? $"Push {plan.Branch} to {plan.Destination} again?" : $"{plan.Destination} is up to date",
            BranchRelation.Behind => $"{plan.Destination} is ahead of {plan.Branch}",
            BranchRelation.Unrelated => $"{plan.Branch} and {plan.Destination} share no commit",
            _ => $"{plan.Branch} and {plan.Destination} have diverged"
        };
        var addresses = plan.Remote.PushUrls;
        var place = addresses.Count == 1 ? $"{plan.Remote.Name} ({addresses[0].Display})" : plan.Remote.Name;
        Body.Text = (plan switch
        {
            { Known: null, Tracking: null } => $"Commit {Short(plan.Commit)} goes to {plan.Target} on {place}. What is there now is not known here.",
            { Known: null } => $"Commit {Short(plan.Commit)} goes to a new branch, {plan.Target}, on {place}."
                + (plan.Comparison.Ahead == 0 ? " It has no commits that are not there already." : ""),
            { Comparison.Relation: BranchRelation.Ahead } =>
                $"{plan.Target} on {place} moves forward from {Short(plan.Known)} to {Short(plan.Commit)}.",
            _ => $"{plan.Target} on {place} is at {Short(plan.Known)}, and {plan.Branch} is at {Short(plan.Commit)}."
        }) + (plan.SeveralAddresses ? $" The push goes to {addresses.Count} addresses: {string.Join(", ", addresses.Select(a => a.Display))}. "
            + "Git updates them one by one, so some can have the commits when others do not." : "");
        FollowText.Text = $"Follow {plan.Destination}, so Pull and Push use it";
        AutomationProperties.SetName(FollowBox, FollowText.Text);
        FollowBox.IsVisible = !plan.FollowsTarget;
        Compare.Show(plan.Comparison, plan.Branch, plan.Destination);
        Push.Content = plan.Known == null ? "Publish" : plan.Comparison.Ahead == 0 ? "Push again" : $"Push {commits}";
        Cancel.Content = "Cancel";
        Options.IsVisible = Body.IsVisible = true;
        IsVisible = true;
        Update();
    }

    // The push may have arrived. The remote is asked before anything else is sent.
    internal void ShowUnknown(PushRequest request, string? detail)
    {
        _plan = null;
        Title.Text = "It is not known whether the push arrived";
        Body.Text = $"The push of {Short(request.Commit)} to {request.Destination} was cut off after it began. "
            + $"RepoLark did not try again. Check {request.Remote} to see what is there.";
        Check.Content = $"Check {request.Remote}";
        Cancel.Content = "Close";
        Note.IsVisible = Options.IsVisible = Compare.IsVisible = false;
        Problem.Text = string.IsNullOrEmpty(detail) ? null : "What Git said:";
        Problem.Detail = detail;
        IsVisible = true;
        Update();
    }

    internal void Say(string? note)
    {
        Note.Text = note;
        Note.IsVisible = note != null;
    }

    // The destination is somewhere else than when it was read.
    internal void ShowMoved()
    {
        _moved = true;
        Update();
    }

    // What was typed cannot be read. The reason is Git's or RepoLark's.
    internal void ShowTargetProblem(string? problem)
    {
        TargetProblem.Text = problem;
        TargetProblem.IsVisible = problem != null;
    }

    private void Update()
    {
        var blocked = _plan == null || _reading ? null
            : _moved ? $"{_plan.Destination} has moved since. Review it again before pushing." : _plan.Blocked;
        Blocked.Text = blocked;
        Blocked.IsVisible = blocked != null;
        Compare.IsVisible = _plan is { Comparison: { Ahead: > 0 } or { Behind: > 0 } };
        Push.IsVisible = _plan != null && blocked == null;
        Push.IsEnabled = _ready && !_reading;
        Again.IsVisible = _moved && !_reading;
        Check.IsVisible = _plan == null;
        // Another branch of the remote can be in the way of a new one.
        if (_plan is { Known: null } plan && !_reading && BranchNames.Check(plan.Target, _others.Where(name => name != plan.Target)) is { } reason)
        {
            ShowTargetProblem(reason);
            Push.IsEnabled = false;
        }
        else if (!_reading) ShowTargetProblem(null);
    }

    private void Change()
    {
        _reading = true;
        Update();
        ShowTargetProblem(Target.Length == 0 ? "Enter a branch name." : BranchNames.Check(Target, []));
        if (!TargetProblem.IsVisible) DestinationChanged?.Invoke(Remote, Target);
    }

    private void RemoteChosen(object? sender, SelectionChangedEventArgs e)
    {
        if (!_filling && RemoteBox.SelectedItem != null) Change();
    }

    private void PushClicked(object? sender, RoutedEventArgs e) =>
        PushRequested?.Invoke(FollowBox.IsVisible && FollowBox.IsChecked == true);
    private void CheckClicked(object? sender, RoutedEventArgs e) => CheckRequested?.Invoke();
    private void AgainClicked(object? sender, RoutedEventArgs e) => ReviewRequested?.Invoke();
    private void CancelClicked(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void TargetKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
        if (Push is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }) PushClicked(sender, e);
        e.Handled = true;
    }

    // Escape closes it from any of its controls.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        CloseRequested?.Invoke();
        e.Handled = true;
    }
}
