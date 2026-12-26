using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// What adding and removing a worktree in one tab means for the others.
public partial class MainWindow
{
    private void WireWorktrees(RepositoryTab tab, WorkspaceView workspace)
    {
        workspace.WorktreeAdded = path => OpenAddedWorktreeAsync(tab.Item, path);
        workspace.HeldByWorktree = HeldByWorktreeAsync;
        workspace.CloseWorktree = CloseWorktree;
        workspace.HoldWorktree = (path, token) => _state.Operations.HoldAsync(_state.Get(path), token);
        workspace.WorktreeForm.PickFolder = () => PickOneFolderAsync("Choose the folder that the worktree goes into");
    }

    // The user approved this folder by name in the review and RepoLark made what is in it, as for a new repository. That
    // only holds while it belongs to the repository it was made from, which is trusted.
    private async Task OpenAddedWorktreeAsync(RepositoryItem from, string path)
    {
        if (from.Target is { } target && _state.IsTrusted(from) && WorktreeFolder.BelongsTo(path, target.CommonDirectory)) await AddNewRepositoryAsync(path);
        else _shell.Open(path); // This asks first.
    }

    private RepositoryTab? TabOf(string path) => _state.Get(path) is var item ? _shell.Tabs.OfType<RepositoryTab>().FirstOrDefault(tab => tab.Item == item) : null;

    private async Task<WorktreeHeld> HeldByWorktreeAsync(string path)
    {
        var tab = TabOf(path);
        string? draft = null;
        // The tab has what was typed last, also when it could not be saved.
        if (tab != null && _views.TryGetValue(tab, out var view)) draft = Text(view.Workspace.LocalView.Model.Summary, view.Workspace.LocalView.Model.Description);
        else if (_database is ICommitDraftStore drafts && RepositoryInspector.Locate(path) is { } target)
            try
            {
                if (await drafts.ReadDraftAsync(new(target, DirectoryAge.Of(target.GitDirectory))) is { } saved) draft = Text(saved.Summary, saved.Description);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                draft = "A draft that cannot be read";
            }
        return new(tab != null, draft);

        static string? Text(string? summary, string? description) =>
            string.Join("\n", new[] { summary, description }.Where(part => !string.IsNullOrWhiteSpace(part))) is { Length: > 0 } text ? text : null;
    }

    // The caller has the turn to write in this repository, so the tab can only be reading.
    private Action CloseWorktree(string path)
    {
        if (TabOf(path) is not { } tab) return () => { };
        var index = _shell.Tabs.IndexOf(tab);
        _shell.Close(tab);
        return () => _shell.Reopen(tab.Item, index);
    }
}
