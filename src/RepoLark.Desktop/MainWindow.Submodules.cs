namespace RepoLark.Desktop;

// A submodule opens like any other folder, and asks for trust unless it has it.
public partial class MainWindow
{
    private void WireSubmodules(WorkspaceView workspace)
    {
        workspace.OpenSubmodule = path => _shell.Open(path);
        workspace.SubmodulesUpdated = paths =>
        {
            var items = _state.Repositories.Where(item => paths.Any(path => AppState.SamePath(path, item.Path))).ToArray();
            foreach (var (tab, view) in _views.ToArray())
                if (items.Contains(tab.Item)) view.Workspace.Changed(null);
            RefreshRepositories(items);
        };
    }
}
