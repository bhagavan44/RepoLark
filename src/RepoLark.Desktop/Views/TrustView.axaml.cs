using Avalonia.Controls;
using Avalonia.Interactivity;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// Asks before Git runs in a folder for the first time, saying what is in it.
public partial class TrustView : UserControl
{
    private string _folder = "";
    private int _reads;

    public TrustView() => InitializeComponent();

    public event EventHandler? Approved;
    public event EventHandler? Dismissed;

    internal string Folder
    {
        get => _folder;
        set
        {
            _folder = value;
            Candidate.Text = RepositoryItem.Shorten(value);
            Question.Text = $"Do you trust {new Repository(value).Name}?";
        }
    }

    // Reads the folder again each time the prompt is shown, so it describes what is there now.
    internal async Task LoadAsync()
    {
        var read = ++_reads;
        TrustButton.IsEnabled = false;
        Remote.Text = HookNames.Text = "Reading…";
        TrustPreview preview;
        try
        {
            preview = await Task.Run(() => RepositoryInspector.Read(_folder));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            preview = new(true, null, [], "This folder could not be read.");
        }
        if (read != _reads) return;
        Show(preview);
    }

    private void Show(TrustPreview preview)
    {
        Remote.Text = !preview.IsRepository ? "Not a Git repository" : preview.Remote is { } remote ? RepositoryItem.Shorten(remote) : "None";
        var names = string.Join(", ", preview.Hooks.Select(hook => hook.Name));
        HookNames.Text = names.Length > 0 ? names : "None";
        Unread.Text = preview.Unread;
        Unread.IsVisible = preview.Unread != null;
        HookList.ItemsSource = preview.Hooks;
        HooksButton.IsVisible = preview.Hooks.Count > 0;
        if (preview.Hooks.Count == 0) ShowHooks(false);
        TrustButton.IsEnabled = true;
    }

    private void ShowHooks(bool show)
    {
        HookPanel.IsVisible = show;
        HooksButton.Content = show ? "Hide hooks" : "View hooks";
    }

    private void ToggleHooks(object? sender, RoutedEventArgs e) => ShowHooks(!HookPanel.IsVisible);

    private void Approve(object? sender, RoutedEventArgs e) => Approved?.Invoke(this, EventArgs.Empty);

    private void Dismiss(object? sender, RoutedEventArgs e) => Dismissed?.Invoke(this, EventArgs.Empty);
}
