using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

internal abstract record WorktreeNode
{
    public bool IsExpanded { get; set; } = true;
    public abstract string Automation { get; }
}

// A working tree in the list. At is what it has checked out.
internal sealed record WorktreeRow(string Path, string At, string Note, bool CanRemove) : WorktreeNode
{
    public string Label => At[(At.LastIndexOf('/') + 1)..];
    public string RemoveName => $"Remove worktree {Path}";
    public override string Automation => $"{At}, {Path}{(Note.Length == 0 ? "" : $", {Note}")}";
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

internal sealed record WorktreeGroup(string Name) : WorktreeNode
{
    public override string Automation => Name;
    public List<WorktreeNode> Children { get; } = [];
}

// The working trees of the repository, in the Branches view.
public partial class WorktreesView : UserControl
{
    public WorktreesView()
    {
        InitializeComponent();
        Tree.AddHandler(KeyDownEvent, BranchesView.TabThroughActions, RoutingStrategies.Tunnel);
    }

    internal event Action<Control>? AddRequested;
    internal event Action<Control>? ClearRequested;
    internal event Action<string, Control>? RemoveRequested;

    private WorktreeRow[] _shown = [];
    private Dictionary<string, WorktreeGroup> _folders = [];

    private void ShowRows(WorktreeRow[] rows)
    {
        if (_shown.SequenceEqual(rows)) return;
        var roots = new List<WorktreeNode>();
        var folders = new Dictionary<string, WorktreeGroup>();
        foreach (var row in rows)
        {
            var children = roots;
            var key = "";
            foreach (var part in row.At.Split('/')[..^1])
            {
                key += "/" + part;
                if (!folders.TryGetValue(key, out var folder))
                {
                    folders[key] = folder = new WorktreeGroup(part)
                    {
                        IsExpanded = _folders.GetValueOrDefault(key)?.IsExpanded ?? true
                    };
                    children.Add(folder);
                }
                children = folder.Children;
            }
            children.Add(row);
        }
        _shown = rows;
        _folders = folders;
        Rows.ItemsSource = roots;
    }

    // Null when the list could not be read, with what to say about it.
    internal void Show(IReadOnlyList<Worktree>? trees, bool canEdit, string? problem)
    {
        // The main working tree is the repository itself, so only the others are listed.
        var rows = trees?.Where(tree => !tree.IsMain).Select(tree => WorktreeRow.Create(tree, canEdit)).ToArray() ?? [];
        // The same rows keep the focus where it is.
        ShowRows(rows);
        Problem.Text = problem;
        Add.IsVisible = canEdit && trees != null;
        Clear.IsVisible = canEdit && trees?.Any(tree => tree is { IsMissing: true, IsLocked: false, IsTemporary: false, IsMain: false }) == true;
        Tree.IsVisible = rows.Length > 0;
        Section.IsVisible = rows.Length > 0 || problem != null;
    }

    private void AddClicked(object? sender, RoutedEventArgs e) => AddRequested?.Invoke(Add);

    private void ClearClicked(object? sender, RoutedEventArgs e) => ClearRequested?.Invoke(Clear);

    private void RemoveClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: WorktreeRow row } button) RemoveRequested?.Invoke(row.Key, button);
    }
}
