using Avalonia.Controls;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

public partial class HistoryView : UserControl
{
    public HistoryView() => InitializeComponent();

    internal Commit? ComparisonBase { get; private set; }

    internal event Action<Commit>? CommitSelected;
    internal event Action? MoreRequested;

    internal void SetModel(HistoryViewModel model) =>
        HistorySearch.DataContext = History.DataContext = HistoryHeader.DataContext = model;

    // Returns to the commit list, or hides the whole view.
    internal void ShowList(bool visible)
    {
        Details.Hide();
        ResetComparison();
        History.SelectedIndex = -1;
        History.IsVisible = HistoryHeader.IsVisible = IsVisible = visible;
    }

    internal void ShowCommit(Commit commit, IReadOnlyList<FileChange> files)
    {
        Details.Show(commit, files, ComparisonBase);
        ResetComparison();
        History.IsVisible = HistoryHeader.IsVisible = false;
    }

    internal void SetBusy(bool busy)
    {
        Details.CommitFilePanel.IsEnabled = Details.CommitDiff.IsEnabled = !busy;
        HistorySearch.IsEnabled = History.IsEnabled = Back.IsEnabled = CompareFrom.IsEnabled = More.IsEnabled = !busy;
    }

    private void ResetComparison()
    {
        ComparisonBase = null;
        ComparePrompt.IsVisible = false;
    }

    private void BackToHistory(object? sender, RoutedEventArgs e)
    {
        var index = History.SelectedIndex;
        ShowList(true);
        History.ScrollIntoView(index);
        History.Focus();
    }

    private void BeginComparison(object? sender, RoutedEventArgs e)
    {
        if (Details.DataContext is not Commit commit) return;
        BackToHistory(sender, e);
        ComparisonBase = commit;
        CompareHint.Text = $"Base {commit.ShortId} · Select a second commit";
        ToolTip.SetTip(CompareHint, $"{commit.Id}\n{commit.Subject}");
        ComparePrompt.IsVisible = true;
    }

    private void CancelComparison(object? sender, RoutedEventArgs e) => ResetComparison();

    private void SelectCommit(object? sender, SelectionChangedEventArgs e)
    {
        if (History.SelectedItem is GraphRow row) CommitSelected?.Invoke(row.Commit);
    }

    private void Older(object? sender, RoutedEventArgs e) => MoreRequested?.Invoke();
}
