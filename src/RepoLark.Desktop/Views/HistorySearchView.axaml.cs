using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// The commits a search found, or the ones that changed a file, as a flat list over the history.
public partial class HistorySearchView : UserControl, ICommitList
{
    public HistorySearchView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Results.Classes.Set("narrow", Bounds.Width < HistoryView.NarrowWidth);
    }

    internal HistorySearchView(CommitSearchViewModel model, string back) : this()
    {
        DataContext = Model = model;
        BackButton.Content = back;
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(model.Problem)) return;
            Problem.Text = model.Problem;
            Problem.Detail = (model.Failure as GitException)?.Detail;
        };
        var filters = new SearchFiltersView { DataContext = model.Form };
        var flyout = new Flyout { Content = filters, Placement = PlacementMode.BottomEdgeAlignedRight };
        filters.SearchRequested += () =>
        {
            if (!model.Form.Check()) return;
            flyout.Hide();
            model.SearchCommand.Execute(null);
        };
        Filters.Flyout = flyout;
    }

    internal CommitSearchViewModel Model { get; } = null!;

    private event Action<Commit>? CommitSelected;
    private event Action? BackRequested;

    event Action<Commit>? ICommitList.CommitSelected
    {
        add => CommitSelected += value;
        remove => CommitSelected -= value;
    }

    event Action? ICommitList.BackRequested
    {
        add => BackRequested += value;
        remove => BackRequested -= value;
    }

    HistoryRow? ICommitList.Selected => (Results.SelectedItem as SearchRow)?.Row;

    bool ICommitList.CanGoBack
    {
        set => BackButton.IsEnabled = value;
    }

    void ICommitList.Deselect() => Results.SelectedIndex = -1;

    void ICommitList.FocusList()
    {
        UpdateLayout();
        // The list itself does not take the keyboard, and before the commits come there is only the way back.
        if (Results.ContainerFromIndex(Math.Max(0, Results.SelectedIndex)) is { } row && row.Focus()) return;
        if (Model.IsFile) BackButton.Focus();
        else SearchText.Focus();
    }

    void ICommitList.NoteHead(string? head) => Model.NoteHead(head);

    void ICommitList.Close() => Model.Cancel();

    private void SearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Model.SearchCommand.Execute(null);
    }

    private void BackClicked(object? sender, RoutedEventArgs e) => BackRequested?.Invoke();

    private void SelectCommit(object? sender, SelectionChangedEventArgs e)
    {
        if (Results.SelectedItem is SearchRow row) CommitSelected?.Invoke(row.Row.Commit);
    }
}
