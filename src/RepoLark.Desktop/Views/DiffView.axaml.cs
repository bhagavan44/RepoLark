using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// One line as the diff shows it, with the sign in its own column.
internal sealed record DiffRow(DiffLine Line, int TabWidth = 4)
{
    // File headers, hunk headers and Git's own notes have no line numbers and no sign.
    public bool IsCode => Line.OldNumber != null || Line.NewNumber != null;
    public string Sign => Line.Added ? "+" : Line.Removed ? "−" : "";
    public string Code => Expand(IsCode ? Line.Text[1..] : Line.Text, TabWidth);

    // Spaces up to the next tab stop, which the text control cannot be told about.
    private static string Expand(string text, int width)
    {
        if (!text.Contains('\t')) return text;
        var expanded = new System.Text.StringBuilder();
        foreach (var character in text)
            if (character == '\t') expanded.Append(' ', width - expanded.Length % width);
            else expanded.Append(character);
        return expanded.ToString();
    }

    // Read aloud for the row.
    public override string ToString() => Line.Added ? $"Added, line {Line.NewNumber}: {Code}"
        : Line.Removed ? $"Removed, line {Line.OldNumber}: {Code}"
        : IsCode ? $"Line {Line.NewNumber}: {Code}"
        : Code;
}

internal sealed record ParsedDiff(IReadOnlyList<DiffRow> Lines, int[] Hunks, int Added, int Removed)
{
    public static ParsedDiff Parse(string patch, CancellationToken token)
    {
        var parsed = DiffLine.Parse(patch, token);
        var headers = new List<int>();
        int additions = 0, deletions = 0;
        foreach (var (index, line) in parsed.Index())
        {
            if (line.IsHunkHeader) headers.Add(index);
            else if (line.Added) additions++;
            else if (line.Removed) deletions++;
        }
        return new(parsed.Select(line => new DiffRow(line)).ToArray(), headers.ToArray(), additions, deletions);
    }
}

public partial class DiffView : UserControl
{
    public static readonly StyledProperty<int> TabWidthProperty =
        AvaloniaProperty.Register<DiffView, int>(nameof(TabWidth), 4);

    private int[] _hunks = [];
    private IReadOnlyList<DiffRow> _rows = [];

    public DiffView()
    {
        InitializeComponent();
        Clear();
        SizeChanged += (_, _) => ArrangeHeader();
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

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TabWidthProperty || _rows.Count == 0) return;
        var selected = DiffLines.SelectedIndex;
        ListRows();
        DiffLines.SelectedIndex = selected;
    }

    private void ListRows() =>
        DiffLines.ItemsSource = _rows.Select(row => row with { TabWidth = TabWidth }).ToArray();

    // Stage or Unstage was pressed for the file on screen.
    internal event Action? StageRequested;

    internal bool HasContent { get; private set; }

    // Leave staged unset for a commit, which has nothing to stage or discard.
    internal void Begin(string path, bool? staged = null)
    {
        Clear();
        WorkingActions.IsVisible = staged != null;
        StageButton.Content = staged == true ? "Unstage" : "Stage";
        SetStage(false, null);
        DiffPath.Text = path;
        ToolTip.SetTip(DiffPath, path);
    }

    internal void SetStage(bool enabled, string? tip)
    {
        StageButton.IsEnabled = enabled;
        ToolTip.SetTip(StageButton, tip);
    }

    internal void Show(ParsedDiff diff)
    {
        _hunks = diff.Hunks;
        AddedCount.Text = $"+{diff.Added}";
        RemovedCount.Text = $"−{diff.Removed}";
        _rows = diff.Lines;
        ListRows();
        Notice.IsVisible = diff.Lines.Count == 0;
        Notice.Text = "No text changes to show.";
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
        HasContent = false;
        DiffLines.ItemsSource = null;
        Notice.IsVisible = false;
        HunkNavigation.IsVisible = false;
        if (!keepPath)
        {
            DiffPath.Text = null;
            ToolTip.SetTip(DiffPath, null);
        }
    }

    private void ArrangeHeader()
    {
        var narrow = Bounds.Width < 520;
        Grid.SetRow(Tools, narrow ? 1 : 0);
        Grid.SetColumn(Tools, narrow ? 0 : 2);
        Grid.SetColumnSpan(Tools, narrow ? 3 : 1);
        Tools.Margin = new Thickness(0, 0, 0, narrow ? 10 : 0);
        DiffPath.Margin = narrow ? new Thickness(0, 10, 0, 8) : new Thickness(0, 16, 12, 16);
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
        HunkNavigation.IsVisible = _hunks.Length > 0;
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

    private void Stage(object? sender, RoutedEventArgs e) => StageRequested?.Invoke();

    private void Close(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
