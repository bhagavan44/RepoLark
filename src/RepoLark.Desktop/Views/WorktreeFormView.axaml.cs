using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Something a worktree can start from. Text is how it reads in the list.
internal sealed record WorktreeSource(BranchStart Start, string Text)
{
    public override string ToString() => Text;
}

// What is offered for a new worktree. Taken are the names a new branch cannot have.
internal sealed record WorktreeOffer(IReadOnlyList<WorktreeSource> Branches, IReadOnlyList<WorktreeSource> Starts, IReadOnlyList<string> Taken);

// What was chosen. Folder is where it really goes, with links followed.
internal sealed record WorktreeChoice(string Folder, string Branch, BranchStart Start, bool IsNew, bool Follow);

// Where a new worktree goes and what it has checked out, under the repository header.
public partial class WorktreeFormView : UserControl
{
    private WorktreeOffer _offer = new([], [], []);
    private bool _ready, _filling, _ownFolder;
    private Control? _opener;
    // The folder that was looked at last, where it leads, and what is wrong with it.
    private (string Text, string Folder, string? Problem)? _looked;

    public WorktreeFormView()
    {
        InitializeComponent();
        NameBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty && !_filling) Update();
        };
        FolderBox.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty || _filling) return;
            // Typing a place of one's own stops it following the branch.
            _ownFolder = Folder.Length > 0;
            Check();
            LookRequested?.Invoke();
        };
    }

    internal event Action<WorktreeChoice>? Accepted;
    internal event Action? Closed;
    // The folder has to be looked at.
    internal event Action? LookRequested;
    // The branch changed, so another folder is to be proposed.
    internal event Action<string>? ProposalRequested;
    internal Func<Task<string?>> PickFolder { get; set; } = () => Task.FromResult<string?>(null);

    // Off while Git runs.
    internal bool Ready
    {
        set
        {
            _ready = value;
            Choices.IsEnabled = value;
            Check();
        }
    }

    internal string Folder => FolderBox.Text?.Trim() ?? "";
    private bool IsNew => Fresh.IsChecked == true;
    private BranchStart? Start => (Source.SelectedItem as WorktreeSource)?.Start;
    private string BranchName => IsNew ? NameBox.Text?.Trim() ?? "" : Start?.Name ?? "";

    // Keeps the view below usable in a short window.
    internal void Fit(double height)
    {
        var compact = height < 600;
        Card.Padding = new(compact ? 12 : 16);
        Parts.Spacing = compact ? 6 : 10;
        Scroller.MaxHeight = Math.Clamp(height - 330, 120, 420);
        Problem.DetailHeight = Math.Clamp(height - 560, 34, 85);
    }

    internal void Open(WorktreeOffer offer, BranchStart? chosen, Control? opener)
    {
        (_offer, _opener, _ownFolder, _looked) = (offer, opener, false, null);
        Problem.Text = null;
        _filling = true;
        NameBox.Text = FolderBox.Text = null;
        Existing.IsEnabled = offer.Branches.Count > 0;
        var existing = chosen == null ? offer.Branches.Count > 0 : offer.Branches.Any(source => source.Start.Ref == chosen.Ref);
        (Existing.IsChecked, Fresh.IsChecked) = (existing, !existing);
        _filling = false;
        Fill(chosen);
        IsVisible = true;
        UpdateLayout(); // The first time, the controls are not on screen to take the focus until then.
        Scroller.Offset = default;
        if (chosen == null) Source.Focus(NavigationMethod.Tab);
        else if (IsNew) NameBox.Focus(NavigationMethod.Tab);
        else FolderBox.Focus(NavigationMethod.Tab);
    }

    // The branches were read again. What was chosen stays, unless it moved or can no longer be taken.
    internal void Refresh(WorktreeOffer offer)
    {
        var (before, name, follow) = (Start, NameBox.Text, FollowBox.IsChecked);
        // A commit does not move, but it is only offered while it is selected in History.
        if (before is { Ref: null } && Source.SelectedItem is WorktreeSource commit && !offer.Starts.Contains(commit))
            offer = offer with { Starts = [commit, .. offer.Starts] };
        _offer = offer;
        Fill(before);
        if (Start?.Ref == before?.Ref) (NameBox.Text, FollowBox.IsChecked) = (name, follow);
        LookRequested?.Invoke();
        if (before != null && Start != before)
            Problem.Text = Start?.Ref == before.Ref ? $"{before.Name} has moved since you chose it. This shows where it is now."
                : $"{before.Name} is gone or checked out somewhere now. Check what is chosen instead.";
    }

    private void Fill(BranchStart? chosen)
    {
        _filling = true;
        var list = IsNew ? _offer.Starts : _offer.Branches;
        Source.ItemsSource = list;
        Source.SelectedItem = chosen == null ? list.FirstOrDefault()
            : list.FirstOrDefault(source => chosen.Ref == null ? source.Start == chosen : source.Start.Ref == chosen.Ref) ?? list.FirstOrDefault();
        SourceLabel.Text = IsNew ? "Starts at" : "Branch";
        AutomationProperties.SetName(Source, IsNew ? "Where the new branch starts" : "Branch to check out");
        NamePart.IsVisible = IsNew;
        _filling = false;
        Sourced();
    }

    // Another start can be followed, or not.
    private void Sourced()
    {
        var follows = IsNew && Start?.CanFollow == true;
        FollowBox.IsVisible = follows;
        if (follows)
        {
            FollowText.Text = $"Follow {Start!.Name}, so Pull and Push use it";
            AutomationProperties.SetName(FollowBox, FollowText.Text);
            _filling = true;
            FollowBox.IsChecked = true;
            if (NameBox.Text is null or "") NameBox.Text = Start.LocalName;
            _filling = false;
        }
        Update();
    }

    // The branch is another one, and with it the folder that is proposed.
    private void Update()
    {
        Check();
        if (!_ownFolder) ProposalRequested?.Invoke(BranchName);
    }

    internal void Propose(string folder)
    {
        if (_ownFolder || FolderBox.Text == folder) return;
        _filling = true;
        FolderBox.Text = folder;
        _filling = false;
        Check();
        LookRequested?.Invoke();
    }

    internal void ShowFolder(string text, string folder, string? problem)
    {
        _looked = (text, folder, problem);
        Check();
    }

    internal void Close()
    {
        if (!IsVisible) return;
        _filling = true;
        NameBox.Text = FolderBox.Text = null;
        _filling = false;
        Problem.Text = null;
        IsVisible = false;
        Closed?.Invoke();
    }

    private void Check()
    {
        var (name, start) = (BranchName, Start);
        var problem = IsNew && name.Length > 0 ? BranchNames.Check(name, _offer.Taken) : null;
        var looked = _looked is { } last && last.Text == Folder ? last : default;
        problem ??= Folder.Length == 0 ? null : looked.Problem;
        InputProblem.Text = problem;
        InputProblem.IsVisible = problem != null;
        Accept.IsEnabled = _ready && problem == null && name.Length > 0 && start != null && looked.Folder != null;
        var at = start == null ? "" : start.Commit[..Math.Min(8, start.Commit.Length)];
        Facts.ItemsSource = start == null || name.Length == 0 || looked.Folder == null || problem != null ? [] : new RefFact[]
        {
            new("Goes to", looked.Folder),
            new("Checks out", IsNew ? $"{name}, a new branch at commit {at}{(start.Ref == null ? "" : $" from {start.Name}")}" : $"{name}, at commit {at}"),
            new("Not copied", "Files that Git does not track or ignores, such as settings and installed packages, and submodules. Your changes stay here."),
            new("After that", "It opens in a tab of its own. Its branch cannot be checked out anywhere else meanwhile.")
        };
    }

    private void KindChanged(object? sender, RoutedEventArgs e)
    {
        // Both change, and the one that is on says which.
        if (!_filling && sender is RadioButton { IsChecked: true }) Fill(null);
    }

    private void SourceChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_filling) Sourced();
    }

    private void FollowChanged(object? sender, RoutedEventArgs e)
    {
        if (!_filling) Check();
    }

    private async void ChooseClicked(object? sender, RoutedEventArgs e)
    {
        if (await PickFolder() is not { } parent || !IsVisible) return;
        // It goes inside, under the name it has.
        var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Folder));
        FolderBox.Text = name.Length == 0 ? parent : System.IO.Path.Combine(parent, name);
        FolderBox.Focus(NavigationMethod.Tab);
    }

    private void AcceptClicked(object? sender, RoutedEventArgs e)
    {
        Check();
        if (Accept.IsEnabled) Accepted?.Invoke(new(_looked!.Value.Folder, BranchName, Start!, IsNew, FollowBox is { IsVisible: true, IsChecked: true }));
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
