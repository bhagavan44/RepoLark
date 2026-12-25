using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// What amending the latest commit would replace and give, under the repository header.
public partial class AmendReviewView : UserControl
{
    public AmendReviewView() => InitializeComponent();

    // Whether the user was told that a remote may have the commit, and went on.
    internal event Action<bool>? AmendRequested;
    internal event Action? ReviewRequested;
    internal event Action? CloseRequested;

    // Off while Git runs. The list stays usable.
    internal bool Ready { set => Buttons.IsEnabled = Confirm.IsEnabled = value; }

    // Keeps the view below usable in a short window.
    internal void Fit(double height)
    {
        var compact = height < 600;
        Card.Padding = new(compact ? 12 : 16);
        Card.MaxHeight = Math.Max(240, height - 86);
        Parts.Spacing = Answers.Spacing = Rows.RowSpacing = compact ? 6 : 10;
        Problem.DetailHeight = compact ? 34 : 102;
        Result.ListHeight = Math.Clamp(height - 600, 60, 220);
    }

    // Branch is null when HEAD is detached. Cut is the remote of a push of this commit that nobody knows the end of.
    internal void Open(AmendPreview preview, string message, string? branch, string? cut)
    {
        var commit = preview.Commit;
        Problem.Text = null;
        Title.Text = $"Amend {commit.ShortId}?";
        Body.Text = $"This puts a new commit in the place of the latest one{(branch == null ? ". HEAD is detached, so no branch moves" : $" on {branch}")}. "
            + "The author and date stay. The old commit is kept: Recover lost commits lists it under Kept by RepoLark.";

        var staged = preview.Staged;
        var facts = new List<RefFact> { new("Replaces", $"{commit.Id} · {commit.Subject}") };
        if (commit.Parents.Length == 0) facts.Add(new("Parent", "None. It is the first commit, and the new one will be too."));
        for (var i = 0; i < commit.Parents.Length; i++)
            facts.Add(new(commit.Parents.Length == 1 ? "Parent" : $"Parent {i + 1}", commit.Parents[i]));
        facts.Add(new("New title", message.Split('\n')[0]));
        facts.Add(new("Staged on top", staged.Count == 0 ? "Nothing. Only the message changes."
            : $"{(staged.Count == 1 ? "1 file" : $"{staged.Count:N0} files")}: {MergeRules.Names(staged.Select(file => file.Path).ToArray())}"));
        facts.Add(new("On a remote", preview.Remotes switch
        {
            null => "Git could not tell",
            [] => "Not as of the last fetch",
            var remotes => $"On {MergeRules.Names(remotes)}, as of the last fetch"
        }));
        if (preview.Files == null) facts.Add(new("Files", "Git could not list the files of the new commit."));
        Facts.ItemsSource = facts;

        Result.IsVisible = preview.Files is { Count: > 0 };
        if (preview.Files is { } files)
            Result.ShowFiles("The new commit changes " + (preview.FileCount == 1 ? "1 file" : $"{preview.FileCount:N0} files")
                + (commit.Parents.Length > 1 ? " against its first parent" : "")
                + (preview.FileCount > files.Count ? $", first {files.Count:N0} listed" : ""), files);

        Shared.IsVisible = preview.MayBeShared || cut != null;
        SharedText.Text = (preview.Remotes switch
            {
                null => "Git could not tell whether a remote has this commit.",
                [var only] => $"{only} already has this commit.",
                { Count: > 1 } remotes => $"{MergeRules.Names(remotes)} already have this commit.",
                _ => $"The last push to {cut} was cut off, so it may have this commit."
            }) + $" Others may have built on it. After amending, the remote has a commit that {branch ?? "HEAD"} lacks, so a normal push is refused, "
            + "and a pull brings the old commit back. RepoLark does not force a push for you.";
        Confirm.IsChecked = false;
        ConfirmChanged(null, null);
        IsVisible = true;
    }

    // Blocked says why it cannot be amended now. With again, reading it once more can help.
    internal void ShowState(string? blocked, bool again)
    {
        Blocked.Text = blocked;
        Blocked.IsVisible = blocked != null;
        Amend.IsVisible = blocked == null;
        Again.IsVisible = again;
        Cancel.Content = blocked == null ? "Cancel" : "Close";
    }

    private void ConfirmChanged(object? sender, RoutedEventArgs? e) => Amend.IsEnabled = !Shared.IsVisible || Confirm.IsChecked == true;

    private void AmendClicked(object? sender, RoutedEventArgs e) => AmendRequested?.Invoke(Confirm.IsChecked == true);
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
