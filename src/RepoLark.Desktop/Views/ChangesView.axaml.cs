using Avalonia.Controls;

namespace RepoLark.Desktop;

public partial class ChangesView : UserControl
{
    private GridLength _fitted = new(64);

    public ChangesView()
    {
        InitializeComponent();
        ChangePanel.DataContext = Model;
        SizeChanged += (_, _) => FitPane();
        Lists.SizeChanged += (_, _) => FitLists();
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Model.Staged) or nameof(Model.Unstaged)) FitLists();
        };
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
        const double header = 32, row = 36, splitter = 6;
        var staged = Lists.RowDefinitions[0];
        var available = Lists.Bounds.Height - splitter;
        if (available <= 0) return;
        staged.MaxHeight = Math.Max(staged.MinHeight, available - Lists.RowDefinitions[2].MinHeight);
        if (staged.Height != _fitted) return; // The splitter was moved.
        var unstaged = Math.Min(header + row * Model.Unstaged.Count, available / 2);
        staged.Height = _fitted = new(Math.Clamp(header + row * Model.Staged.Count, staged.MinHeight,
            Math.Max(staged.MinHeight, available - unstaged)));
    }

    internal WorkingChangesViewModel Model { get; } = new();

    internal event Action<ChangeEntry>? FileSelected;

    internal bool IsSelected(ChangeEntry entry) =>
        ReferenceEquals(Unstaged.SelectedItem, entry) || ReferenceEquals(Staged.SelectedItem, entry);

    internal void ClearSelection() => Unstaged.SelectedIndex = Staged.SelectedIndex = -1;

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

    private void SelectChange(object? sender, SelectionChangedEventArgs e)
    {
        var list = (ListBox)sender!;
        if (list.SelectedItem is not ChangeEntry entry)
        {
            if (Unstaged.SelectedItem == null && Staged.SelectedItem == null) CloseDiff();
            return;
        }
        // A file edited after staging appears in both lists. Only one side is open at a time.
        (list == Unstaged ? Staged : Unstaged).SelectedIndex = -1;
        FileSelected?.Invoke(entry);
    }
}
