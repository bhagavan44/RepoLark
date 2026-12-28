using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace RepoLark.Desktop;

// The home tab: every known repository in one table.
public partial class RepositoriesView : UserControl
{
    private CloneViewModel? _clone;

    public RepositoriesView()
    {
        InitializeComponent();
        // Handle arrows before the scroll viewer can recycle the focused row.
        Table.AddHandler(KeyDownEvent, NavigateRows, RoutingStrategies.Tunnel);
        Pages.SelectionChanged += (_, _) =>
        {
            if (Pages.SelectedIndex == 1) PageRequested?.Invoke();
        };
        Scroller.SizeChanged += (_, _) => FitPage();
        foreach (var part in Page.Children)
            if (part != Table && part != Empty)
            {
                part.SizeChanged += (_, _) => FitPage();
                part.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) FitPage(); };
            }
    }

    // The page is as high as the window, and higher only to keep the head of the table and two rows. A set height keeps
    // the rows virtualized inside a scrolling page.
    private void FitPage()
    {
        var others = Page.Children.Where(part => part != Table && part != Empty && part.IsVisible).Sum(part => part.Bounds.Height);
        var least = others + Page.RowSpacing * (Page.RowDefinitions.Count - 1) + 38 + 2 * 54;
        Page.Height = Math.Max(Scroller.Bounds.Height - Page.Margin.Top - Page.Margin.Bottom, least);
    }

    // Asks for the Release flow page.
    internal event Action? PageRequested;

    // Back from the other page: the switch shows this one again.
    internal void ShowPage()
    {
        Pages.SelectedIndex = 0;
        Pages.ContainerFromIndex(0)?.Focus();
    }

    // The progress panel and the Clone panel have view models of their own.
    internal void Attach(RemoteWorkViewModel work, CloneViewModel clone)
    {
        Work.DataContext = work;
        ClonePanel.DataContext = _clone = clone;
        clone.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CloneViewModel.Error)) CloneError.Text = clone.Error;
            else if (e.PropertyName == nameof(CloneViewModel.ErrorDetail)) CloneError.Detail = clone.ErrorDetail;
            else if (e.PropertyName == nameof(CloneViewModel.IsOpen))
            {
                // Nothing behind the panel can be reached with the keyboard while it is open.
                Page.IsEnabled = !clone.IsOpen;
                if (!clone.IsOpen) Clone.Focus();
            }
        };
        Clone.Click += (_, _) => OpenClone();
        FirstClone.Click += (_, _) => OpenClone();
    }

    private GroupViewModel? _groups;

    internal void Attach(GroupViewModel groups)
    {
        GroupPanel.DataContext = _groups = groups;
        groups.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(GroupViewModel.IsOpen)) return;
            Page.IsEnabled = !groups.IsOpen;
            if (!groups.IsOpen) Search.Focus();
        };
        GroupSelected.Click += (_, _) => OpenGroups(((RepositoryListViewModel)DataContext!).Selected);
    }

    private void OpenGroups(IReadOnlyList<RepositoryItem> items)
    {
        if (items.Count == 0) return;
        _groups!.Open(items);
        GroupName.Focus(NavigationMethod.Tab);
    }

    internal void Attach(NewRepositoryViewModel repository)
    {
        NewPanel.DataContext = repository;
        repository.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NewRepositoryViewModel.Error)) NewPanel.Error.Text = repository.Error;
            else if (e.PropertyName == nameof(NewRepositoryViewModel.ErrorDetail)) NewPanel.Error.Detail = repository.ErrorDetail;
            else if (e.PropertyName == nameof(NewRepositoryViewModel.IsOpen))
            {
                // Nothing behind the panel can be reached with the keyboard while it is open.
                (NewPanel.IsVisible, Page.IsEnabled) = (repository.IsOpen, !repository.IsOpen);
                if (!repository.IsOpen) New.Focus();
            }
        };
        New.Click += (_, _) => OpenNew();
        FirstNew.Click += (_, _) => OpenNew();

        async void OpenNew()
        {
            var opening = repository.OpenAsync();
            NewPanel.UpdateLayout(); // The first time, its controls are not there to take the focus until then.
            NewPanel.Folder.Focus(NavigationMethod.Tab);
            await opening;
        }
    }

    private void OpenClone()
    {
        _clone!.Open();
        CloneUrl.Focus(NavigationMethod.Tab);
    }

    internal event Action<RepositoryItem>? OpenRequested;
    internal event Action<RepositoryItem>? ForgetRequested;
    internal event Action<RepositoryItem>? PinRequested;
    internal event Action<RepositoryItem>? LocateRequested;

    private static RepositoryItem ItemOf(object? sender) => (RepositoryItem)((Control)sender!).DataContext!;

    private void OpenItem(object? sender, RoutedEventArgs e)
    {
        var item = ItemOf(sender);
        (item.IsMissing ? LocateRequested : OpenRequested)?.Invoke(item);
    }

    private void LocateItem(object? sender, RoutedEventArgs e) => LocateRequested?.Invoke(ItemOf(sender));

    internal event Action<RepositoryItem, string?>? RenameRequested;
    private RepositoryItem? _renaming;

    private void RenameItem(object? sender, RoutedEventArgs e) => OpenRename(ItemOf(sender));

    internal void OpenRename(RepositoryItem item)
    {
        _renaming = item;
        RenamePath.Text = item.ShortPath;
        DisplayNameBox.Text = item.Name;
        RenameReset.IsVisible = item.DisplayName != null;
        RenamePanel.IsVisible = true;
        Page.IsEnabled = false;
        DisplayNameBox.Focus(NavigationMethod.Tab);
        DisplayNameBox.SelectAll();
    }

    private void NameChanged(object? sender, TextChangedEventArgs e) =>
        RenameSave.IsEnabled = !string.IsNullOrWhiteSpace(DisplayNameBox.Text);

    private void RenameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) CloseRename();
        else if (e.Key == Key.Enter && DisplayNameBox.IsFocused) SaveName(sender, e);
        else return;
        e.Handled = true;
    }

    private void SaveName(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(DisplayNameBox.Text)) CloseRename(true, DisplayNameBox.Text);
    }

    private void ResetName(object? sender, RoutedEventArgs e) => CloseRename(true);
    private void CancelRename(object? sender, RoutedEventArgs e) => CloseRename();

    private void CloseRename(bool save = false, string? name = null)
    {
        if (save && _renaming != null) RenameRequested?.Invoke(_renaming, name);
        _renaming = null;
        RenamePanel.IsVisible = false;
        Page.IsEnabled = true;
        Search.Focus();
    }

    private void GroupItem(object? sender, RoutedEventArgs e) => OpenGroups([ItemOf(sender)]);

    // The four columns are Select, Pin, Open and More, in visual order.
    private void NavigateRows(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right)) return;
        if (e.Source == SelectAll && e.Key == Key.Down)
        {
            e.Handled = true;
            FocusAction(0, 0, NavigationMethod.Directional);
            return;
        }
        if (e.Source is not Button button ||
            button.DataContext is not RepositoryItem item || List.ContainerFromItem(item) is not { } row) return;
        var index = List.Items.IndexOf(item);
        var column = Array.IndexOf(Actions(row), button);
        switch (e.Key)
        {
            case Key.Up: index--; break;
            case Key.Down: index++; break;
            case Key.Left: column--; break;
            case Key.Right: column++; break;
            default: return;
        }
        e.Handled = true;
        if (index == -1 && e.Key == Key.Up) SelectAll.Focus(NavigationMethod.Directional);
        else if (index >= 0 && index < List.ItemCount && column is >= 0 and < 4)
            FocusAction(index, column, NavigationMethod.Directional);
    }

    private static Button[] Actions(Control row) => row.GetVisualDescendants().OfType<Button>().ToArray();

    private void FocusAction(int index, int column, NavigationMethod method)
    {
        if (List.ItemCount == 0)
        {
            (Search.IsEffectivelyVisible ? (Control)Search : FirstOpen).Focus(method);
            return;
        }
        index = Math.Clamp(index, 0, List.ItemCount - 1);
        if (List.ContainerFromIndex(index) == null)
        {
            List.ScrollIntoView(index);
            UpdateLayout();
        }
        if (List.ContainerFromIndex(index) is { } row)
            Actions(row).ElementAtOrDefault(column)?.Focus(method);
    }

    private void PinItem(object? sender, RoutedEventArgs e)
    {
        var item = ItemOf(sender);
        var previous = List.Items.IndexOf(item);
        var keyboard = ((Control)sender!).Classes.Contains(":focus-visible");
        PinRequested?.Invoke(item);
        UpdateLayout();
        var index = List.Items.IndexOf(item);
        FocusAction(index < 0 ? previous : index, 1, keyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified);
    }

    private void ForgetItem(object? sender, RoutedEventArgs e)
    {
        var item = ItemOf(sender);
        var index = List.Items.IndexOf(item);
        ForgetRequested?.Invoke(item);
        UpdateLayout();
        FocusAction(index, 3, NavigationMethod.Tab);
    }
}
