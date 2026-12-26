using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop;

// A file with the commit that last changed each line, over the history. Selecting a line opens its commit.
public partial class LineAuthorsView : UserControl, ICommitList
{
    public static readonly StyledProperty<int> TabWidthProperty =
        AvaloniaProperty.Register<LineAuthorsView, int>(nameof(TabWidth), 4);
    public static readonly StyledProperty<bool> WrapProperty =
        AvaloniaProperty.Register<LineAuthorsView, bool>(nameof(Wrap), true);
    public static readonly StyledProperty<bool> ShowSpacesProperty =
        AvaloniaProperty.Register<LineAuthorsView, bool>(nameof(ShowSpaces));

    private bool _listing;
    // The line the reader left to look at a commit.
    private int _place = -1;

    public LineAuthorsView()
    {
        InitializeComponent();
        ShowWrap();
        // Tunnel, as the list would only scroll and leave the current line behind.
        Lines.AddHandler(KeyDownEvent, TurnPage, RoutingStrategies.Tunnel);
        SizeChanged += (_, _) => Lines.Classes.Set("narrow", Bounds.Width < 620);
    }

    internal LineAuthorsView(LineAuthorsViewModel model, string back) : this()
    {
        Model = model;
        BackButton.Content = back;
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(model.Rows))
            {
                ListRows();
                // The keyboard waited on a button for the lines to come.
                if (IsKeyboardFocusWithin) FocusLine();
            }
            else if (e.PropertyName == nameof(model.Problem))
            {
                Problem.Text = model.Problem;
                Problem.Detail = (model.Failure as GitException)?.Detail;
            }
            // A button that goes away must not take the keyboard along.
            else if (e.PropertyName == nameof(model.Reading) && CancelRead.IsFocused
                || e.PropertyName == nameof(model.Stopped) && Again.IsFocused) BackButton.Focus();
        };
        // After the handler, which has to run before a binding hides anything.
        DataContext = model;
    }

    internal LineAuthorsViewModel Model { get; } = null!;

    public int TabWidth
    {
        get => GetValue(TabWidthProperty);
        set => SetValue(TabWidthProperty, value);
    }

    public bool Wrap
    {
        get => GetValue(WrapProperty);
        set => SetValue(WrapProperty, value);
    }

    public bool ShowSpaces
    {
        get => GetValue(ShowSpacesProperty);
        set => SetValue(ShowSpacesProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WrapProperty) ShowWrap();
        if (change.Property == TabWidthProperty || change.Property == ShowSpacesProperty) ListRows();
    }

    private void ShowWrap()
    {
        Lines.Classes.Set("wrap", Wrap);
        ScrollViewer.SetHorizontalScrollBarVisibility(Lines, Wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
    }

    private void ListRows()
    {
        if (Model == null) return;
        var selected = Lines.SelectedIndex;
        // The same line stays selected, so there is nothing to open.
        _listing = true;
        Lines.ItemsSource = Model.Rows.Select(row => row with { TabWidth = TabWidth, ShowSpaces = ShowSpaces }).ToArray();
        Lines.SelectedIndex = selected;
        _listing = false;
    }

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

    string ICommitList.BackText => "← Lines";

    HistoryRow? ICommitList.Selected => (Lines.SelectedItem as LineRow)?.Source;

    bool ICommitList.CanGoBack
    {
        set => BackButton.IsEnabled = value;
    }

    void ICommitList.Deselect()
    {
        if (Lines.SelectedIndex >= 0) _place = Lines.SelectedIndex;
        Lines.SelectedIndex = -1;
    }

    void ICommitList.FocusList() => FocusLine();

    // On the line the reader left, when it is still in view, so the arrow keys go on from there.
    private void FocusLine()
    {
        UpdateLayout();
        var at = Lines.SelectedIndex >= 0 ? Lines.SelectedIndex : _place;
        var line = at < 0 ? null : Lines.ContainerFromIndex(at);
        // The list itself does not take the keyboard, and before the lines come there is only the way back.
        if (!((line ?? Lines.GetRealizedContainers().FirstOrDefault())?.Focus() ?? false)) BackButton.Focus();
    }

    private void TurnPage(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.PageUp or Key.PageDown) || Lines.ItemCount == 0) return;
        e.Handled = true;
        var shown = Lines.GetRealizedContainers().Count(line => line.TranslatePoint(default, Lines) is { } top
            && top.Y >= 0 && top.Y + line.Bounds.Height <= Lines.Bounds.Height);
        var from = Lines.SelectedIndex >= 0 ? Lines.SelectedIndex
            : (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } line ? Lines.IndexFromContainer(line) : 0;
        var to = Math.Clamp(from + Math.Max(1, shown - 1) * (e.Key == Key.PageDown ? 1 : -1), 0, Lines.ItemCount - 1);
        Lines.ScrollIntoView(to);
        UpdateLayout();
        Lines.SelectedIndex = to;
        Lines.ContainerFromIndex(to)?.Focus(NavigationMethod.Directional);
    }

    void ICommitList.NoteHead(string? head) => Model.NoteHead(head);

    void ICommitList.NoteShown(bool shown)
    {
        if (shown) Model.Return();
        else Model.Leave();
    }

    void ICommitList.Close() => Model.Cancel();

    private void BackClicked(object? sender, RoutedEventArgs e) => BackRequested?.Invoke();

    private void SelectLine(object? sender, SelectionChangedEventArgs e)
    {
        if (_listing || Lines.SelectedItem is not LineRow row) return;
        // Its commit is open already.
        if (e.RemovedItems is [LineRow last] && last.Source == row.Source) return;
        CommitSelected?.Invoke(row.Commit);
    }
}
