using Avalonia.Controls;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

public partial class HistoryView : UserControl
{
    private const double PaneWidth = 340;

    public HistoryView()
    {
        InitializeComponent();
        Details.ReviewChanged += FitPanes;
        Details.CompareRequested += BeginComparison;
        SizeChanged += (_, _) => FitPanes();
        WireSearch();
    }

    // The diff takes the whole view. Otherwise the list and the details sit side by side.
    private void FitPanes()
    {
        var reading = Details.IsVisible && Details.CommitDiff.IsVisible;
        Browser.IsVisible = !reading;
        Back.IsVisible = reading;
        Back.Content = BackText;
        Grid.SetColumn(DetailPane, reading ? 0 : 1);
        Grid.SetColumnSpan(DetailPane, reading ? 2 : 1);
        DetailPane.BorderThickness = new(reading ? 0 : 1, 0, 0, 0);
        DetailPane.Width = reading ? double.NaN : Math.Clamp(Bounds.Width * 0.34, 240, PaneWidth);
        FitRecover(reading);
    }

    internal Commit? ComparisonBase { get; private set; }

    internal event Action<Commit>? CommitSelected;
    internal event Action? MoreRequested;

    internal void SetModel(HistoryViewModel model)
    {
        model.Covered = Top != null;
        Browser.DataContext = model;
        NoteHead(model.Head);
    }

    // Returns to the commit list, or hides the whole view.
    internal void ShowList(bool visible)
    {
        Details.Hide();
        ResetComparison();
        Problem.Text = null;
        Deselect();
        FitPanes();
        IsVisible = visible;
        if (visible) Recover.Deselect();
        else CloseRecover();
    }

    internal void ShowCommit(Commit commit, IReadOnlyList<FileChange> files)
    {
        // Another search can have taken the row away while this was read.
        if (Top != null && !Equals(SelectedRow?.Commit, commit)) return;
        Details.Show(commit, files, ComparisonBase, SelectedRow?.Refs ?? []);
        ResetComparison();
        FitPanes();
    }

    // The commit whose details are on screen, when the selection has not moved on.
    internal Commit? Unread => SelectedRow is { } row
        && !(Details.IsVisible && Equals(Details.DataContext, row.Commit)) ? row.Commit : null;

    // While one commit or file is read, the list stays usable, so the arrow keys keep working.
    internal void SetBusy(bool busy, bool listStays = false, bool unasked = false)
    {
        Recover.IsEnabled = !busy || listStays;
        Details.CommitFilePanel.IsEnabled = Details.CommitDiff.IsEnabled = Details.Actions.IsEnabled = !busy;
        Back.IsEnabled = !busy;
        if (Top != null) Top.CanGoBack = !busy;
        Table.IsEnabled = More.IsEnabled = !busy || listStays;
        // Typing goes on during a refresh that the user did not ask for.
        Browser.IsEnabled = !busy || listStays || unasked;
    }

    private void ResetComparison()
    {
        ComparisonBase = null;
        ComparePrompt.IsVisible = false;
    }

    private void BackToHistory(object? sender, RoutedEventArgs e)
    {
        if (Recovering)
        {
            // The commit stays open beside the list it came from.
            Details.ClearDiff();
            Recover.FocusList();
            return;
        }
        var index = History.SelectedIndex;
        ShowList(true);
        if (Top != null)
        {
            Top.FocusList();
            return;
        }
        History.ScrollIntoView(index);
        History.Focus();
    }

    internal Button CompareFrom => Details.CompareFrom;

    private void BeginComparison()
    {
        if (Details.DataContext is not Commit commit) return;
        CloseRecover(); // The second commit is chosen in the history.
        BackToHistory(this, new());
        ComparisonBase = commit;
        CompareHint.Text = $"Comparing from {commit.ShortId} · Select a second commit";
        ToolTip.SetTip(CompareHint, $"{commit.Id}\n{commit.Subject}");
        ComparePrompt.IsVisible = true;
    }

    private void CancelComparison(object? sender, RoutedEventArgs e) => ResetComparison();

    private void SelectCommit(object? sender, SelectionChangedEventArgs e)
    {
        if (History.SelectedItem is HistoryRow row) CommitSelected?.Invoke(row.Commit);
    }

    private void Older(object? sender, RoutedEventArgs e) => MoreRequested?.Invoke();
}
