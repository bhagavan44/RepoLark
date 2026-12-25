using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// What resetting the current branch to a commit does to the branch, what is staged and the files, under the
// repository header. Each way of doing it says that for itself.
public partial class ResetReviewView : UserControl
{
    private ResetPreview? _preview;
    private string _name = "";
    // Why it has to be read again, whatever the mode.
    private string? _stale;
    private bool _again;

    public ResetReviewView() => InitializeComponent();

    // The mode, and whether the user was told which changes are lost and went on.
    internal event Action<ResetMode, bool>? ResetRequested;
    internal event Action? ReviewRequested;
    internal event Action? CloseRequested;

    // Off while Git runs. The lists stay usable.
    internal bool Ready { set => Buttons.IsEnabled = Confirm.IsEnabled = Modes.IsEnabled = value; }

    internal ResetMode Mode { get; private set; }

    // Keeps the view below usable in a short window.
    internal void Fit(double height)
    {
        var compact = height < 600;
        Card.Padding = new(compact ? 12 : 16);
        Card.MaxHeight = Math.Max(240, height - 86);
        Parts.Spacing = Answers.Spacing = Rows.RowSpacing = compact ? 6 : 10;
        Problem.DetailHeight = compact ? 34 : 102;
        LossList.MaxHeight = Math.Clamp(height - 640, 60, 160);
        Commits.ListHeight = Files.ListHeight = Math.Clamp(height - 700, 60, 160);
    }

    // Name is the branch, or HEAD when it is detached. Cut is the remote of a push of a commit that leaves, when nobody
    // knows how that ended. Mode is what was chosen before, or null for the one that
    // suits. A hard reset is chosen anew each time.
    internal void Open(ResetPreview preview, string name, string? cut, ResetMode? mode)
    {
        (_preview, _name, _stale, _again) = (preview, name, null, false);
        var (head, target, commits) = (preview.Head, preview.Target, preview.Commits);
        Problem.Text = null;
        Title.Text = $"Reset {name} to {target.ShortId}?";
        Body.Text = (preview.Branch == null ? "HEAD is detached, so no branch moves. " : "")
            + "The commit you are on is kept: Recover lost commits lists it under Kept by RepoLark.";

        var facts = new List<RefFact> { new("Now at", $"{head.Id} · {head.Subject}"), new("Reset to", $"{target.Id} · {target.Subject}") };
        if (commits.Ahead > 0) facts.Add(new("Leaving", $"{Count(commits.Ahead, "commit")} that only {name} has"));
        if (commits.Behind > 0) facts.Add(new("Coming in", $"{Count(commits.Behind, "commit")} that {name} does not have"));
        if (commits.Ahead > 0)
            facts.Add(new("On a remote", preview.Pushed switch
            {
                null => "Git could not tell",
                0 => "None of those that leave, as of the last fetch",
                var pushed => $"{(pushed == commits.Ahead ? commits.Ahead == 1 ? "The one" : "All" : $"{pushed:N0}")} of those that leave, as of the last fetch"
            }));
        Facts.ItemsSource = facts;
        Commits.IsVisible = commits.Ahead + commits.Behind > 0;
        Commits.Show(commits with { Files = null }, name, target.ShortId);

        Shared.IsVisible = commits.Ahead > 0 && preview.Pushed != 0 || cut != null;
        SharedText.Text = (preview.Pushed switch
            {
                null => "Git could not tell whether a remote has the commits that leave.",
                > 0 => "A remote has commits that would leave.",
                _ => $"The last push to {cut} was cut off, so it may have commits that would leave."
            }) + $" After the reset, a normal push of {name} can be refused, and a pull brings them back. RepoLark does not force a push for you.";

        var chosen = mode is null or ResetMode.Hard ? ResetRules.Suggested(preview) : mode;
        (chosen switch { ResetMode.Soft => Soft, ResetMode.Mixed => Mixed, _ => Hard }).IsChecked = true;
        ShowMode();
        Scroller.Offset = default;
        IsVisible = true;
    }

    // Stale says why what is on screen no longer counts. With again, reading it once more can help.
    internal void ShowState(string? stale, bool again)
    {
        (_stale, _again) = (stale, again);
        ShowBlocked();
    }

    private void ModeChanged(object? sender, RoutedEventArgs e)
    {
        // The one that was chosen before is still checked at this point.
        if (sender is not RadioButton { IsChecked: true } chosen) return;
        Mode = chosen == Hard ? ResetMode.Hard : chosen == Mixed ? ResetMode.Mixed : ResetMode.Soft;
        if (_preview != null) ShowMode();
    }

