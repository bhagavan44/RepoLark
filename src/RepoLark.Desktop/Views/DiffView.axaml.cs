using Avalonia.Controls;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

internal sealed record ParsedDiff(IReadOnlyList<DiffLine> Lines, int[] Hunks, int Added, int Removed)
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
        return new(parsed, headers.ToArray(), additions, deletions);
    }
}

public partial class DiffView : UserControl
{
    private int[] _hunks = [];

    public DiffView()
    {
        InitializeComponent();
        Clear();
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

    internal bool HasContent { get; private set; }

    internal void Begin(string path)
    {
        Clear();
        DiffPath.Text = path;
        ToolTip.SetTip(DiffPath, path);
    }

    internal void Show(ParsedDiff diff)
    {
        _hunks = diff.Hunks;
        AddedCount.Text = $"+{diff.Added}";
        RemovedCount.Text = $"−{diff.Removed}";
        DiffLines.ItemsSource = diff.Lines;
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

    private void Close(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
