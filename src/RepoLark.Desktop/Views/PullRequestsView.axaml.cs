using Avalonia.Controls;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// The open pull requests of a repository on its host. Links lead to the browser.
public partial class PullRequestsView : UserControl
{
    public PullRequestsView()
    {
        InitializeComponent();
        DataContext = Model;
    }

    internal PullRequestsViewModel Model { get; } = new();

    // Set while the choices change without the user.
    internal bool Filling { get; set; }

    internal event Action? RepositoryPicked;
    internal event Action? ReadRequested;
    internal event Action? MoreRequested;
    internal event Action? StopRequested;
    internal event Action? SettingsRequested;
    internal event Action? CreateRequested;
    internal event Action<Uri>? LinkRequested;

    private void RepositoryChosen(object? sender, SelectionChangedEventArgs e)
    {
        if (!Filling && Model.Chosen != null) RepositoryPicked?.Invoke();
    }

    private void ReadClicked(object? sender, RoutedEventArgs e) => ReadRequested?.Invoke();
    private void MoreClicked(object? sender, RoutedEventArgs e) => MoreRequested?.Invoke();
    private void StopClicked(object? sender, RoutedEventArgs e) => StopRequested?.Invoke();
    private void SettingsClicked(object? sender, RoutedEventArgs e) => SettingsRequested?.Invoke();
    private void CreateClicked(object? sender, RoutedEventArgs e) => CreateRequested?.Invoke();

    private void OpenClicked(object? sender, RoutedEventArgs e) => Follow(sender, request => request.Repository.PageOf(request.Number));
    private void ChecksClicked(object? sender, RoutedEventArgs e) => Follow(sender, request => request.Repository.ChecksOf(request.Number));

    private void PolicyClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is PolicyRow { Page: { } page }) LinkRequested?.Invoke(page);
    }

    private void Follow(object? sender, Func<PullRequest, Uri?> link)
    {
        if ((sender as Control)?.DataContext is PullRequestRow row && link(row.Request) is { } page) LinkRequested?.Invoke(page);
    }
}
