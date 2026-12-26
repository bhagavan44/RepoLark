namespace RepoLark.Desktop;

// A line above every tab, for what belongs to the app as a whole and must not be missed.
public partial class MainWindow
{
    private void WireNotices() => DismissNotice.Click += (_, _) =>
    {
        Notice.Text = null;
        Notices.IsVisible = false;
    };

    internal void Notify(string message)
    {
        Notice.Text = Notice.Text is { Length: > 0 } earlier ? $"{earlier}\n\n{message}" : message;
        Notices.IsVisible = true;
    }
}
