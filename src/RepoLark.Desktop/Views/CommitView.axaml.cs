using Avalonia.Controls;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// One commit, or the comparison of two, with its files and diff.
public partial class CommitView : UserControl
{
    private bool _asTree;

    public CommitView()
    {
        InitializeComponent();
        SizeChanged += (_, _) =>
        {
            Header.MaxHeight = Math.Max(120, Bounds.Height - 150);
            UpdateReviewLayout();
        };
        CommitFiles.FileOpened += entry => FileSelected?.Invoke(entry.File);
        CommitFiles.FileClosed += () =>
        {
            if (CommitDiff.IsVisible) ClearDiff();
        };
    }

    // How the files are listed, for this commit and the ones opened after it.
    internal bool AsTree
    {
        get => _asTree;
        set
        {
            _asTree = value;
            if (CommitFilePanel.DataContext is ChangesViewModel files) files.AsTree = value;
        }
    }

    internal event Action<bool>? TreeChanged;

    // The starting commit of a comparison. Null compares with the first parent.
    internal string? BaseId { get; private set; }

    internal event Action<FileChange>? FileSelected;
    // A diff opened or closed, so the panel needs more room or less.
    internal event Action? ReviewChanged;

    // The actions on one commit. The number is the parent a merge is compared with, from 1.
    internal event Action<Commit>? CopyRequested;
    internal event Action<Commit, string, int?>? CherryPickRequested;
    internal event Action<Commit, int?>? RevertRequested;
    internal event Action<Commit>? BranchRequested;
    internal event Action<Commit>? TagRequested;
    internal event Action<Commit>? ResetRequested;
    internal event Action<Commit>? EditRequested;
    internal event Action? CompareRequested;

    private void CompareClicked(object? sender, RoutedEventArgs e) => CompareRequested?.Invoke();

