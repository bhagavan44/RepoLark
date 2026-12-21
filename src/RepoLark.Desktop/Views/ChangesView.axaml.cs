using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

public partial class ChangesView : UserControl
{
    private GridLength _fitted = new(56);
    private ChangeEntry? _open;

    public ChangesView()
    {
        InitializeComponent();
        ChangePanel.DataContext = Model;
        SizeChanged += (_, _) => FitPane();
        Lists.SizeChanged += (_, _) => FitLists();
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Model.StagedRows)) ShowRows(Staged, Model.StagedRows);
            else if (e.PropertyName == nameof(Model.UnstagedRows)) ShowRows(Unstaged, Model.UnstagedRows);
            else if (e.PropertyName == nameof(Model.AsTree)) TreeChanged?.Invoke(Model.AsTree);
        };
        ShowRows(Staged, Model.StagedRows);
        ShowRows(Unstaged, Model.UnstagedRows);
        Wire(Staged, Unstaged);
        Wire(Unstaged, Staged);
        WorkingDiff.StageRequested += () =>
        {
            if (_open != null) StageRequested?.Invoke([_open.File], _open.Staged);
        };
        var command = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        Model.CommitShortcut = command == KeyModifiers.Meta ? "⌘Enter" : "Ctrl+Enter";
        // Tunnel, so the description does not take the key as a new line.
        CommitFields.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != command) return;
            e.Handled = true;
            if (Model.CanCommit) CommitRequested?.Invoke();
        }, RoutingStrategies.Tunnel);
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Model.Busy) || e.PropertyName == nameof(Model.CanWrite)) UpdateStageButton();
        };
    }

    private void StageListed(object? sender, RoutedEventArgs e) => StageRequested?.Invoke(Model.Stageable, false);

    private void UnstageListed(object? sender, RoutedEventArgs e) => StageRequested?.Invoke(Model.Unstageable, true);

    private void CommitClicked(object? sender, RoutedEventArgs e) => CommitRequested?.Invoke();

    private void UpdateStageButton() => WorkingDiff.SetStage(Model.CanWrite && !Model.Busy && _open is { Blocked: null },
        _open?.Blocked);

    // Shows the diff pane for a file, with the button that moves it to the other list.
    internal void BeginDiff(ChangeEntry entry)
    {
        WorkingDiff.Begin(entry.File.DisplayPath, entry.Staged);
        _open = entry;
        UpdateStageButton();
        ShowDiff(true);
    }

    // Opens a file in the list it moved to. A closed folder or a filter can leave it out.
    internal ChangeEntry? Find(FileChange file, bool staged) =>
        (staged ? Model.Staged : Model.Unstaged).FirstOrDefault(e => e.File.Path == file.Path);

    internal void Select(ChangeEntry entry)
    {
        var list = entry.Staged ? Staged : Unstaged;
        var rows = entry.Staged ? Model.StagedRows : Model.UnstagedRows;
        if (rows.Find(entry.File) is { } row) list.SelectedItem = row;
    }

    // A file edited after staging appears in both lists. Only one side is open at a time.
    private void Wire(FileListBox list, FileListBox other)
    {
        list.FileOpened += entry =>
        {
            other.Forget();
            FileSelected?.Invoke(entry);
        };
        list.FileClosed += () =>
        {
            if (other.Open == null) CloseDiff();
        };
    }

    // Opening or closing a folder changes how many rows the list has to fit.
    private void ShowRows(FileListBox list, FileRows rows)
    {
        rows.CollectionChanged += (_, _) => FitLists();
        list.Show(rows);
        FitLists();
    }

    private void FitPane()
    {
        // Leaves room to read a diff beside the lists, and for the lists above the commit box in a short window.
        Panes.ColumnDefinitions[0].MaxWidth = Math.Clamp(Bounds.Width - 300, 320, 560);
        ChangePanel.Classes.Set("short", Bounds.Height < 400);
        CommitDescription.Height = Bounds.Height < 440 ? 34 : Bounds.Height < 520 ? 52 : 76;
        CommitProblem.DetailHeight = Bounds.Height < 520 ? 34 : 102;
    }

    // Unstaged files follow the staged ones directly. When both lists are long, they share the space.
    private void FitLists()
    {
        const double header = 28, row = 28, splitter = 6;
        var staged = Lists.RowDefinitions[0];
        var available = Lists.Bounds.Height - splitter;
        if (available <= 0) return;
        staged.MaxHeight = Math.Max(staged.MinHeight, available - Lists.RowDefinitions[2].MinHeight);
        if (staged.Height != _fitted) return; // The splitter was moved.
        var unstaged = Math.Min(header + row * Model.UnstagedRows.Count, available / 2);
        staged.Height = _fitted = new(Math.Clamp(header + row * Model.StagedRows.Count, staged.MinHeight,
            Math.Max(staged.MinHeight, available - unstaged)));
    }

    internal WorkingChangesViewModel Model { get; } = new();

    // The file whose diff is on screen.
    internal ChangeEntry? Open => _open;

    internal event Action<ChangeEntry>? FileSelected;

    internal event Action<bool>? TreeChanged;

    // The files to move, and whether they leave the index.
    internal event Action<IReadOnlyList<FileChange>, bool>? StageRequested;

    internal event Action? CommitRequested;

    internal bool IsSelected(ChangeEntry entry) => (entry.Staged ? Staged : Unstaged).Open == entry.File;

    internal void ClearSelection()
    {
        Unstaged.Forget();
        Staged.Forget();
        CloseDiff();
    }

    internal void ShowDiff(bool visible)
    {
        WorkingDiff.IsVisible = visible;
        WorkingEmpty.IsVisible = !visible;
    }

    internal void CloseDiff()
    {
        _open = null;
        UpdateStageButton();
        WorkingDiff.Clear();
        ShowDiff(false);
    }
}