    private void ShowMode()
    {
        var (preview, mode) = (_preview!, Mode);
        var target = preview.Target.ShortId;
        var staged = preview.Staged.Count;
        Effects.ItemsSource = new RefFact[]
        {
            new(preview.Branch == null ? "HEAD" : "Branch", preview.Head.Id == preview.Target.Id ? $"{_name} stays at {target}." : $"{_name} moves to {target}. No other branch or tag moves."),
            new("Staged", mode == ResetMode.Soft
                ? "What is staged stays as it is" + (preview.StagedAfter is { Count: > 0 } ready
                    ? $". Compared with {target}, that is {Count(ready.Count, "file")}, ready to commit." : ".")
                : staged > 0 ? $"Nothing stays staged. Now {Count(staged, "file is", "files are")}." : "Nothing is staged, as now."),
            new("Your files", mode switch
            {
                ResetMode.Soft => "No file changes.",
                ResetMode.Mixed => "No file changes." + (preview.UnstagedAfter is { Count: > 0 } after
                    ? $" {Count(after.Count, "file is", "files are")} then listed as changed or new, and not staged." : ""),
                _ => preview.Written is { } written
                    ? written.Count == 0 ? "They already match." : $"{Count(written.Count, "file is", "files are")} changed, added or deleted." + (preview.InTheWay.Count == 0 ? " Untracked files stay." : "")
                    : "Git could not list what would change."
            })
        };

        var files = mode switch { ResetMode.Soft => preview.StagedAfter, ResetMode.Mixed => preview.UnstagedAfter, _ => preview.Written };
        Files.IsVisible = files is { Count: > 0 };
        if (Files.IsVisible)
            Files.ShowFiles((mode switch { ResetMode.Soft => "Staged afterwards: ", ResetMode.Mixed => "Changed afterwards, not staged: ", _ => "Changes on disk: " })
                + Count(files!.Count, "file") + (files.Count > files.First.Count ? $", first {files.First.Count:N0} listed" : ""), files.First);

        var inTheWay = mode == ResetMode.Hard ? preview.InTheWay : [];
        Losses.IsVisible = mode == ResetMode.Hard && (inTheWay.Count > 0 || preview.Loses);
        Confirm.IsVisible = inTheWay.Count == 0;
        LossText.Text = inTheWay.Count > 0
            ? "Git does not track these, and the reset would write over them:"
            : "These changes are in no commit and would be gone for good. The kept commit does not have them, so Recover cannot bring them back. "
                + "To keep them, commit or stash them first.";
        LossList.ItemsSource = inTheWay.Count > 0 ? inTheWay
            : preview.LostStaged.Select(file => $"Staged: {file.Path}").Concat(preview.LostUnstaged.Select(file => $"Not staged: {file.Path}")).ToArray();
        AutomationProperties.SetName(LossList, inTheWay.Count > 0 ? "Files in the way" : "Changes that would be lost");
        Confirm.IsChecked = false;
        Reset.Classes.Set("primary", mode != ResetMode.Hard);
        Reset.Classes.Set("danger", mode == ResetMode.Hard);
        Reset.Content = mode == ResetMode.Hard ? "Reset and change files" : "Reset";
        ShowBlocked();
    }

    private void ShowBlocked()
    {
        if (_preview == null) return;
        var blocked = _stale ?? ResetRules.Blocked(_preview, Mode);
        Blocked.Text = blocked;
        Blocked.IsVisible = blocked != null;
        Reset.IsVisible = blocked == null;
        Again.IsVisible = _again || Mode == ResetMode.Hard && (_preview.InTheWay.Count > 0 || _preview.Uncertain != null);
        Cancel.Content = blocked == null ? "Cancel" : "Close";
        ConfirmChanged(null, null);
    }

    private static string Count(int count, string one, string? many = null) => count == 1 ? $"1 {one}" : $"{count:N0} {many ?? one + "s"}";

    private void ConfirmChanged(object? sender, RoutedEventArgs? e) => Reset.IsEnabled = !Losses.IsVisible || Confirm.IsChecked == true;

    private void ResetClicked(object? sender, RoutedEventArgs e) => ResetRequested?.Invoke(Mode, Losses.IsVisible && Confirm.IsChecked == true);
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
