using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// What merging a branch into the current one would do, under the repository header.
public partial class MergeReviewView : UserControl
{
    public MergeReviewView() => InitializeComponent();

    internal event Action? MergeRequested;
    internal event Action? ReviewRequested;
    internal event Action? CloseRequested;

    // Off while Git runs. The lists stay usable.
    internal bool Ready { set => Buttons.IsEnabled = value; }

    // Keeps the view below usable in a short window.
    internal void Fit(double height)
    {
        var compact = height < 600;
        Card.Padding = new(compact ? 12 : 16);
        Parts.Spacing = compact ? 6 : 10;
        Compare.ListHeight = Math.Clamp(height - 560, 60, 220);
    }

    internal void Open(MergePreview preview, string from, string into, string? note)
    {
        static string At(Commit commit) => $"{commit.Id} · {commit.Subject}";
        Problem.Text = null;
        var conflicts = preview.Conflicts;
        Title.Text = $"Merge {from} into {into}?";
        Body.Text = !preview.Possible ? null : (preview.FastForward
            ? $"This is a fast-forward: {into} has no commits of its own, so it moves to the last commit of {from}. No merge commit is made."
            : $"This makes a merge commit on {into} with the two parents below. {from} stays as it is.") + (note == null ? "" : $" {note}");
        Body.IsVisible = Body.Text != null;

        var facts = new List<RefFact>
        {
            new(preview.FastForward ? "Now" : "First parent", At(preview.Ours)),
            new(preview.FastForward ? "Moves to" : "Second parent", At(preview.Theirs)),
            new("Merge base", preview.Comparison.Base is not { } parted ? "None"
                : parted.Id == preview.Ours.Id ? $"The last commit of {into}"
                : parted.Id == preview.Theirs.Id ? $"The last commit of {from}" : At(parted))
        };
        if (preview is { Possible: true, FastForward: false })
            facts.Add(new("Conflicts", conflicts == null ? "Not known in advance. Git 2.38 or later can usually tell."
                : conflicts.Count == 0 ? "None expected"
                : $"Expected in {(conflicts.Count == 1 ? "1 file" : $"{conflicts.Count:N0} files")}. The merge stops there for you to resolve or abort."));
        if (preview is { Possible: true, Files: null }) facts.Add(new("Files", "Git could not list the files that change."));
        Facts.ItemsSource = facts;

        Compare.IsVisible = preview.Possible;
        if (preview.Possible) Compare.ShowMerge(preview, from);
        Merge.Content = preview.FastForward ? "Fast-forward" : conflicts is { Count: > 0 } ? "Merge and resolve" : "Merge";
        IsVisible = true;
    }

    // Blocked says why it cannot be merged now. With again, reading it once more can help.
    internal void ShowState(string? blocked, bool again)
    {
        Blocked.Text = blocked;
        Blocked.IsVisible = blocked != null;
        Merge.IsVisible = blocked == null;
        Again.IsVisible = again;
        Cancel.Content = blocked == null ? "Cancel" : "Close";
    }

    private void MergeClicked(object? sender, RoutedEventArgs e) => MergeRequested?.Invoke();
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
