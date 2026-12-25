using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Another list whose commits open in the details beside the history, such as search results or a file's history.
internal interface ICommitList
{
    event Action<Commit>? CommitSelected;
    event Action? BackRequested;
    HistoryRow? Selected { get; }
    bool CanGoBack { set; }
    // What the way back to this list says.
    string BackText => "← Results";
    void Deselect();
    void FocusList();
    // The repository was read again, and HEAD is here now.
    void NoteHead(string? head);
    // The user went to another view or tab, or came back.
    void NoteShown(bool shown) { }
    // The list is gone for good, so anything it reads can stop.
    void Close();
}

// The lists that lie over the history. Each keeps its rows, place and selection while another is on top, and going
// back shows the commit that was selected there again.
public partial class HistoryView
{
    private readonly Stack<(ICommitList List, Action? Left)> _lists = new();
    private readonly HistorySearchForm _search = new();

    internal ICommitList? Top => _lists.Count == 0 ? null : _lists.Peek().List;

    internal string BackText => Top?.BackText ?? "← History";

    private HistoryRow? SelectedRow => Top != null ? Top.Selected : History.SelectedItem as HistoryRow;

    // The text to find comes from the box above the list and the rest from the filters beside it.
    internal event Action<HistorySearchForm>? SearchRequested;

    // Left runs in place of showing the list below, for a list that was opened from another view.
    internal void Open<T>(T list, Action? left = null) where T : Control, ICommitList
    {
        Details.Hide();
        Problem.Text = null;
        // One opened from that view earlier has no way back to it any more.
        while (left != null && _lists.Count > 0 && _lists.Peek().Left != null) Pop();
        foreach (var below in Lists.Children) below.IsVisible = false;
        Lists.Children.Add(list);
        _lists.Push((list, left));
        list.CommitSelected += commit => CommitSelected?.Invoke(commit);
        list.BackRequested += CloseList;
        ShowLists();
        list.FocusList();
    }

    // The rows of the top list are changing, so the commit opened from one goes too.
    internal void HideDetails()
    {
        Details.Hide();
        FitPanes();
    }

    private void ShowLists()
    {
        if (Browser.DataContext is HistoryViewModel model) model.Covered = Top != null;
        FitPanes();
    }

    private Action? Pop()
    {
        var (list, left) = _lists.Pop();
        list.Close();
        Lists.Children.RemoveAt(Lists.Children.Count - 1);
        if (Lists.Children.Count > 0) Lists.Children[^1].IsVisible = true;
        return left;
    }

    private void CloseList()
    {
        if (Top == null) return;
        Details.Hide();
        Problem.Text = null;
        var left = Pop();
        ShowLists();
        if (left != null)
        {
            left();
            return;
        }
        // While two commits are being compared, the next one selected is the second.
        if (ComparisonBase != null) Deselect();
        if (Top != null) Top.FocusList();
        else FocusHistory();
        if (SelectedRow is { } row) CommitSelected?.Invoke(row.Commit);
    }

    // The list itself does not take the keyboard, and without a selection its first row does.
    private void FocusHistory()
    {
        UpdateLayout();
        (History.ContainerFromIndex(Math.Max(0, History.SelectedIndex)) ?? History.GetRealizedContainers().FirstOrDefault())?.Focus(NavigationMethod.Tab);
    }

    internal void CloseLists()
    {
        while (Top != null) Pop();
        ShowLists();
    }

    internal void Deselect()
    {
        if (Top != null) Top.Deselect();
        else History.SelectedIndex = -1;
    }

    private void NoteHead(string? head)
    {
        foreach (var (list, _) in _lists) list.NoteHead(head);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty) NoteShown();
    }

    // This view was shown or hidden, or the tab it is in.
    internal void NoteShown()
    {
        foreach (var (list, _) in _lists) list.NoteShown(IsEffectivelyVisible);
    }

    private void WireSearch()
    {
        var filters = new SearchFiltersView { DataContext = _search };
        SearchFilters.Flyout = new Flyout { Content = filters, Placement = PlacementMode.BottomEdgeAlignedRight };
        filters.SearchRequested += SearchAllCommits;
        HistorySearch.SizeChanged += (_, _) => FitSearch();
    }

    // In a narrow list, what filters the commits moves under the search box and the count, so that none covers another.
    private void FitSearch()
    {
        var narrow = HistorySearch.Bounds.Width < 400;
        var columns = HistorySearch.ColumnDefinitions;
        columns[0].MinWidth = narrow ? HistoryKind.Width : 0;
        columns[3].MinWidth = narrow ? 52 : 78;
        Grid.SetColumnSpan(HistoryFilter, narrow ? 2 : 1);
        Grid.SetColumn(HistoryKind, narrow ? 0 : 1);
        Grid.SetColumnSpan(ClearHistoryFilter, narrow ? 2 : 1);
        Grid.SetColumn(HistoryCount, narrow ? 2 : 3);
        Grid.SetColumnSpan(HistoryCount, narrow ? 3 : 1);
        foreach (var part in new Control[] { HistoryKind, ClearHistoryFilter, SearchFilters })
        {
            Grid.SetRow(part, narrow ? 1 : 0);
            part.Margin = new Thickness(0, narrow ? 8 : 0, 0, 0);
        }
    }

    private void SearchAllClicked(object? sender, RoutedEventArgs e) => SearchAllCommits();

    private void FilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Browser.DataContext is not HistoryViewModel { CanSearchAll: true }) return;
        e.Handled = true;
        SearchAllCommits();
    }

    private void SearchAllCommits()
    {
        _search.Text = (Browser.DataContext as HistoryViewModel)?.Query;
        if (!_search.Check())
        {
            SearchFilters.Flyout!.ShowAt(SearchFilters);
            return;
        }
        SearchFilters.Flyout!.Hide();
        SearchRequested?.Invoke(_search.Copy());
    }
}
