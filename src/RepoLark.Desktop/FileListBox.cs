using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop;

// A list of changed files. Its folder lines open and close, and the open file survives rows coming and going.
public sealed class FileListBox : ListBox
{
    private bool _changing;

    public FileListBox()
    {
        SelectionChanged += (_, _) => Select();
        // Tunnel, so a click on a folder does not move the selection away from the open file.
        AddHandler(PointerPressedEvent, Press, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, Type, RoutingStrategies.Tunnel);
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    // The file under review. It stays while its folder is closed.
    internal FileChange? Open { get; private set; }

    internal event Action<ChangeEntry>? FileOpened;
    internal event Action? FileClosed;
    // Space was pressed on a file of the working list, which checks or unchecks it.
    internal event Action<ChangeEntry>? CheckRequested;

    internal void Show(FileRows rows)
    {
        _changing = true;
        ItemsSource = rows;
        SelectedItem = Open == null ? null : rows.Find(Open);
        _changing = false;
        if (Open != null && !rows.Lists(Open)) Close();
    }

    // Drops the selection without raising FileClosed.
    internal void Forget()
    {
        _changing = true;
        Open = null;
        SelectedIndex = -1;
        _changing = false;
    }

    private void Close()
    {
        if (Open == null) return;
        Open = null;
        FileClosed?.Invoke();
    }

    private void Select()
    {
        if (_changing) return;
        if (SelectedItem is ChangeEntry entry)
        {
            Open = entry.File;
            FileOpened?.Invoke(entry);
        }
        else if (SelectedItem == null) Close();
    }

    private void Toggle(FolderRow folder)
    {
        if (ItemsSource is not FileRows rows) return;
        _changing = true;
        rows.Toggle(folder);
        // Opening a folder can bring the open file back into view.
        if (SelectedItem == null && Open != null) SelectedItem = rows.Find(Open);
        _changing = false;
    }

    private static ListBoxItem? RowOf(object? source) => (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);

    private void Press(object? sender, PointerPressedEventArgs e)
    {
        if (RowOf(e.Source) is not { DataContext: FolderRow folder } row || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
            return;
        row.Focus();
        Toggle(folder);
        e.Handled = true;
    }

    private void Type(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Space && e.Source is ListBoxItem { DataContext: ChangeEntry { Working: true, CanCheck: true } entry })
        {
            CheckRequested?.Invoke(entry);
            e.Handled = true;
        }
        if (RowOf(e.Source) is not { DataContext: FolderRow folder }) return;
        if (e.Key is Key.Enter or Key.Space || e.Key == (folder.IsExpanded ? Key.Left : Key.Right)) Toggle(folder);
        else if (e.Key is not (Key.Left or Key.Right)) return;
        e.Handled = true;
    }
}
