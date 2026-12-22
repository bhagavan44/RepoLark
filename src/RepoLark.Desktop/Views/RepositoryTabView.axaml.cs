using Avalonia.Controls;
using RepoLark.Core;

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
        Trust.IsVisible = false;
        Workspace.IsVisible = true;
        return ShowAsync();
    }

    private async void Approve(object? sender, EventArgs e) => await TrustAsync();
}
