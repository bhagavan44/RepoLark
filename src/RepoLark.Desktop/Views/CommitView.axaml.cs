using Avalonia.Controls;
using RepoLark.Core;

namespace RepoLark.Desktop;

// One commit, or the comparison of two, with its files and diff.
public partial class CommitView : UserControl
{
    private bool _asTree;

    public CommitView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateReviewLayout();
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
        CommitLabels.ItemsSource = refs;
        CommitLabels.IsVisible = refs.Count > 0;
        ToolTip.SetTip(Attribution, commit.When?.LocalDateTime.ToString("f") ?? commit.Date);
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
    }

    private void CloseDiff(object? sender, EventArgs e)
    {
        ClearDiff();
        CommitFiles.Focus();
    }
}
