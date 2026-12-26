using Avalonia.Controls;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// The stash list, and beside it what the selected one holds.
public partial class StashesView : UserControl
{
    private RefsViewModel? _model;
    private bool _listing;
    private bool _canWrite;

    public StashesView()
    {
        InitializeComponent();
        // A stash is a commit to Git, but none of what can be done with one in the history fits it.
        Details.Actions.Children.Clear();
        Details.Actions.Children.Add(Apply);
        Details.Actions.Children.Add(Pop);
        Apply.Click += (_, _) => Ask(pop: false, Apply);
        Pop.Click += (_, _) => Ask(pop: true, Pop);
        Details.ReviewChanged += FitPanes;
        SizeChanged += (_, _) => FitPanes();
        DataContextChanged += (_, _) =>
        {
            if (_model != null) _model.PropertyChanged -= ModelChanged;
            _model = DataContext as RefsViewModel;
            if (_model == null) return;
            _model.PropertyChanged += ModelChanged;
            Fill();
        };
    }

    internal Button Apply { get; } = new() { Classes = { "small" }, Content = "Apply…", [ToolTip.TipProperty] = "Bring the changes back and keep the stash" };
    internal Button Pop { get; } = new() { Classes = { "small" }, Content = "Pop…", [ToolTip.TipProperty] = "Bring the changes back, then remove the stash from the list" };

    // The stash the details are about. It stays when the list moves, as only the ID says which one it is.
    internal StashEntry? Selected { get; private set; }

    internal event Action<StashEntry>? StashSelected;
    internal event Action<StashEntry, bool, Control>? ApplyRequested;
    internal event Action<Control>? CreateRequested;

    // Without a writer, stashes can only be read.
    internal bool CanWrite
    {
        set => Create.IsVisible = Details.Actions.IsVisible = _canWrite = value;
    }

    private void ModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RefsViewModel.CanAct)) Details.Actions.IsEnabled = _model!.CanAct;
        if (e.PropertyName == nameof(RefsViewModel.Stashes)) Fill();
    }

    // Not a binding, as the list drops its selection with its rows and this finds the same stash again.
    private void Fill()
    {
        _listing = true;
        StashList.ItemsSource = _model!.Stashes;
        StashList.SelectedItem = Selected == null ? null
            : _model.Stashes.FirstOrDefault(item => item.Entry == Selected) ?? _model.Stashes.FirstOrDefault(item => item.Entry?.Id == Selected.Id);
        _listing = false;
        if (StashList.SelectedItem is not StashItem { Entry: { } entry })
        {
            if (Selected != null) Close();
        }
        else if (entry != Selected)
        {
            Selected = entry;
            if (Details.IsVisible) ShowPlace(entry);
        }
    }

    private void SelectionMoved(object? sender, SelectionChangedEventArgs e)
    {
        if (_listing || (StashList.SelectedItem as StashItem)?.Entry is not { } entry || entry == Selected) return;
        Close();
        Selected = entry;
        StashSelected?.Invoke(entry);
    }

    internal void Show(StashEntry entry, IReadOnlyList<FileChange> files)
    {
        Details.ClearDiff();
        Details.Show(new(entry.Id, entry.Base == null ? [] : [entry.Base], "", "", entry.Title), files, null, []);
        ShowPlace(entry);
        int staged = files.Count(file => file.Staged), untracked = files.Count(file => file.Untracked);
        Details.Comparison.Text = (files.Count == 1 ? "1 changed file" : $"{files.Count:N0} changed files")
            + (staged > 0 ? $" · {staged:N0} staged" : "") + (untracked > 0 ? $" · {untracked:N0} untracked" : "");
        ToolTip.SetTip(Details.Comparison, $"Made on {entry.Base}");
        Details.Actions.IsVisible = _canWrite;
        DetailPane.IsVisible = true;
        FitPanes();
    }

    private void ShowPlace(StashEntry entry)
    {
        Details.Attribution.Text = $"{new StashItem("") { Entry = entry }.Origin} · {entry.Name}";
        ToolTip.SetTip(Details.Attribution, entry.When?.LocalDateTime.ToString("f"));
    }

    // Leaves the list alone.
    internal void Close()
    {
        Selected = null;
        Details.Hide();
        DetailPane.IsVisible = false;
        Problem.Text = null;
        FitPanes();
    }

    // As in the history: a diff takes the whole view, and otherwise the list and the details sit side by side.
    private void FitPanes()
    {
        var reading = Details.IsVisible && Details.CommitDiff.IsVisible;
        Browser.IsVisible = !reading;
        Grid.SetColumn(DetailPane, reading ? 0 : 1);
        Grid.SetColumnSpan(DetailPane, reading ? 2 : 1);
        DetailPane.BorderThickness = new(reading ? 0 : 1, 0, 0, 0);
        DetailPane.Width = reading ? double.NaN : Math.Clamp(Bounds.Width * 0.42, 260, 400);
    }

    private void Ask(bool pop, Button opener)
    {
        if (Selected is { } entry) ApplyRequested?.Invoke(entry, pop, opener);
    }

    private void CreateClicked(object? sender, RoutedEventArgs e) => CreateRequested?.Invoke(Create);
}
