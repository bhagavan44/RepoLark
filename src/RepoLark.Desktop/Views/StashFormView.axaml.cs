using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Warns for a file that needs a look before the user goes on.
internal sealed record StashedFile(string Path, string State, bool Warns = false)
{
    public string Automation => $"{Path}, {State}";
}

// What making a stash would take, or what applying or popping one would do, under the repository header.
public partial class StashFormView : UserControl
{
    private StashScope? _scope;
    private bool _outdated;

    public StashFormView() => InitializeComponent();

    internal event Action? Accepted;
    internal event Action? ReviewRequested;
    internal event Action? CloseRequested;

    internal string Message => MessageBox.Text?.Trim() ?? "";
    internal bool Untracked => UntrackedBox.IsChecked == true;

    // Off while Git runs. The list stays usable.
    internal bool Ready { set => Buttons.IsEnabled = Choices.IsEnabled = value; }

    // Keeps the view below usable in a short window.
    internal void Fit(double height)
    {
        var compact = height < 600;
        Card.Padding = new(compact ? 12 : 16);
        Parts.Spacing = compact ? 6 : 10;
        Files.MaxHeight = Math.Clamp(height - 560, 60, 220);
    }

    // Again keeps what was typed and ticked.
    internal void OpenCreate(StashScope scope, bool again)
    {
        _scope = scope;
        Problem.Text = null;
        Title.Text = scope.Status.Head == null ? "Stash your changes?" : $"Stash your changes on {scope.Status.Branch}?";
        Body.Text = "This saves the files below in a stash and takes the changes out of your working tree. "
            + "What is staged is kept apart, so it can be staged again. Ignored files stay here and are not saved.";
        Facts.IsVisible = false;
        Choices.IsVisible = true;
        if (!again)
        {
            MessageBox.Text = null;
            UntrackedBox.IsChecked = false;
        }
        var count = scope.Untracked.Count;
        UntrackedBox.IsVisible = count > 0;
        if (count == 0) UntrackedBox.IsChecked = false;
        UntrackedBox.Content = count == 1 ? "Include 1 file that Git does not track" : $"Include {count:N0} files that Git does not track";
        Accept.Content = "Stash changes";
        IsVisible = true;
        ShowScope(outdated: false);
    }

    // Outdated when the files are no longer those listed.
    internal void ShowScope(bool outdated)
    {
        if (_scope is not { } scope) return;
        _outdated = outdated;
        const string stays = "Stays here";
        var (tracked, untracked) = (scope.Tracked, scope.Untracked);
        var count = tracked.Count + (Untracked ? untracked.Count : 0);
        var rows = tracked.Select(file => new StashedFile(file.DisplayPath, file.State))
            .Concat(untracked.Select(file => new StashedFile(file.Path, Untracked ? file.State : $"{file.State}. {stays}")))
            .Concat(scope.Left.Select(path => new StashedFile(path, stays))).ToArray();
        var staged = tracked.Count(file => file.Staged);
        FilesTitle.Text = (count == 0 ? "No files go in the stash" : count == 1 ? "1 file goes in the stash" : $"{count:N0} files go in the stash")
            + (staged == 0 ? "" : $", {staged:N0} with staged changes")
            + (rows.Length > StashPreview.Limit ? $". The first {StashPreview.Limit:N0} are listed" : "");
        Files.ItemsSource = rows.Take(StashPreview.Limit).ToArray();
        FilesPart.IsVisible = rows.Length > 0;
        ShowState(outdated ? "Your changes are no longer the ones listed. Review them again before stashing." : scope.Blocked(Untracked), outdated);
    }

    internal void OpenApply(StashPreview preview, bool pop)
    {
        _scope = null;
        Problem.Text = null;
        var (stash, into) = (preview.Stash, preview.Status.Branch);
        Title.Text = $"{(pop ? "Pop" : "Apply")} “{stash.Title}” on {into}?";
        Body.Text = pop ? "This brings the changes below back into your files, then removes the stash from the list. "
                + "If anything conflicts or fails, the stash is kept."
            : "This brings the changes below back into your files. The stash stays in the list.";
        Choices.IsVisible = false;
        var conflicts = preview.Conflicts;
        var facts = new List<RefFact>
        {
            new("Stash", $"{stash.Id} · {new StashItem("") { Entry = stash }.Origin}"),
            new("Branch", preview.Status.Head is { } head ? $"{into} at {head[..8]}" : into),
            new("Conflicts", conflicts == null ? "Not known in advance. Git 2.38 or later can usually tell."
                : conflicts.Count == 0 ? "None expected"
                : $"Expected in {(conflicts.Count == 1 ? "1 file" : $"{conflicts.Count:N0} files")}, for you to resolve. The stash is kept.")
        };
        if (preview.Staged > 0)
        {
            var files = preview.Staged == 1 ? "1 file" : $"{preview.Staged:N0} files";
            facts.Add(new("Staged", preview.StagedProblem is not { } problem ? $"The staged changes in {files} are staged again."
                : $"The staged changes in {files} come back unstaged, because {problem}."));
        }
        Facts.ItemsSource = facts;
        Facts.IsVisible = true;
        FilesTitle.Text = (preview.FileCount == 1 ? "1 file changes" : $"{preview.FileCount:N0} files change")
            + (preview.FileCount > preview.Files.Count ? $". The first {preview.Files.Count:N0} are listed" : "");
        var (edited, there) = (preview.Edited.ToHashSet(), preview.InTheWay.ToHashSet());
        Files.ItemsSource = preview.Files.Select(file => edited.Contains(file.Path) ? new StashedFile(file.Path, "You changed it", true)
            : there.Contains(file.Path) ? new(file.Path, "Already here", true)
            : file.Conflict ? new(file.Path, "Conflict", true) : new(file.Path, file.Untracked ? file.State : file.Action)).ToArray();
        FilesPart.IsVisible = preview.FileCount > 0;
        var verb = pop ? "Pop" : "Apply";
        Accept.Content = conflicts is { Count: > 0 } ? $"{verb} and resolve"
            : preview is { Staged: > 0, RestoresStaged: false } ? $"{verb} without staging" : verb;
        IsVisible = true;
        ShowState(preview.Blocked, again: preview.Blocked != null);
    }

    // Blocked says why it cannot be done now. With again, reading it once more can help.
    internal void ShowState(string? blocked, bool again)
    {
        Blocked.Text = blocked;
        Blocked.IsVisible = blocked != null;
        Accept.IsVisible = blocked == null;
        Again.IsVisible = again;
        Cancel.Content = blocked == null ? "Cancel" : "Close";
    }

    private void UntrackedChanged(object? sender, RoutedEventArgs e) => ShowScope(_outdated);
    private void AcceptClicked(object? sender, RoutedEventArgs e) => Accepted?.Invoke();
    private void AgainClicked(object? sender, RoutedEventArgs e) => ReviewRequested?.Invoke();
    private void CancelClicked(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void MessageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
        if (Accept.IsVisible && Accept.IsEffectivelyEnabled) Accepted?.Invoke();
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
