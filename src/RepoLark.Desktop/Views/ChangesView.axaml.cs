using Avalonia.Controls;

namespace RepoLark.Desktop;

public partial class ChangesView : UserControl
{
    private GridLength _fitted = new(56);

    public ChangesView()
    {
        InitializeComponent();
        ChangePanel.DataContext = Model;
        SizeChanged += (_, _) => FitPane();
        Lists.SizeChanged += (_, _) => FitLists();
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Model.StagedRows)) ShowRows(Staged, Model.StagedRows);
            else if (e.PropertyName == nameof(Model.UnstagedRows)) ShowRows(Unstaged, Model.UnstagedRows);
            else if (e.PropertyName == nameof(Model.AsTree)) TreeChanged?.Invoke(Model.AsTree);
        };
        ShowRows(Staged, Model.StagedRows);
        ShowRows(Unstaged, Model.UnstagedRows);
        Wire(Staged, Unstaged);
        Wire(Unstaged, Staged);
    }

    // A file edited after staging appears in both lists. Only one side is open at a time.
    private void Wire(FileListBox list, FileListBox other)
    {
        list.FileOpened += entry =>
        {
            other.Forget();
            FileSelected?.Invoke(entry);
        };
        list.FileClosed += () =>
        {
            if (other.Open == null) CloseDiff();
        };
    }

    // Opening or closing a folder changes how many rows the list has to fit.
    private void ShowRows(FileListBox list, FileRows rows)
    {
        rows.CollectionChanged += (_, _) => FitLists();
        list.Show(rows);
        FitLists();
    }

    private void FitPane()
    {
        // Leaves room to read a diff beside the lists, and for the lists above the commit box in a short window.
        Panes.ColumnDefinitions[0].MaxWidth = Math.Clamp(Bounds.Width - 300, 320, 560);
        ChangePanel.Classes.Set("short", Bounds.Height < 400);
        CommitDescription.Height = Bounds.Height < 440 ? 34 : Bounds.Height < 520 ? 52 : 76;
    }

    // Unstaged files follow the staged ones directly. When both lists are long, they share the space.
    private void FitLists()
    {
        const double header = 28, row = 28, splitter = 6;
        var staged = Lists.RowDefinitions[0];
        var available = Lists.Bounds.Height - splitter;
        if (available <= 0) return;
        staged.MaxHeight = Math.Max(staged.MinHeight, available - Lists.RowDefinitions[2].MinHeight);
        if (staged.Height != _fitted) return; // The splitter was moved.
        var unstaged = Math.Min(header + row * Model.UnstagedRows.Count, available / 2);
        staged.Height = _fitted = new(Math.Clamp(header + row * Model.StagedRows.Count, staged.MinHeight,
            Math.Max(staged.MinHeight, available - unstaged)));
    }

    internal WorkingChangesViewModel Model { get; } = new();

    internal event Action<ChangeEntry>? FileSelected;

    internal event Action<bool>? TreeChanged;

    internal bool IsSelected(ChangeEntry entry) => (entry.Staged ? Staged : Unstaged).Open == entry.File;

    internal void ClearSelection()
    {
        Unstaged.Forget();
        Staged.Forget();
        CloseDiff();
    }

    internal void ShowDiff(bool visible)
    {
        WorkingDiff.IsVisible = visible;
        WorkingEmpty.IsVisible = !visible;
    }

    internal void CloseDiff()
    {
        WorkingDiff.Clear();
        ShowDiff(false);
    }
}
