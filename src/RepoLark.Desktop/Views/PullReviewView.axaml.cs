using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// What a pull would bring in, or how two branches parted, under the repository header.
public partial class PullReviewView : UserControl
{
    private BranchRelation _relation;

    public PullReviewView() => InitializeComponent();

    internal event Action? PullRequested;
    // True to rebase.
    internal event Action<bool>? IntegrateRequested;
    // Merge without pushing, after looking at what that does.
    internal event Action? MergeOnlyRequested;
    internal event Action? ReviewRequested;
    internal event Action? CloseRequested;

    // Off while Git runs. The lists stay usable.
    internal bool Ready { set => Buttons.IsEnabled = value; }

    // Keeps the view below usable in a short window: three rows of commits, and a list that scrolls early.
    internal void Fit(double height)
    {
        var compact = height < 600;
        Card.Padding = new(compact ? 12 : 16);
        Parts.Spacing = compact ? 6 : 10;
        Compare.ListHeight = Math.Clamp(height - 480, 86, 220);
    }

    internal void Open(BranchComparison comparison, string ours, string theirs)
    {
        static string Short(string id) => id[..Math.Min(7, id.Length)];
        _relation = comparison.Relation;
        var count = comparison.Behind == 1 ? "1 commit" : $"{comparison.Behind:N0} commits";
        (Title.Text, Body.Text) = _relation switch
        {
            BranchRelation.Behind => ($"Pull {count} from {theirs}?",
                $"{ours} moves forward from {Short(comparison.Ours)} to {Short(comparison.Theirs)}. Nothing is merged or rebased."),
            BranchRelation.Unrelated => ($"{ours} and {theirs} share no commit",
                "They were started separately, or this copy lacks part of the history. RepoLark does not combine them."),
            _ => ($"{ours} and {theirs} have diverged",
                "Both have commits the other lacks, so a plain pull cannot bring them together.")
        };
        Pull.Content = $"Pull {count}";
        Cancel.Content = _relation == BranchRelation.Behind ? "Cancel" : "Close";
        AutomationProperties.SetName(MergeOnly, $"Merge into {ours}…");
        MergeOnly.Content = $"Merge into {ours.Replace("_", "__")}…";
        Compare.Show(comparison, ours, theirs);
        IsVisible = true;
    }

    // Blocked says why nothing can be brought in now. With moved, that is because this is out of date.
    internal void ShowState(string? blocked, bool moved, IReadOnlyList<FileChange> overlap)
    {
        Blocked.Text = blocked;
        Blocked.IsVisible = blocked != null;
        Pull.IsVisible = _relation == BranchRelation.Behind && !moved;
        Merge.IsVisible = Rebase.IsVisible = MergeOnly.IsVisible = _relation == BranchRelation.Diverged && !moved;
        Pull.IsEnabled = Merge.IsEnabled = Rebase.IsEnabled = blocked == null;
        Again.IsVisible = moved;
        Compare.ShowOverlap(overlap);
    }

    private void PullClicked(object? sender, RoutedEventArgs e) => PullRequested?.Invoke();
    private void MergeClicked(object? sender, RoutedEventArgs e) => IntegrateRequested?.Invoke(false);
    private void RebaseClicked(object? sender, RoutedEventArgs e) => IntegrateRequested?.Invoke(true);
    private void MergeOnlyClicked(object? sender, RoutedEventArgs e) => MergeOnlyRequested?.Invoke();
    private void AgainClicked(object? sender, RoutedEventArgs e) => ReviewRequested?.Invoke();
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
