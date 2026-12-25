using Avalonia.Controls;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// A working tree in the list. At is what it has checked out.
internal sealed record WorktreeRow(string Path, string At, string Note, bool CanRemove)
{
    public string RemoveName => $"Remove worktree {Path}";
    public string Automation => $"{At}, {Path}{(Note.Length == 0 ? "" : $", {Note}")}";
    // As Git lists it, where the path on screen leaves out control characters.
    public string Key { get; init; } = Path;

    public static WorktreeRow Create(Worktree tree, bool canEdit)
    {
        static string Plain(string text) => new(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
        var notes = new List<string>();
        if (tree.IsCurrent) notes.Add("This one");
        if (tree.IsMain) notes.Add("Main");
        if (tree.IsTemporary) notes.Add("Made by RepoLark for a merge");
        if (tree.IsMissing) notes.Add("Missing");
        if (tree.IsLocked) notes.Add(tree.LockReason is { } reason ? $"Locked: {Plain(reason)}" : "Locked");
        return new(Plain(tree.Path), tree.IsBare ? "Bare repository" : tree.BranchName ?? $"Detached at {tree.Head?[..8]}", string.Join(" · ", notes),
            canEdit && !tree.IsMain && !tree.IsMissing && !tree.IsTemporary) { Key = tree.Path };
    }
}

// The working trees of the repository, in the Branches view.
public partial class WorktreesView : UserControl
{
    public WorktreesView() => InitializeComponent();

    internal event Action<Control>? AddRequested;
    internal event Action<Control>? ClearRequested;
    internal event Action<string, Control>? RemoveRequested;

    // Null when the list could not be read, with what to say about it.
    internal void Show(IReadOnlyList<Worktree>? trees, bool canEdit, string? problem)
    {
        var rows = trees?.Select(tree => WorktreeRow.Create(tree, canEdit)).ToArray() ?? [];
        // The same rows keep the focus where it is.
        if (Rows.ItemsSource is not IReadOnlyList<WorktreeRow> shown || !shown.SequenceEqual(rows)) Rows.ItemsSource = rows;
        Problem.Text = problem;
        Add.IsVisible = canEdit && trees != null;
        Clear.IsVisible = canEdit && trees?.Any(tree => tree is { IsMissing: true, IsLocked: false, IsTemporary: false, IsMain: false }) == true;
        Section.IsVisible = trees != null || problem != null;
    }

    private void AddClicked(object? sender, RoutedEventArgs e) => AddRequested?.Invoke(Add);

    private void ClearClicked(object? sender, RoutedEventArgs e) => ClearRequested?.Invoke(Clear);

    private void RemoveClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: WorktreeRow row } button) RemoveRequested?.Invoke(row.Key, button);
    }
}
