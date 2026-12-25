using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Resolves one conflicted file by choosing between the two sides, conflict by conflict. It only holds the choices:
// WorkspaceView reads the sides and saves the result.
public partial class ResolveView : UserControl
{
    public static readonly StyledProperty<int> TabWidthProperty = AvaloniaProperty.Register<ResolveView, int>(nameof(TabWidth), 4);
    public static readonly StyledProperty<bool> ShowSpacesProperty = AvaloniaProperty.Register<ResolveView, bool>(nameof(ShowSpaces));
    public static readonly StyledProperty<double> LineHeightProperty = AvaloniaProperty.Register<ResolveView, double>(nameof(LineHeight), 22);
    public static readonly StyledProperty<double> CodeSizeProperty = AvaloniaProperty.Register<ResolveView, double>(nameof(CodeSize), 12);
    // How far the long lines of all panes are moved to the left.
    public static readonly StyledProperty<Thickness> ShiftProperty = AvaloniaProperty.Register<ResolveView, Thickness>(nameof(Shift));

    // Lines around the chosen one that are edited with it, where Git merged them.
    private const int Around = 10;

    private ResolutionDraft? _draft;
    private ResolveRows? _rows;
    // The part the buttons act on.
    private int _part;
    private int? _editing;
    private string _before = "";
    private double _top;
    private int _longest;
    private bool _showing, _ready = true, _over;

