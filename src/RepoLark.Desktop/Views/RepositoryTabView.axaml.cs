using Avalonia;
using Avalonia.Controls;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// The content of one repository tab. Git runs only after the user trusts the folder.
public partial class RepositoryTabView : UserControl
{
    private readonly RepositoryItem? _item;
    private bool _trusted;
    private bool _started;

    public RepositoryTabView() => InitializeComponent();

    internal RepositoryTabView(RepositoryItem item, IRepositoryReader reader, IRepositoryWriter? writer, bool trusted) : this()
    {
        _item = item;
        _trusted = trusted;
        Workspace.Reader = reader;
        Workspace.Writer = writer;
        Trust.Folder = item.Path;
        Trust.IsVisible = !trusted;
        Workspace.IsVisible = trusted;
    }

    // Another tab came to the front, or this one did.
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty) Workspace.HistoryView.NoteShown();
    }

    // Reads the repository the first time its tab is shown, so restored tabs cost nothing until then.
    internal async Task ShowAsync()
    {
        if (!_trusted)
        {
            await Trust.LoadAsync();
            return;
        }
        if (_started)
        {
            // What changed while another tab was open.
            Workspace.ShowFetched();
            Workspace.CatchUp();
            return;
        }
        _started = true;
        await Workspace.LoadAsync(_item!.Repository);
    }

    internal Task TrustAsync()
    {
        _trusted = true;
        _item!.Problem = null;
        _item.Target = RepositoryInspector.Locate(_item.Path);
        Trust.IsVisible = false;
        Workspace.IsVisible = true;
        return ShowAsync();
    }

    private async void Approve(object? sender, EventArgs e) => await TrustAsync();
}
