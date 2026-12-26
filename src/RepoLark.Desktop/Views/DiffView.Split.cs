using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop;

// The split view: the rows of the same list with the old line on the left and the new one on the right.
public partial class DiffView
{
    // Below this, a side has too little room for code, and the diff stays unified.
    internal const double SplitWidth = 600;

    public static readonly StyledProperty<bool> SplitProperty = AvaloniaProperty.Register<DiffView, bool>(nameof(Split));

    private IReadOnlyList<DiffPair> _pairs = [];
    private bool _split;
    private double _widest;

    static DiffView()
    {
        SplitProperty.Changed.AddClassHandler<DiffView>((view, _) => view.ArrangeSplit());
        KeyDownEvent.AddClassHandler<DiffView>((view, e) => view.ScrollSides(e), RoutingStrategies.Tunnel);
        PointerWheelChangedEvent.AddClassHandler<DiffView>((view, e) => view.ScrollSides(e), RoutingStrategies.Tunnel);
    }

    // What the user chose. A narrow view is unified all the same.
    public bool Split
    {
        get => GetValue(SplitProperty);
        set => SetValue(SplitProperty, value);
    }

    internal event Action<bool>? SplitToggled;

    private bool HasRoomToSplit => Bounds.Width is 0 or >= SplitWidth;

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        // Not during layout, which the change of rows needs for itself.
        if (_split != (Split && HasRoomToSplit) || SplitLines.IsEnabled != HasRoomToSplit)
            Dispatcher.UIThread.Post(ArrangeSplit, DispatcherPriority.Loaded);
    }

    private void ToggleSplit(object? sender, RoutedEventArgs e) => SplitToggled?.Invoke(SplitLines.IsChecked == true);

    private void ArrangeSplit()
    {
        SplitLines.IsChecked = Split;
        SplitLines.IsEnabled = HasRoomToSplit;
        ToolTip.SetTip(SplitLines, HasRoomToSplit ? null : "Widen the diff to see the old and new lines side by side");
        var split = Split && HasRoomToSplit;
        if (split == _split) return;

        var selected = LineAt(DiffLines.SelectedIndex);
        var top = LineAt(TopRow());
        var focused = DiffLines.IsKeyboardFocusWithin;
        _split = split;
        DiffLines.Classes.Set("split", split);
        AutomationProperties.SetName(DiffLines, split ? "Split diff" : "Unified diff");
        ShowWrap();
        if (_rows.Count == 0) return;
        ListRows();
        DiffLines.SelectedIndex = RowOf(selected);
        UpdateHunks();
        // From below, so that the row stops at the top.
        DiffLines.ScrollIntoView(DiffLines.ItemCount - 1);
        DiffLines.ScrollIntoView(Math.Max(0, RowOf(top)));
        if (focused) DiffLines.Focus();
    }

    // The rows to list, in the way they are shown now.
    private IReadOnlyList<object> Arrange(IReadOnlyList<DiffRow> rows)
    {
        ResetSides();
        var shown = _split ? SplitRow.From(rows, _pairs) : rows;
        _hunks = shown.Index().Where(pair => pair.Item is DiffRow { Line.IsHunkHeader: true })
            .Select(pair => pair.Index).ToArray();
        return shown;
    }

    // The line of the unified diff that a row starts with, and the row that holds a line. -1 for none.
    private int LineAt(int row) => row < 0 || !_split ? row : row < _pairs.Count ? _pairs[row].First : -1;

    private int RowOf(int line)
    {
        if (line < 0 || !_split) return line;
        for (var i = 0; i < _pairs.Count; i++)
            if (_pairs[i].Old == line || _pairs[i].New == line) return i;
        return -1;
    }

    private int TopRow() => Scroller is { Offset.Y: > 0 } scroller
        ? DiffLines.GetRealizedContainers().Where(row => row.Bounds.Bottom > scroller.Offset.Y)
            .Select(DiffLines.IndexFromContainer).DefaultIfEmpty(0).Min()
        : 0;

    // Sideways, both sides move by the same amount. The scroll bar below them holds it.
    private double SideOffset
    {
        get => Sideways.Value;
        set => Sideways.Value = value;
    }

    private void SidesScrolled(object? sender, RangeBaseValueChangedEventArgs e) =>
        DiffLines.SetValue(SideScroll.OffsetProperty, e.NewValue);

    private void ResetSides()
    {
        SideOffset = _widest = 0;
        Sideways.IsVisible = false;
        // A row that happens to stay the same would not say its width again.
        foreach (var side in DiffLines.GetVisualDescendants().OfType<SideScroll>()) side.InvalidateArrange();
    }

    // A row reports how wide its code is and how much of it shows. As in the unified diff, only rows on screen count.
    internal void FitSides(double width, double viewport)
    {
        _widest = Math.Max(_widest, width);
        Sideways.ViewportSize = viewport;
        Sideways.LargeChange = viewport;
        Sideways.Maximum = Math.Max(0, _widest - viewport);
        FitSideways();
    }

    // It scrolls the lines, so it goes away with them.
    private void FitSideways() => Sideways.IsVisible = _split && !Wrap && Sideways.Maximum > 1 && !ShowsContent;

    private void ScrollSides(KeyEventArgs e)
    {
        if (!Sideways.IsVisible || e.KeyModifiers != KeyModifiers.None || !DiffLines.IsKeyboardFocusWithin) return;
        if (e.Key is not (Key.Left or Key.Right)) return;
        SideOffset += e.Key == Key.Left ? -Sideways.SmallChange : Sideways.SmallChange;
        e.Handled = true;
    }

    private void ScrollSides(PointerWheelEventArgs e)
    {
        if (!Sideways.IsVisible) return;
        var delta = e.Delta.X != 0 ? e.Delta.X : e.KeyModifiers == KeyModifiers.Shift ? e.Delta.Y : 0;
        if (delta == 0) return;
        SideOffset -= delta * Sideways.SmallChange;
        e.Handled = true;
    }
}
