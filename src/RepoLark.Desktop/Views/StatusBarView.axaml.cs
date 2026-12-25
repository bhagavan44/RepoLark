using Avalonia.Controls;

namespace RepoLark.Desktop;

public partial class StatusBarView : UserControl
{
    public StatusBarView()
    {
        InitializeComponent();
        Platform.Text = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";
    }

    internal Flyout ActivityFlyout => (Flyout)Activity.Flyout!;

    // Nothing on the home tab, or before the repository's first read.
    internal void ShowRepository(RepositoryItem? item) => Head.DataContext = item;

    internal void ShowActivity(string? message, bool busy)
    {
        Message.Text = message;
        Message.Classes.Set("error", false);
        Cancel.IsVisible = busy;
    }

    // For a failure that belongs to the app, not to one area of it.
    internal void Warn(string message)
    {
        Message.Text = message;
        Message.Classes.Set("error", true);
    }

    internal void ShowOpenCount(int open, int known)
    {
        OpenCount.IsVisible = known > 0;
        OpenCount.Text = $"{open:N0} of {known:N0} {(known == 1 ? "repository" : "repositories")} open";
    }
}
