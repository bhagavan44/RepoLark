using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
        Pages.SelectionChanged += (_, _) =>
        {
            if (Pages.SelectedIndex == 1) PageRequested?.Invoke();
        };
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

    private void OpenClone()
    {
        _clone!.Open();
        CloneUrl.Focus(NavigationMethod.Tab);
    }

    internal event Action<RepositoryItem>? OpenRequested;
    internal event Action<RepositoryItem>? ForgetRequested;
    internal event Action<RepositoryItem>? PinRequested;

    private static RepositoryItem ItemOf(object? sender) => (RepositoryItem)((Control)sender!).DataContext!;

    private void OpenItem(object? sender, RoutedEventArgs e) => OpenRequested?.Invoke(ItemOf(sender));

    // Pinning moves the row, which replaces its button. Focus follows it, so the keyboard can carry on from there.
    private void PinItem(object? sender, RoutedEventArgs e)
    {
        var item = ItemOf(sender);
        var keyboard = ((Control)sender!).Classes.Contains(":focus-visible");
        PinRequested?.Invoke(item);
        UpdateLayout();
        if (List.ContainerFromItem(item) is { } row)
            row.GetVisualDescendants().OfType<ToggleButton>().FirstOrDefault(button => button.Classes.Contains("pin"))?.Focus(keyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified);
    }

    private void ForgetItem(object? sender, RoutedEventArgs e) => ForgetRequested?.Invoke(ItemOf(sender));
}
