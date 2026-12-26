namespace RepoLark.Desktop;

// A submodule opens like any other folder, and asks for trust unless it has it.
public partial class MainWindow
{
    // A commit in a submodule changes what the repository around it lists, where no file that is watched says so. Its tab
    // reads that when it is shown.
    private void OutdateParents(RepositoryItem item)
    {
        foreach (var view in _views.Values)
            if (view.Workspace is { Repository.RootPath: var root, Refs.Submodules: { } paths } workspace
                && paths.Any(path => AppState.SamePath(WorkspaceView.SubmodulePath(root, path), item.Path))) workspace.Changed(null);
    }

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