    // The local branches a commit can be copied to, and whether anything can be written at all. Resets is the name of
    // what can be reset to the commit, or null when nothing can.
    internal void SetTargets(IReadOnlyList<string> branches, bool canWrite, string? resets = null)
    {
        ResetButton.IsVisible = canWrite && resets != null && BaseId == null;
        EditButton.IsVisible = ResetButton.IsVisible && DataContext is Commit { Parents.Length: < 2 };
        ResetButton.Content = new TextBlock { Text = $"Reset {resets} to this commit…", TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        CherryPickButton.IsVisible &= canWrite;
        RevertButton.IsVisible &= canWrite;
        BranchButton.IsVisible &= canWrite;
        TagButton.IsVisible &= canWrite;
        var menu = new MenuFlyout();
        foreach (var branch in branches)
        {
            // A TextBlock keeps an underscore in a branch name from becoming an access key.
            var item = new MenuItem { Header = new TextBlock { Text = branch } };
            if (DataContext is Commit { Parents.Length: > 1 } merge)
                foreach (var choice in ParentChoices(merge, parent => CherryPickRequested?.Invoke(merge, branch, parent)))
                    item.Items.Add(choice);
            else
                item.Click += (_, _) =>
                {
                    if (DataContext is Commit commit) CherryPickRequested?.Invoke(commit, branch, null);
                };
            menu.Items.Add(item);
        }
        CherryPickButton.Flyout = menu;
        CherryPickButton.IsEnabled = branches.Count > 0;
        ToolTip.SetTip(CherryPickButton, branches.Count > 0 ? "Copy this commit onto another branch"
            : "There is no other local branch");
    }

    // A merge changed something different for each of its parents, so the user says which one is meant.
    private static IEnumerable<MenuItem> ParentChoices(Commit merge, Action<int> chosen) =>
        merge.Parents.Select((id, index) =>
        {
            var item = new MenuItem
            {
                Header = $"Changes since parent {index + 1}, {id[..8]} ({(index == 0 ? "merged into" : "merged in")})"
            };
            item.Click += (_, _) => chosen(index + 1);
            return item;
        });

    private void CopyClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is Commit commit) CopyRequested?.Invoke(commit);
    }

    private void BranchClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is Commit commit) BranchRequested?.Invoke(commit);
    }

    private void TagClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is Commit commit) TagRequested?.Invoke(commit);
    }

    private void ResetClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is Commit commit) ResetRequested?.Invoke(commit);
    }

    private void EditClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is Commit commit) EditRequested?.Invoke(commit);
    }

    private void RevertClicked(object? sender, RoutedEventArgs e)
    {
        // A merge opens a menu of its parents instead.
        if (DataContext is Commit { Parents.Length: < 2 } commit) RevertRequested?.Invoke(commit, null);
    }

    internal void Show(Commit commit, IReadOnlyList<FileChange> files, Commit? from, IReadOnlyList<RefChip> refs)
    {
        DataContext = commit;
        BaseId = from?.Id;
        var model = ChangesViewModel.ForCommit(files, AsTree);
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(model.Rows)) CommitFiles.Show(model.Rows);
            else if (e.PropertyName == nameof(model.AsTree)) TreeChanged?.Invoke(_asTree = model.AsTree);
        };
        CommitFiles.Forget();
        CommitFilePanel.DataContext = model;
        CommitFiles.Show(model.Rows);
        ShowLabels(refs);
        ToolTip.SetTip(Attribution, commit.When?.LocalDateTime.ToString("f") ?? commit.Date);
        Attribution.Text = $"{commit.Author}, {RelativeTime.Format(commit.When, DateTimeOffset.Now) ?? commit.Date} · {commit.ShortId}";
        // A comparison is of two commits, so there is no one commit to act on.
        CherryPickButton.IsVisible = RevertButton.IsVisible = BranchButton.IsVisible = TagButton.IsVisible = from == null;
        ResetButton.IsVisible = EditButton.IsVisible = false; // Until SetTargets says what it would reset.
        RevertButton.Flyout = null;
        if (commit.Parents.Length > 1)
        {
            var parents = new MenuFlyout();
            foreach (var choice in ParentChoices(commit, parent => RevertRequested?.Invoke(commit, parent))) parents.Items.Add(choice);
            RevertButton.Flyout = parents;
        }
        RevertButton.Content = commit.Parents.Length > 1 ? "Revert…" : "Revert";
        var count = files.Count switch { 0 => "No changes", 1 => "1 changed file", _ => $"{files.Count:N0} changed files" };
        ToolTip.SetTip(Comparison, from == null ? commit.ParentIds : $"From {from.Id}\n{from.Subject}\nTo {commit.Id}");
        Comparison.Text = from != null ? $"{count} · {from.ShortId} → {commit.ShortId}" : commit.Parents.Length switch
        {
            0 => $"{count} · Root commit",
            1 => $"{count} · Parent {commit.Parents[0][..8]}",
            _ => $"{count} · Compared with first parent {commit.Parents[0][..8]}"
        };
        IsVisible = true;
    }

    internal void ShowLabels(IReadOnlyList<RefChip> refs)
    {
        CommitLabels.ItemsSource = refs;
        CommitLabels.IsVisible = refs.Count > 0;
    }

    internal void Hide()
    {
        ClearDiff();
        Problem.Text = null;
        BaseId = null;
        IsVisible = false;
    }

    internal void ShowDiff(ParsedDiff diff)
    {
        CommitDiff.Show(diff);
        CommitDiff.IsVisible = true;
        UpdateReviewLayout();
        CommitDiff.DiffLines.Focus();
    }

    internal void ClearDiff()
    {
        CommitDiff.IsVisible = false;
        UpdateReviewLayout();
        CommitDiff.Clear();
        CommitFiles.Forget();
    }

    private void UpdateReviewLayout()
    {
        // Reserve 380 units for filters and at least 600 for the patch.
        var split = CommitDiff.IsVisible && Bounds.Width >= 980;
        Panes.ColumnDefinitions[0].Width = split ? new GridLength(380) : GridLength.Star;
        Panes.ColumnDefinitions[1].Width = split ? GridLength.Star : new GridLength(0);
        Grid.SetColumn(CommitDiff, split ? 1 : 0);
        Divider.IsVisible = split;
        CommitFilePanel.IsVisible = split || !CommitDiff.IsVisible;
        CommitDiff.CloseText = split ? "Close diff" : "← Files";
        ReviewChanged?.Invoke();
    }

    private void CloseDiff(object? sender, EventArgs e)
    {
        ClearDiff();
        CommitFiles.Focus();
    }
}
