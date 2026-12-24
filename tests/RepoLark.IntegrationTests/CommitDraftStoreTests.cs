using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public sealed class CommitDraftStoreTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("RepoLark-drafts-");
    public void Dispose() => _root.Delete(true);

    [Fact]
    public async Task ReopenIsolatesTreesAndOldSubmissionsCannotClearNewerText()
    {
        var path = Path.Combine(_root.FullName, "workspace.db");
        var token = TestContext.Current.CancellationToken;
        var store = await SqliteWorkspaceStore.OpenAsync(path, token);
        var first = new DraftKey(new("main", "git", "git"), 1);
        var linked = new DraftKey(new("linked", "git/worktrees/linked", "git"), 1);
        var old = new CommitDraft(Guid.NewGuid(), "first", "body", "fix");
        var recent = old with { Summary = "edited", Revision = Guid.NewGuid() };
        var other = old with { Description = "other worktree", Revision = Guid.NewGuid() };
        await Task.WhenAll(store.SaveDraftAsync(first, old), store.SaveDraftAsync(linked, other),
            store.SaveDraftAsync(first, recent), store.ClearDraftAsync(first, old.Revision));
        await store.ClearSummariesAsync();
        var reopened = await SqliteWorkspaceStore.OpenAsync(path, token);
        Assert.Equal(recent, await reopened.ReadDraftAsync(first));
        Assert.Equal(other, await reopened.ReadDraftAsync(linked));
        Assert.Null(await reopened.ReadDraftAsync(first with { GitDirectoryCreated = 2 }));
        await reopened.ClearDraftAsync(first, recent.Revision);
        Assert.Null(await reopened.ReadDraftAsync(first));
        Assert.Equal(other, await reopened.ReadDraftAsync(linked));
        await reopened.ForgetDraftAsync(linked.Target);
        Assert.Null(await reopened.ReadDraftAsync(linked));
    }
}
