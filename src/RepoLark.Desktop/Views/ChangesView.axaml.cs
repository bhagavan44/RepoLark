using Avalonia.Threading;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using RepoLark.Core;

namespace RepoLark.Desktop;

public partial class ChangesView : UserControl
{
    private ChangeEntry? _open;

    public ChangesView()
    {
        InitializeComponent();
        ChangePanel.DataContext = Model;
        SizeChanged += (_, _) => FitPane();
        CommitProblem.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && CommitProblem.IsVisible)
                Dispatcher.UIThread.Post(() => CommitProblem.BringIntoView(), DispatcherPriority.Background);
        };
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Model.Rows)) FileList.Show(Model.Rows);
            else if (e.PropertyName == nameof(Model.AsTree)) TreeChanged?.Invoke(Model.AsTree);
            else if (e.PropertyName == nameof(Model.Busy) || e.PropertyName == nameof(Model.CanWrite)) UpdateHunkButtons();
        };
        FileList.Show(Model.Rows);
        FileList.FileOpened += entry => FileSelected?.Invoke(entry);
        FileList.FileClosed += CloseDiff;
        FileList.CheckRequested += Toggle;
        FileList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is not CheckBox { DataContext: ChangeEntry entry } box) return;
            // The box shows the index, which has not changed yet.
            box.SetCurrentValue(CheckBox.IsCheckedProperty, entry.Checked);
            Toggle(entry);
        });
        WorkingDiff.HunkRequested += row =>
        {
            if (_open != null) HunkRequested?.Invoke(_open.File, row.Hunk, row.Staged);
        };
        WorkingDiff.HunkDiscardRequested += row =>
        {
            if (_open != null) DiscardRequested?.Invoke(_open.File, row.Hunk, row.Staged);
        };
        WorkingDiff.DiscardRequested += () =>
        {
            if (_open != null) DiscardRequested?.Invoke(_open.File, null, false);
        };
        WorkingDiff.DiscardUnstagedRequested += () =>
        {
            if (_open != null) DiscardUnstagedRequested?.Invoke(_open.File);
        };
        var command = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        Model.CommitShortcut = command == KeyModifiers.Meta ? "⌘Enter" : "Ctrl+Enter";
        // Tunnel, so the description does not take the key as a new line.
        CommitFields.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != command) return;
            e.Handled = true;
            if (Model.CanCommit) CommitRequested?.Invoke(false);
        }, RoutingStrategies.Tunnel);
    }

    private void Toggle(ChangeEntry entry) => StageRequested?.Invoke([entry.File], entry.Checked == true);

    private void CheckAllClicked(object? sender, RoutedEventArgs e)
    {
        var unstage = Model.AllWouldUnstage;
        CheckAll.SetCurrentValue(CheckBox.IsCheckedProperty, Model.AllChecked);
        StageRequested?.Invoke(unstage ? Model.Unstageable : Model.Stageable, unstage);
    }

    private void CommitClicked(object? sender, RoutedEventArgs e) => CommitRequested?.Invoke(false);

    private void CommitAndPushClicked(object? sender, RoutedEventArgs e) => CommitRequested?.Invoke(true);

    // Whether to start amending the latest commit, or to stop.
    internal event Action<bool>? AmendRequested;

    private void AmendClicked(object? sender, RoutedEventArgs e)
    {
        // The box shows whether the message boxes are those of an amend, which takes a read first.
        Amend.SetCurrentValue(CheckBox.IsCheckedProperty, Model.Amending);
        AmendRequested?.Invoke(!Model.Amending);
    }

    private string? _protected;

    internal Func<string> SuggestBranch { get; set; } = () => "";

    internal event Action<string>? NewBranchRequested;

    // The notice for changes on a protected branch. Null takes it away. Current is the branch checked out.
    internal void ShowProtected(string? branch, string? current)
    {
        if (branch != _protected) CloseNewBranch();
        StayText.Text = $"Stay on {current}";
        AutomationProperties.SetName(CancelBranch, StayText.Text);
        _protected = branch;
        ProtectedNotice.IsVisible = branch != null;
        ShowProtectedText();
    }

    private void ShowProtectedText()
    {
        if (_protected == null) return;
        const string why = "You can commit here, but the remote will refuse the push.";
        // A short window has room for the first sentence only.
        var brief = ChangePanel.Classes.Contains("short");
        ProtectedText.Inlines!.Clear();
        ProtectedText.Inlines.Add(new Run($"{_protected} is protected.") { FontWeight = FontWeight.SemiBold });
        if (!brief) ProtectedText.Inlines.Add(new Run(" " + why));
        ToolTip.SetTip(ProtectedText, brief ? why : null);
    }

    private void MoveClicked(object? sender, RoutedEventArgs e)
    {
        MoveChanges.IsVisible = false;
        NewBranchForm.IsVisible = true;
        ProtectedNotice.Classes.Set("naming", true);
        NewBranchName.Text = SuggestBranch();
        NewBranchName.Focus(NavigationMethod.Tab);
        NewBranchName.SelectAll();
    }

    private void CreateClicked(object? sender, RoutedEventArgs e) => CreateNewBranch();

    private void CreateNewBranch()
    {
        if (NewBranchName.Text?.Trim() is { Length: > 0 } name) NewBranchRequested?.Invoke(name);
    }

    private void CancelBranchClicked(object? sender, RoutedEventArgs e)
    {
        CloseNewBranch();
        MoveChanges.Focus(NavigationMethod.Tab);
    }

    private void NewBranchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None) CreateNewBranch();
        else if (e.Key == Key.Escape) CancelBranchClicked(sender, e);
        else return;
        e.Handled = true;
    }

    private void CloseNewBranch()
    {
        NewBranchForm.IsVisible = false;
        MoveChanges.IsVisible = true;
        ProtectedNotice.Classes.Set("naming", false);
    }

    private void UpdateHunkButtons()
    {
        // While conflicts are open, only the panel beside the diff changes anything.
        var ready = Model.CanWrite && !Model.Busy && Conflicts.State == null;
        WorkingDiff.HunksEnabled = ready;
        WorkingDiff.HunksLocked = Conflicts.State != null;
        // A conflict is resolved first, and another repository's folder is not this one's to delete.
        WorkingDiff.CanDiscard = ready && _open is { File: { Conflict: false } file }
            && !(file.Untracked && file.Path.EndsWith('/'));
        WorkingDiff.CanDiscardUnstaged = _open is { File: { Conflict: false, Staged: true, Unstaged: true } } ? ready : null;
    }

    // Puts the conflict panel where the file list and commit box are, or takes it away.
    internal void ShowConflicts(ConflictState? state, Func<string, bool> exists)
    {
        var shown = state != null;
        ChangePanel.IsVisible = !shown;
        Conflicts.IsVisible = shown;
        Conflicts.Show(state, exists);
        UpdateHunkButtons();
    }

    // Shows the diff pane for a file.
    internal void BeginDiff(ChangeEntry entry)
    {
        WorkingDiff.Begin(entry.File.DisplayPath, working: true);
        _open = entry;
        UpdateHunkButtons();
        ShowDiff(true);
    }

    // The row of a file in the list as it is now. A filter can leave it out.
    internal ChangeEntry? Find(FileChange file) => Model.Files.FirstOrDefault(e => e.File.Path == file.Path);

    internal void Select(ChangeEntry entry)
    {
        if (Model.Rows.Find(entry.File) is { } row) FileList.SelectedItem = row;
    }

    private void FitPane()
    {
        // Leaves room to read a diff beside the lists, and for the lists above the commit box in a short window.
        Panes.ColumnDefinitions[0].MaxWidth = Math.Clamp(Bounds.Width - 300, 320, 560);
        ChangePanel.Classes.Set("short", Bounds.Height < 400);
        AmendDescription.Height = CommitDescription.Height = Bounds.Height < 440 ? 34 : Bounds.Height < 520 ? 52 : 76;
        CommitScroller.MaxHeight = Math.Max(140, Bounds.Height - 90); // Below the filter and the count of staged files.
        CommitProblem.DetailHeight = Bounds.Height < 520 ? 34 : 102;
        ShowProtectedText();
    }

    internal WorkingChangesViewModel Model { get; } = new();

    // The file whose diff is on screen.
    internal ChangeEntry? Open => _open;

    internal event Action<ChangeEntry>? FileSelected;

    internal event Action<bool>? TreeChanged;

    // The files to move, and whether they leave the index.
    internal event Action<IReadOnlyList<FileChange>, bool>? StageRequested;

    // The file, the hunk, and whether it leaves the index.
    internal event Action<FileChange, DiffHunk, bool>? HunkRequested;

    // The file to discard. With a hunk, only that, and whether it is a staged one.
    internal event Action<FileChange, DiffHunk?, bool>? DiscardRequested;

    // The file to put back to what is staged.
    internal event Action<FileChange>? DiscardUnstagedRequested;

    // Whether to push after committing.
    internal event Action<bool>? CommitRequested;

    internal bool IsSelected(ChangeEntry entry) => FileList.Open == entry.File;

    internal void ClearSelection()
    {
        FileList.Forget();
        CloseDiff();
    }

    internal void ShowDiff(bool visible)
    {
        WorkingDiff.IsVisible = visible && !Resolver.IsVisible;
        WorkingEmpty.IsVisible = !visible && !Resolver.IsVisible;
    }

    // Puts the conflict editor where the diff is. The diff is kept up to date behind it.
    internal void ShowResolver(bool visible)
    {
        Resolver.IsVisible = visible;
        Conflicts.Locked = visible;
        ShowDiff(_open != null);
    }

    internal void CloseDiff()
    {
        _open = null;
        UpdateHunkButtons();
        WorkingDiff.Clear();
        ShowDiff(false);
    }
}