    public ResolveView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Fit();
        Sideways.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty) Shift = new(-Sideways.Value, 0, 0, 0);
        };
        foreach (var list in new[] { Sides, Result })
        {
            list.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => Follow(list));
            // A line can be too long for its pane, and the wheel then moves all panes.
            list.AddHandler(PointerWheelChangedEvent, (_, e) =>
            {
                var step = e.KeyModifiers == KeyModifiers.Shift && e.Delta.X == 0 ? e.Delta.Y : e.Delta.X;
                if (step == 0) return;
                Sideways.Value -= step * 50;
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
        }
        // Before a list takes the arrow for itself.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.Alt || e.Key is not (Key.Up or Key.Down)) return;
            Jump(e.Key == Key.Down ? 1 : -1);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Panes.SelectedItem = SidesPane;
        Fit();
        Clear();
    }

    public int TabWidth { get => GetValue(TabWidthProperty); set => SetValue(TabWidthProperty, value); }
    public bool ShowSpaces { get => GetValue(ShowSpacesProperty); set => SetValue(ShowSpacesProperty, value); }
    public double LineHeight { get => GetValue(LineHeightProperty); set => SetValue(LineHeightProperty, value); }
    public double CodeSize { get => GetValue(CodeSizeProperty); set => SetValue(CodeSizeProperty, value); }
    public Thickness Shift { get => GetValue(ShiftProperty); private set => SetValue(ShiftProperty, value); }

    internal event Action? SaveRequested;
    internal event Action? CancelRequested;

    internal ResolutionDraft? Draft => _draft;
    internal bool Editing => _editing != null;
    // Whether closing would lose something.
    internal bool HasChanges => _draft?.Changed == true || Editing && Editor.Text != _before;

    // Off while Git runs. Choosing goes on.
    internal bool Ready
    {
        set
        {
            _ready = value;
            Update();
        }
    }

    // Before the sides are read.
    internal void Begin(string path)
    {
        Clear();
        PathText.Text = path;
        ToolTip.SetTip(PathText, path);
        Wait("Reading the two sides…");
    }

    internal void Wait(string text) => Reading.Text = text;

    internal void Clear()
    {
        (_draft, _rows, _editing, _over, _top) = (null, null, null, false, 0);
        Problem.Text = LeftText.Text = Reading.Text = null;
        _showing = true;
        Sides.ItemsSource = Result.ItemsSource = null;
        _showing = false;
        Editor.Text = "";
        Reading.IsVisible = true;
        Body.IsVisible = Actions.IsVisible = Panes.IsVisible = StartedFrom.IsVisible = false;
        Update();
    }

    internal void Show(ConflictText file, string mine, string theirs)
    {
        _draft = new(file);
        MineTitle.Text = mine;
        TheirsTitle.Text = theirs;
        StartedFrom.IsVisible = file.Edited;
        Reading.IsVisible = false;
        Body.IsVisible = Actions.IsVisible = Panes.IsVisible = true;
        _longest = file.Parts.SelectMany(part => part.Ours.Concat(part.Theirs)).Select(Columns).DefaultIfEmpty().Max();
        Sideways.Value = 0;
        Arrange();
        List();
        Jump(1, from: -1);
        FocusRow();
    }

    // The conflict is no longer there to be saved to. What was chosen stays, to be read or copied.
    internal void EndWith(string text)
    {
        _over = true;
        Problem.Text = text;
        Update();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (_draft == null) return;
        if (change.Property == TabWidthProperty || change.Property == ShowSpacesProperty || change.Property == LineHeightProperty) List();
        if (change.Property == CodeSizeProperty) FitSideways();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
        if (Editing && Editor.Text == _before) StopEditing();
        // An edit under way is asked about like any choice.
        else CancelRequested?.Invoke();
        e.Handled = true;
    }

    private string Draw(string text) => new DiffRow(new DiffLine(" " + text, 1, 1), TabWidth, ShowSpaces).Code;

    private int Columns(string line) => line.Length + line.Count(character => character == '\t') * (TabWidth - 1);

    // Lists the draft as it is now, and stays where the reader was.
    private void List()
    {
        var focused = Sides.IsKeyboardFocusWithin || Result.IsKeyboardFocusWithin;
        _rows = new(_draft!, Draw);
        _showing = true;
        Sides.ItemsSource = Result.ItemsSource = _rows;
        _showing = false;
        Select(_rows.Count == 0 ? -1 : Math.Min(_rows.FirstRow(_part), _rows.Count - 1));
        ScrollTo(_top);
        Update();
        if (focused) FocusRow();
    }

    // The keyboard goes on from the chosen row.
    private void FocusRow()
    {
        UpdateLayout();
        var list = Sides.IsEffectivelyVisible && !Result.IsKeyboardFocusWithin ? Sides : Result;
        if (list.ContainerFromIndex(list.SelectedIndex) is { } row) row.Focus();
    }

    private void Select(int row)
    {
        _showing = true;
        Sides.SelectedIndex = Result.SelectedIndex = row;
        _showing = false;
    }

    private void RowChosen(object? sender, SelectionChangedEventArgs e)
    {
        if (_showing || _rows == null || (sender as ListBox)?.SelectedItem is not ResolveRow row) return;
        Select(row.Index);
        _part = row.Part;
        Update();
    }

    private static ScrollViewer? Scroller(ListBox list) => list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    // The rows are the same in both lists, so the same offset is the same place.
    private void Follow(ListBox moved)
    {
        if (_rows == null || !moved.IsEffectivelyVisible || Scroller(moved) is not { } scroller) return;
        var most = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
        // Said by a list that was moved here, or that ends sooner than the other.
        if (Math.Abs(scroller.Offset.Y - Math.Min(_top, most)) < 0.5) return;
        _top = scroller.Offset.Y;
        if (Scroller(moved == Sides ? Result : Sides) is { } other) other.Offset = other.Offset.WithY(_top);
    }

    private void ScrollTo(double top)
    {
        UpdateLayout();
        _top = top;
        foreach (var list in new[] { Sides, Result })
            if (Scroller(list) is { } scroller) scroller.Offset = scroller.Offset.WithY(top);
    }

    internal void Jump(int step, int? from = null)
    {
        if (_draft == null || _rows == null || Editing || _draft.NextOpen(from ?? _part, step) is not { } part) return;
        var focused = Sides.IsKeyboardFocusWithin || Result.IsKeyboardFocusWithin;
        _part = part;
        var row = _rows.FirstRow(part);
        Select(row);
        // With a few lines above, to see where it is.
        ScrollTo(Math.Max(0, row - 2) * LineHeight);
        Update();
        if (focused) FocusRow();
    }

    private void Choose(LineChoice choice)
    {
        if (_draft == null || Editing || _part >= _draft.Parts.Count) return;
        _draft.Choose(_part, choice);
        List();
    }

    private void Update()
    {
        var part = _draft != null && _part < _draft.Parts.Count ? _draft.Parts[_part] : null;
        var conflict = part?.Part.Conflict == true;
        var pressed = Actions.IsKeyboardFocusWithin;
        TakeMine.IsEnabled = TakeTheirs.IsEnabled = TakeBoth.IsEnabled = conflict && !Editing;
        Undo.IsEnabled = part != null && part.Choice != LineChoice.None && !Editing;
        Edit.IsEnabled = part != null && !Editing;
        Edit.Content = conflict || part == null ? "Edit" : "Edit lines here";
        ToolTip.SetTip(Edit, conflict ? "Type the text for this conflict" : "Change merged lines around the chosen one");
        Previous.IsEnabled = Next.IsEnabled = _draft?.Left > 0 && !Editing;
        Panes.IsEnabled = !Editing;
        Save.IsEnabled = _ready && !_over && !Editing && _draft?.Changed == true;
        EditArea.IsVisible = Editing;
        Result.IsVisible = !Editing;
        ResultTitle.Text = Editing ? "Result: editing" : "Result";
        if (_draft == null) return;
        var (left, all) = (_draft.Left, _draft.Conflicts);
        var count = left == 0 ? $"{(all == 1 ? "The conflict is" : $"All {all:N0} conflicts are")} decided. Save, then mark the file resolved."
            : $"{left:N0} of {(all == 1 ? "1 conflict" : $"{all:N0} conflicts")} left";
        // A button that has nothing left to do gives up the focus, which would leave the keyboard nowhere.
        if (pressed && !Actions.IsKeyboardFocusWithin || new[] { Next, Previous, Undo }.Any(button => button.IsFocused && !button.IsEnabled))
        {
            if (Save.IsEnabled && left == 0) Save.Focus();
            else FocusRow();
        }
        LeftText.Text = Editing ? "Use or cancel the edit to go on." : count;
    }

    private void StartEditing()
    {
        if (_draft == null || _rows == null || Editing) return;
        Problem.Text = _over ? Problem.Text : null;
        if (!_draft.Parts[_part].Part.Conflict && Result.SelectedItem is ResolveRow row && row.Part == _part)
            _part = _draft.Isolate(_part, row.Line - Around, 2 * Around + 1);
        if (_draft.CannotEdit(_part) is { } reason)
        {
            Problem.Text = reason + " Take a version, or cancel and use Open in editor.";
            List();
            return;
        }
        _before = Editor.Text = _draft.EditText(_part);
        _editing = _part;
        List();
        AutomationProperties.SetName(Editor, _rows.Conflict(_part) is > 0 and var number ? $"Text for conflict {number}" : "Text of the merged lines");
        Fit();
        Editor.CaretIndex = 0;
        Editor.Focus();
    }

    private void StopEditing()
    {
        _editing = null;
        Editor.Text = "";
        Fit();
        List();
        Edit.Focus();
    }

    private void UseTextClicked(object? sender, RoutedEventArgs e)
    {
        if (_editing is not { } part || _draft == null) return;
        // Leaving merged lines as they were is no change.
        if (Editor.Text != _before || _draft.Parts[part].Open) _draft.Edit(part, Editor.Text ?? "");
        StopEditing();
    }

    // Two panes side by side, or one at a time where they would be squeezed. The same goes for the result below.
    private void Fit()
    {
        var wide = Bounds.Width >= 640;
        var tall = Bounds.Height >= 470;
        SidesPane.IsVisible = wide;
        MinePane.IsVisible = TheirsPane.IsVisible = !wide;
        ResultPane.IsVisible = !tall;
        var shown = Panes.SelectedItem as ListBoxItem;
        if (shown is not { IsVisible: true })
            Panes.SelectedItem = shown == SidesPane || shown == ResultPane && !wide ? MinePane : SidesPane;
        Arrange();
    }

    private void PaneChosen(object? sender, SelectionChangedEventArgs e) => Arrange();

    private void Arrange()
    {
        if (Panes.SelectedItem is not ListBoxItem shown) return;
        var tall = !ResultPane.IsVisible;
        // An edit needs the result, whichever pane was chosen.
        var result = shown == ResultPane || !tall && Editing;
        SidesArea.IsVisible = !result;
        ResultArea.IsVisible = tall || result;
        Body.RowDefinitions[0].Height = result ? new(0) : new(1, GridUnitType.Star);
        Body.RowDefinitions[1].Height = tall || result ? new(1, GridUnitType.Star) : new(0);
        foreach (var (name, on) in new[] { ("yours", shown == MinePane), ("theirs", shown == TheirsPane), ("base", shown == BasePane) })
            Sides.Classes.Set(name, on);
        MineTitle.IsVisible = shown == SidesPane || shown == MinePane;
        TheirsTitle.IsVisible = shown == SidesPane || shown == TheirsPane;
        BaseTitle.IsVisible = shown == BasePane;
        // In a short window an edit gets the room of what it does not need.
        Panes.IsVisible = _draft != null && (tall || !Editing);
        FitSideways();
        if (_rows != null) ScrollTo(_top);
    }

    private void FitSideways()
    {
        // Every character of the code font is 0.6 of its size wide. The numbers and signs take the rest.
        var pane = Bounds.Width / (Panes.SelectedItem == SidesPane ? 2 : 1) - 80;
        Sideways.Maximum = Math.Max(0, _longest * CodeSize * 0.6 - pane + 24);
        Sideways.ViewportSize = Sideways.LargeChange = Math.Max(1, pane);
        Sideways.IsVisible = Sideways.Maximum > 0 && (SidesArea.IsVisible || !Editing);
    }

    private void PreviousClicked(object? sender, RoutedEventArgs e) => Jump(-1);
    private void NextClicked(object? sender, RoutedEventArgs e) => Jump(1);
    private void MineClicked(object? sender, RoutedEventArgs e) => Choose(LineChoice.Mine);
    private void TheirsClicked(object? sender, RoutedEventArgs e) => Choose(LineChoice.Theirs);
    private void MineFirstClicked(object? sender, RoutedEventArgs e) => Choose(LineChoice.MineFirst);
    private void TheirsFirstClicked(object? sender, RoutedEventArgs e) => Choose(LineChoice.TheirsFirst);
    private void UndoClicked(object? sender, RoutedEventArgs e) => Choose(LineChoice.None);
    private void EditClicked(object? sender, RoutedEventArgs e) => StartEditing();
    private void DropTextClicked(object? sender, RoutedEventArgs e) => StopEditing();
    private void SaveClicked(object? sender, RoutedEventArgs e) => SaveRequested?.Invoke();
    private void CancelClicked(object? sender, RoutedEventArgs e) => CancelRequested?.Invoke();
}
