using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop;

public partial class BranchesView : UserControl
{
    public BranchesView()
    {
        InitializeComponent();
        // Rows take Enter to open and close themselves, so it is read on the way down.
        Refs.AddHandler(KeyDownEvent, RefKeyDown, RoutingStrategies.Tunnel);
        Locals.AddHandler(KeyDownEvent, TabThroughActions, RoutingStrategies.Tunnel);
        Locals.AddHandler(KeyDownEvent, RefKeyDown, RoutingStrategies.Tunnel);
    }

    // TreeView normally tabs out after a single item. Include the actions of expanded rows.
    internal static void TabThroughActions(object? sender, KeyEventArgs e)
    {
        if (sender is not TreeView tree || e.Key != Key.Tab || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift))
            return;

        var backwards = e.KeyModifiers == KeyModifiers.Shift;
        var controls = tree.GetVisualDescendants();
        if (backwards) controls = controls.Reverse();
        var next = controls.SkipWhile(c => c != e.Source).Skip(1).OfType<Button>()
            .FirstOrDefault(b => b is not Avalonia.Controls.Primitives.ToggleButton
                && b.IsEffectivelyVisible && b.IsEffectivelyEnabled && b.Focusable);
        if (next != null) e.Handled = next.Focus(NavigationMethod.Tab, e.KeyModifiers);
    }

    internal event Action<string>? SwitchRequested;
    internal event Action? CleanupRequested;
    // A branch is wanted from this one, or from a tag. The control gets the focus back.
    internal event Action<BranchStart, Control, bool>? StartRequested;

    private void LocalStartClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BranchRow row } button)
            StartRequested?.Invoke(new(row.Tip, "refs/heads/" + row.Name), button, false);
    }

    private void RefStartClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: RefNode { Start: { } start } } button) StartRequested?.Invoke(start, button, start.CanFollow);
    }

    private void RefKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TreeView tree || tree.SelectedItem is not RefNode node) return;
        if ((e.Key == Key.Apps || e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift)
            && (node.Local != null || node.HasMore) && (DataContext as RefsViewModel)?.CanAct == true)
        {
            ShowMenu((object?)node.Local ?? node, tree.TreeContainerFromItem(node) ?? tree);
            e.Handled = true;
            return;
        }
        // Enter on a button inside a row presses that button.
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || e.Source is Button
            || node.Start is not { } start) return;
        StartRequested?.Invoke(start, tree.TreeContainerFromItem(node) ?? tree, start.CanFollow);
        e.Handled = true;
    }

    // The branch that others can be merged into now. Null leaves merging out of the menu.
    internal Func<string?> MergeTarget { get; set; } = () => null;
    internal event Action<BranchStart, Control>? MergeRequested;
    // Whether a worktree can be made for this branch, or from another ref when it is null.
    internal Func<string?, bool> OffersWorktree { get; set; } = _ => false;
    internal event Action<BranchStart, Control>? WorktreeRequested;
    internal event Action<string, Control>? RenameRequested;
    internal event Action<string, Control>? DeleteRequested;
    internal event Action<BranchStart, Control>? TagRequested;
    internal event Action<string, Control>? DeleteTagRequested;

    // The menu of the row it was last opened for.
    internal MenuFlyout? RowMenu { get; private set; }

    private void MoreClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: { } row } button) ShowMenu(row, button);
    }

    private void ShowMenu(object row, Control at)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        void Add(string text, Action chosen)
        {
            var item = new MenuItem { Header = text };
            // The menu gives the focus back to the row as it closes, so what the item opens comes after that.
            item.Click += (_, _) => Dispatcher.UIThread.Post(chosen);
            menu.Items.Add(item);
        }
        // An underscore in a menu marks a key, unless there are two.
        void AddMerge(BranchStart source)
        {
            if (MergeTarget() is { } target) Add($"Merge into {target.Replace("_", "__")}…", () => MergeRequested?.Invoke(source, at));
        }
        void AddWorktree(string? local, BranchStart source)
        {
            if (OffersWorktree(local)) Add("Open in a new worktree…", () => WorktreeRequested?.Invoke(source, at));
        }
        void AddBranch(BranchStart source) =>
            Add("New branch…", () => StartRequested?.Invoke(source, at, false));

        if (row is BranchRow branch)
        {
            var source = new BranchStart(branch.Tip, "refs/heads/" + branch.Name);
            if (!branch.IsCurrent) AddMerge(source);
            AddBranch(source);
            AddWorktree(branch.Name, source);
            Add("Rename…", () => RenameRequested?.Invoke(branch.Name, at));
            Add("New tag…", () => TagRequested?.Invoke(source, at));
            Add("Delete…", () => DeleteRequested?.Invoke(branch.Name, at));
        }
        else if (row is RefNode { HasMore: true } node)
        {
            if (node.Start is { } start)
            {
                if (node.Kind == RefKind.Branch) AddMerge(start);
                AddBranch(start);
                if (node.Kind == RefKind.Branch) AddWorktree(null, start);
                Add("New tag…", () => TagRequested?.Invoke(start, at));
            }
            if (node.Kind == RefKind.Tag) Add("Delete tag…", () => DeleteTagRequested?.Invoke(node.Name, at));
        }
        else return;
        RowMenu = menu;
        menu.ShowAt(at);
    }

    private void ReviewClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BranchRow row } button) DeleteRequested?.Invoke(row.Name, button);
    }

    private void SwitchClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BranchRow row }) SwitchRequested?.Invoke(row.Name);
    }

    private void CleanupClicked(object? sender, RoutedEventArgs e) => CleanupRequested?.Invoke();

    // Commits that no branch has any more are looked for in another view.
    internal event Action? RecoverRequested;

    private void RecoverClicked(object? sender, RoutedEventArgs e) => RecoverRequested?.Invoke();
}
