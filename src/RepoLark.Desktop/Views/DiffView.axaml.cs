using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// One line as the diff shows it, with the sign in its own column.
internal record DiffRow(DiffLine Line, int TabWidth = 4, bool ShowSpaces = false)
{
    // Lines of a hunk card carry its border.
    public bool InCard { get; init; }
    public bool EndsCard { get; init; }
    public bool Staged { get; init; }

    // File headers, hunk headers and Git's own notes have no line numbers and no sign.
    public bool IsCode => Line.OldNumber != null || Line.NewNumber != null;
    public string Sign => Line.Added ? "+" : Line.Removed ? "−" : "";
    public string Code => IsCode ? Draw(Line.Text[1..], TabWidth, ShowSpaces) : Draw(Line.Text, TabWidth, false);

    // Spaces up to the next tab stop, which the text control cannot be told about.
    private static string Draw(string text, int width, bool marks)
    {
        if (!text.Contains('\t') && !(marks && text.Contains(' '))) return text;
        var drawn = new System.Text.StringBuilder();
        foreach (var character in text)
            if (character == '\t')
            {
                var spaces = width - drawn.Length % width;
                if (marks) drawn.Append('→').Append(' ', spaces - 1);
                else drawn.Append(' ', spaces);
            }
            else drawn.Append(marks && character == ' ' ? '·' : character);
        return drawn.ToString();
    }

    // Read aloud for the row. A record would otherwise print its properties, also in the derived type.
    public sealed override string ToString() => Line.Added ? $"Added, line {Line.NewNumber}: {Code}"
        : Line.Removed ? $"Removed, line {Line.OldNumber}: {Code}"
        : IsCode ? $"Line {Line.NewNumber}: {Code}"
        : Code;
}

// The "@@" line that starts a hunk card, with the button that moves the hunk into or out of the index.
internal sealed record HunkRow(DiffLine Line, DiffHunk Hunk) : DiffRow(Line)
{
    public string Action => Staged ? "Staged. Unstage" : "Stage hunk";
    public string ActionName => $"{(Staged ? "Unstage" : "Stage")} hunk {Line.Text}";
    public string DiscardName => $"Discard hunk {Line.Text}";
    // Why the button is off, or null when it is on.
    public string? Blocked { get; init; }
    public bool CanApply => Blocked == null;
}

internal sealed record ParsedDiff(IReadOnlyList<DiffRow> Lines, int Added, int Removed)
{
    // The diffs a working file's rows came from, which a discard checks again.
    public DiffShown? Shown { get; init; }
    // The same lines as the split view pairs them.
    public IReadOnlyList<DiffPair> Pairs { get; init; } = [];
    // What the pane says when there are no lines.
    public string Empty { get; init; } = "No text changes to show.";

    public static ParsedDiff Parse(string patch, CancellationToken token) =>
        From(DiffLine.Parse(patch, token).Select(line => new DiffRow(line)).ToArray(), token);

    // The working diff of one file: a card for each staged and each unstaged hunk, in the order of the file.
    // A side that can only be moved whole is listed as Git wrote it.
    public static ParsedDiff Working(string? staged, string? unstaged, bool ignoreSpacing, CancellationToken token)
    {
        var plain = new List<DiffRow>();
        var cards = new List<(int At, List<DiffRow> Rows)>();
        foreach (var (patch, isStaged) in new[] { (staged, true), (unstaged, false) })
        {
            if (string.IsNullOrEmpty(patch)) continue;
            var hunks = PatchBuilder.Hunks(patch);
            var lines = DiffLine.Parse(patch, token);
            if (hunks.Count == 0)
            {
                // A diff that ignores spacing still names a file in which nothing else changed.
                if (ignoreSpacing && !lines.Any(line => line.IsHunkHeader || line.Text.StartsWith("Binary ", StringComparison.Ordinal)
                        || line.Text.StartsWith("rename ", StringComparison.Ordinal)
                        || line.Text.StartsWith("old mode ", StringComparison.Ordinal)))
                    continue;
                plain.AddRange(lines.Select(line => new DiffRow(line)));
                continue;
            }
            plain.AddRange(lines.Where(line => line.Text.StartsWith("old mode ", StringComparison.Ordinal)
                || line.Text.StartsWith("new mode ", StringComparison.Ordinal)).Select(line => new DiffRow(line)));
            foreach (var hunk in hunks)
            {
                var body = DiffLine.Parse(hunk.Text, token);
                var rows = new List<DiffRow>
                {
                    new HunkRow(body[0], hunk)
                    {
                        InCard = true, Staged = isStaged,
                        Blocked = ignoreSpacing ? "Show changes that only affect spacing to stage or unstage a hunk" : null
                    }
                };
                rows.AddRange(body.Skip(1).Select(line => new DiffRow(line) { InCard = true, Staged = isStaged }));
                rows[^1] = rows[^1] with { EndsCard = true };
                // Both sides are placed by the line numbers of the index, which they share.
                var at = body.Select(line => isStaged ? line.NewNumber : line.OldNumber).FirstOrDefault(n => n != null) ?? 0;
                cards.Add((at, rows));
            }
        }
        var all = plain.Concat(cards.OrderBy(card => card.At).SelectMany(card => card.Rows)).ToArray();
        return From(all, token) with
        {
            Shown = new(staged, unstaged, ignoreSpacing),
            Empty = ignoreSpacing ? "No changes other than spacing." : "No text changes to show."
        };
    }

