using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

public partial class HistoryView : UserControl
{
    private const double PaneWidth = 340;
    // Below this, a row has no room for the author beside a readable message.
    internal const double NarrowWidth = 480;

    public HistoryView()
    {
        InitializeComponent();
        Details.ReviewChanged += FitPanes;
        Details.CompareRequested += BeginComparison;
        SizeChanged += (_, _) => FitPanes();
        Browser.SizeChanged += (_, _) => History.Classes.Set("narrow", Browser.Bounds.Width < NarrowWidth);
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

    private bool _renewing;

    // Takes the history read again behind the user's back, and leaves everything on screen in its place. False when the
    // open commit is gone from it, or the list is of lost commits, which is read again as well.
    internal bool Renew(HistoryViewModel model)
    {
        var open = Details.IsVisible ? (Details.DataContext as Commit)?.Id : null;
        var row = model.Rows.FirstOrDefault(row => row.Commit.Id == open);
        if (Recovering || Top == null && open != null && row == null) return false;

        var before = History.Items.Cast<HistoryRow>().Select(item => item.Commit.Id).ToArray();
        var selected = (History.SelectedItem as HistoryRow)?.Commit.Id;
        var focused = (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as ListBoxItem) is { } item
            && History.IndexFromContainer(item) is >= 0 and var at ? (Id: before[at], Ring: item.Classes.Contains(":focus-visible")) : default;
        var offset = History.Scroll?.Offset ?? default;
        var height = History.GetRealizedContainers().FirstOrDefault()?.Bounds.Height ?? 0;
        var top = height > 0 ? Math.Min((int)(offset.Y / height), before.Length - 1) : -1;

        _renewing = true;
        SetModel(model);
        var after = model.VisibleRows.Select(item => item.Commit.Id).ToList();
        History.SelectedIndex = selected == null ? -1 : after.IndexOf(selected);
        _renewing = false;
        UpdateLayout();
        // New commits come in above what is being read, but show when the list is at its top.
        if (History.Scroll is { } scroll && offset.Y > 0 && top >= 0 && after.IndexOf(before[top]) is >= 0 and var now)
            scroll.Offset = offset.WithY(offset.Y + (now - top) * height);
        if (focused.Id != null)
        {
            UpdateLayout();
            History.ContainerFromIndex(after.IndexOf(focused.Id))?.Focus(focused.Ring ? NavigationMethod.Tab : NavigationMethod.Unspecified);
        }
        if (row != null && Top == null) Details.ShowLabels(row.Refs);
        return true;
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
        && !(Details.IsVisible && (Details.DataContext as Commit)?.Id == row.Commit.Id) ? row.Commit : null;

    // While one commit or file is read, the list stays usable, so the arrow keys keep working.
    // During a refresh that the user did not ask for, only what writes is turned off.
    internal void SetBusy(bool busy, bool listStays = false, bool unasked = false)
    {
        Recover.IsEnabled = !busy || listStays;
        Details.Actions.IsEnabled = !busy;
        Details.CommitFilePanel.IsEnabled = Details.CommitDiff.IsEnabled = !busy || unasked;
        Back.IsEnabled = !busy || unasked;
        if (Top != null) Top.CanGoBack = !busy || unasked;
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
        if (!_renewing && History.SelectedItem is HistoryRow row) CommitSelected?.Invoke(row.Commit);
    }

    private void Older(object? sender, RoutedEventArgs e) => MoreRequested?.Invoke();
}
