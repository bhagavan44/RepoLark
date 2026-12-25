using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop;

// A remote in the list, with its addresses as Git uses them and no secret in them.
internal sealed record RemoteRow(string Name, string Fetch, string Push, string Note, bool CanFetch, bool CanEdit)
{
    public string FetchName => $"Fetch {Name}";
    public string MoreName => $"More actions for {Name}";
    public string Automation => $"{Name}, fetches from {Fetch}, pushes to {Push}, {Note}";
    // As in the config, where the name on screen leaves out control characters.
    public string Key { get; init; } = Name;

    public static RemoteRow Create(GitRemote remote, string fetched, bool canEdit)
    {
        var name = new string(remote.Name.Where(c => !char.IsControl(c)).ToArray());
        static string List(IReadOnlyList<RemoteAddress> urls) => urls.Count == 0 ? "No address" : string.Join(", ", urls.Select(url => url.Display));
        var note = remote.Blocked is { } reason ? $"Not fetched. {reason}" : fetched;
        // Git asks only the first of several.
        return new(name, List(remote.FetchUrls.Take(1).ToArray()), List(remote.PushUrls), remote.IsDefault ? $"Default. {note}" : note,
            remote.Blocked == null, canEdit) { Key = remote.Name };
    }
}

// Where the repository fetches from and pushes to, in the Branches view.
public partial class RemotesView : UserControl
{
    public RemotesView() => InitializeComponent();

    internal event Action<Control>? AddRequested;
    internal event Action<string>? FetchRequested;
    internal event Action<string, Control>? RenameRequested;
    internal event Action<string, Control>? AddressRequested;
    internal event Action<string, Control>? RemoveRequested;

    // The menu of the row it was last opened for.
    internal MenuFlyout? RowMenu { get; private set; }

    internal void Show(IReadOnlyList<RemoteRow> rows, bool canEdit)
    {
        // The same rows keep the focus where it is.
        if (Rows.ItemsSource is not IReadOnlyList<RemoteRow> shown || !shown.SequenceEqual(rows)) Rows.ItemsSource = rows;
        None.IsVisible = rows.Count == 0;
        Add.IsVisible = canEdit;
        Section.IsVisible = canEdit || rows.Count > 0;
    }

    // After a change, the next thing to do is to fetch.
    internal void FocusFetch(string name)
    {
        UpdateLayout();
        this.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => button.DataContext is RemoteRow row && row.Key == name && button.Classes.Contains("small"))
            ?.Focus(NavigationMethod.Tab);
    }

    private void AddClicked(object? sender, RoutedEventArgs e) => AddRequested?.Invoke(Add);

    private void FetchClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: RemoteRow row }) FetchRequested?.Invoke(row.Key);
    }

    private void MoreClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: RemoteRow row } button) return;
        RowMenu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        void Offer(string text, Action<string, Control>? chosen)
        {
            var item = new MenuItem { Header = text };
            // The menu gives the focus back to the row as it closes, so what the item opens comes after that.
            item.Click += (_, _) => Dispatcher.UIThread.Post(() => chosen?.Invoke(row.Key, button));
            RowMenu.Items.Add(item);
        }
        Offer("Rename…", RenameRequested);
        Offer("Change address…", AddressRequested);
        Offer("Remove…", RemoveRequested);
        RowMenu.ShowAt(button);
    }
}
