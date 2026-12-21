using Avalonia.Controls;

namespace RepoLark.Desktop;

public partial class ChangesView : UserControl
{
    public ChangesView()
    {
        InitializeComponent();
        ChangePanel.DataContext = Model;
    }

    internal WorkingChangesViewModel Model { get; } = new();

    internal event Action<ChangeEntry>? FileSelected;

    internal void SetListWidth(double width) => Panes.ColumnDefinitions[0].Width = new GridLength(width);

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
