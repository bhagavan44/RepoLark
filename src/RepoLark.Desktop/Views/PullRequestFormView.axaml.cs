using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// What the user typed for a branch. It stays when the form closes or the host fails.
internal sealed record PullRequestText(HostedRepository? Target, string Branch, string Title, string Description, bool IsDraft)
{
    public IReadOnlyList<HostReviewer> Reviewers { get; init; } = [];
}

internal sealed class ReviewerChoice(HostReviewer person, bool isNamesake)
{
    public HostReviewer Person { get; } = person;
    // Two people can have one name.
    public string Name { get; } = isNamesake ? $"{person.Name} ({person.Account ?? person.Id[..8]})" : person.Name;
    public string Tip => Person.Account ?? Person.Name;
    public string ReadName => $"Ask {Name} for a review";
    public bool IsChosen { get; set; }
}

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
    private IReadOnlyList<ReviewerChoice> _reviewers = [];

    public PullRequestFormView()
    {
        InitializeComponent();
        foreach (var box in new[] { BranchBox, TitleBox, DescriptionBox })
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
    internal PullRequestText Typed => new(Target?.Repository, TargetBranch, TitleBox.Text ?? "", DescriptionBox.Text ?? "", DraftBox.IsChecked == true)
        { Reviewers = _reviewers.Where(choice => choice.IsChosen).Select(choice => choice.Person).ToArray() };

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
        ShowReviewers(text.Reviewers);
        _filling = false;
        Compare.IsVisible = false;
        Offer(null, null);
        Problem.Text = null;
        Update();
    }

    // Those of the target. Whoever was ticked stays ticked.
    private void ShowReviewers(IReadOnlyList<HostReviewer> chosen)
    {
        var people = Target?.Reviewers;
        _reviewers = (people ?? []).Select(person => new ReviewerChoice(person, people!.Count(other => other.Name == person.Name) > 1)
            { IsChosen = chosen.Any(one => one.Id == person.Id) }).ToArray();
        ReviewerList.ItemsSource = _reviewers;
        ReviewerPart.IsVisible = people != null;
        ReviewerNote.Text = people is { Count: 0 } ? "RepoLark found nobody in the latest pull requests to offer. Add reviewers on the page of the pull request."
            : "People and teams from the latest pull requests there. Add others on the page of the pull request.";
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
        var (written, longest) = (DescriptionBox.Text?.Length ?? 0, Target?.Repository.LongestDescription ?? int.MaxValue);
        var isLong = _stage != Stage.Waiting && written > longest;
        DescriptionProblem.Text = isLong ? $"{RemoteHost.Name(Target!.Repository.Type)} takes a description of up to {longest:N0} characters. This one has {written:N0}." : null;
        DescriptionProblem.IsVisible = isLong;
        TargetProblem.Text = wrong;
        TargetProblem.IsVisible = wrong != null;
        Scroller.IsVisible = _stage != Stage.Waiting;
        Fields.IsEnabled = _stage == Stage.Form;
        Create.IsVisible = _stage is Stage.Form or Stage.Sending && !_moved;
        Create.IsEnabled = _stage == Stage.Form && wrong == null && !isLong && !string.IsNullOrWhiteSpace(TitleBox.Text);
        Create.Content = _stage == Stage.Sending ? "Creating…" : DraftBox.IsChecked == true ? "Create draft" : "Create pull request";
        Check.IsVisible = _stage == Stage.Unknown;
        Cancel.Content = _stage == Stage.Unknown ? "Close" : "Cancel";
    }

    private void TargetChosen(object? sender, SelectionChangedEventArgs e)
    {
        if (_filling || Target is not { } target) return;
        ShowReviewers(Typed.Reviewers);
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