    private static ParsedDiff From(IReadOnlyList<DiffRow> rows, CancellationToken token)
    {
        int additions = 0, deletions = 0;
        foreach (var row in rows)
        {
            if (row.Line.Added) additions++;
            else if (row.Line.Removed) deletions++;
        }
        return new(rows, additions, deletions)
        {
            Pairs = DiffPair.From(rows.Select(row => row.Line).ToArray(), token)
        };
    }
}

public partial class DiffView : UserControl
{
    public static readonly StyledProperty<int> TabWidthProperty =
        AvaloniaProperty.Register<DiffView, int>(nameof(TabWidth), 4);
    public static readonly StyledProperty<bool> WrapProperty =
        AvaloniaProperty.Register<DiffView, bool>(nameof(Wrap), true);
    public static readonly StyledProperty<bool> ShowSpacesProperty =
        AvaloniaProperty.Register<DiffView, bool>(nameof(ShowSpaces));

    private int[] _hunks = [];
    private IReadOnlyList<DiffRow> _rows = [];

    public DiffView()
    {
        InitializeComponent();
        Clear();
        ShowWrap();
        SizeChanged += (_, _) => ArrangeHeader();
        DiffLines.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is not Button { DataContext: HunkRow row } button) return;
            if (button.Classes.Contains("discard")) HunkDiscardRequested?.Invoke(row);
            else HunkRequested?.Invoke(row);
        });
    }

    // Shows a button that raises CloseRequested. Leave it unset when the diff has nothing to return to.
    public string? CloseText
    {
        get => CloseButton.IsVisible ? (string?)CloseButton.Content : null;
        set
        {
            CloseButton.Content = value;
            CloseButton.IsVisible = value != null;
        }
    }

    public event EventHandler? CloseRequested;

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
        if (change.Property != TabWidthProperty && change.Property != ShowSpacesProperty || _rows.Count == 0) return;
        var selected = DiffLines.SelectedIndex;
        ListRows();
        DiffLines.SelectedIndex = selected;
    }

    private void ShowWrap()
    {
        WrapLines.IsChecked = Wrap;
        DiffLines.Classes.Set("wrap", Wrap);
        ScrollViewer.SetHorizontalScrollBarVisibility(DiffLines, Wrap || _split ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
        ResetSides();
    }

    private void ToggleWrap(object? sender, RoutedEventArgs e) => WrapToggled?.Invoke(WrapLines.IsChecked == true);

    private void ListRows() =>
        DiffLines.ItemsSource = Arrange(_rows.Select(row => row with { TabWidth = TabWidth, ShowSpaces = ShowSpaces }).ToArray());

    // A hunk's button was pressed.
    internal event Action<HunkRow>? HunkRequested;

    internal event Action<HunkRow>? HunkDiscardRequested;

    internal event Action? DiscardRequested;

    // What the working diff on screen was read from. Null for a commit, or while there is none.
    internal DiffShown? Shown { get; private set; }

    // Whether the file's Discard button takes a click now.
    internal bool CanDiscard
    {
        set => DiscardButton.IsEnabled = value;
    }

    internal event Action? DiscardUnstagedRequested;

    // Shown only for a file with both staged and unstaged changes. Null when it is not one.
    internal bool? CanDiscardUnstaged
    {
        set => (DiscardUnstagedButton.IsVisible, DiscardUnstagedButton.IsEnabled) = (value != null, value == true);
    }

    internal event Action<bool>? WrapToggled;

    // Whether the hunk buttons take a click now.
    internal bool HunksEnabled
    {
        set => DiffLines.Classes.Set("readonly", !value);
    }

    // Takes the buttons away, for a diff that cannot be changed from here at all.
    internal bool HunksLocked
    {
        set => DiffLines.Classes.Set("locked", value);
    }

    // How far down the reader is.
    internal Vector Offset
    {
        get => (Scroller?.Offset ?? default) + new Vector(SideOffset, 0);
        set
        {
            UpdateLayout();
            if (Scroller is { } scroller) scroller.Offset = value;
            SideOffset = value.X;
        }
    }

    private ScrollViewer? Scroller => DiffLines.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    internal bool HasContent { get; private set; }

    // Only the working diff has a file to discard.
    internal void Begin(string path, bool working = false)
    {
        Clear();
        DiscardButton.IsVisible = working;
        CanDiscardUnstaged = null;
        DiffPath.Text = path;
        ToolTip.SetTip(DiffPath, path);
    }

    internal void Show(ParsedDiff diff)
    {
        AddedCount.Text = $"+{diff.Added}";
        RemovedCount.Text = $"−{diff.Removed}";
        _rows = diff.Lines;
        _pairs = diff.Pairs;
        Shown = diff.Shown;
        ListRows();
        Notice.IsVisible = diff.Lines.Count == 0;
        Notice.Text = diff.Empty;
        HasContent = true;
        UpdateHunks();
        DiffLines.ScrollIntoView(0);
    }

    internal void ShowNotice(string text)
    {
        Clear(keepPath: true);
        Notice.Text = text;
        Notice.IsVisible = true;
        HasContent = true;
    }

    internal void Clear(bool keepPath = false)
    {
        _hunks = [];
        _rows = [];
        _pairs = [];
        Sideways.IsVisible = false;
        Shown = null;
        HasContent = false;
        DiffLines.ItemsSource = null;
        Notice.IsVisible = false;
        HunkNavigation.IsVisible = false;
        ClearContent();
        if (!keepPath)
        {
            DiffPath.Text = null;
            ToolTip.SetTip(DiffPath, null);
        }
    }

    private void ArrangeHeader()
    {
        var narrow = Bounds.Width < 640;
        Grid.SetRow(Tools, narrow ? 1 : 0);
        Grid.SetColumn(Tools, narrow ? 0 : 2);
        Grid.SetColumnSpan(Tools, narrow ? 3 : 1);
        Tools.Margin = new Thickness(0, 0, 0, narrow ? 10 : 0);
        DiffPath.Margin = narrow ? new Thickness(0, 10, 0, 8) : new Thickness(0, 16, 12, 16);
        // Scrolls only where larger text would leave the diff no room in a small window.
        HeaderScroller.MaxHeight = Math.Max(96, Bounds.Height - 96);
    }

    // The selected line belongs to the last hunk starting at or before it.
    private int CurrentHunk()
    {
        var index = Array.BinarySearch(_hunks, DiffLines.SelectedIndex);
        return index >= 0 ? index : ~index - 1;
    }

    private void SelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateHunks();

    private void UpdateHunks()
    {
        HunkNavigation.IsVisible = _hunks.Length > 0 && !ShowsContent;
        var current = CurrentHunk();
        PreviousHunk.IsEnabled = current > 0;
        NextHunk.IsEnabled = current + 1 < _hunks.Length;
        HunkPosition.Text = current >= 0 ? $"Hunk {current + 1} of {_hunks.Length}"
            : _hunks.Length == 1 ? "1 hunk" : $"{_hunks.Length} hunks";
    }

    private void JumpToHunk(object? sender, RoutedEventArgs e)
    {
        var target = CurrentHunk() + (sender == NextHunk ? 1 : -1);
        if (target < 0 || target >= _hunks.Length) return;
        var row = _hunks[target];
        DiffLines.SelectedIndex = row;
        DiffLines.ScrollIntoView(Math.Min(row + 4, DiffLines.ItemCount - 1));
        DiffLines.ScrollIntoView(row);
    }

    private void Discard(object? sender, RoutedEventArgs e) => DiscardRequested?.Invoke();

    private void DiscardUnstaged(object? sender, RoutedEventArgs e) => DiscardUnstagedRequested?.Invoke();

    private void Close(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
