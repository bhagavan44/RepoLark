using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class CommitDraftBindingTests
{
    private static DraftKey Key => new(new("tree", "git", "git"), 1);

    [Fact]
    public async Task TypingWinsOverLateRestorationAndOldSubmissions()
    {
        var store = new Drafts();
        var model = new WorkingChangesViewModel();
        var warnings = 0;
        using var binding = new CommitDraftBinding(model, store, Key, () => warnings++);
        var loading = binding.RestoreAsync();
        model.Summary = "mine";
        var submitted = binding.Revision;
        model.Description = "still writing";
        store.Load.SetResult(new(Guid.NewGuid(), "old", null, "feat"));
        await loading;
        await binding.SubmittedAsync(submitted);
        Assert.Equal("mine", model.Summary);
        Assert.Equal("still writing", store.Last!.Description);
        Assert.Equal(0, warnings);
        await binding.SubmittedAsync(binding.Revision);
        Assert.Null(model.Summary);
        Assert.Null(store.Last);
    }

    [Fact]
    public async Task SaveFailureLeavesTheEditorIntactAndCloseDetachesIt()
    {
        var store = new Drafts { Fail = true };
        var model = new WorkingChangesViewModel();
        var warnings = 0;
        var binding = new CommitDraftBinding(model, store, Key, () => warnings++);
        store.Load.SetResult(new(Guid.NewGuid(), "restored", "details", "fix"));
        await binding.RestoreAsync();
        Assert.Equal("restored", model.Summary);
        Assert.Equal("fix", model.CommitType);
        model.Summary = "unsaved";
        Assert.Equal("unsaved", model.Summary);
        Assert.Equal(1, warnings);
        binding.Dispose();
        model.Summary = "after close";
        Assert.Equal(1, warnings);
    }

    private sealed class Drafts : ICommitDraftStore
    {
        public Task MoveDraftAsync(RepositoryTarget from, DraftKey to) => Task.CompletedTask;
        public TaskCompletionSource<CommitDraft?> Load { get; } = new();
        public CommitDraft? Last { get; private set; }
        public bool Fail { get; init; }
        public Task<CommitDraft?> ReadDraftAsync(DraftKey key) => Load.Task;
        public Task SaveDraftAsync(DraftKey key, CommitDraft draft)
        {
            if (Fail) throw new IOException();
            Last = draft;
            return Task.CompletedTask;
        }
        public Task ClearDraftAsync(DraftKey key, Guid submitted)
        {
            if (Last?.Revision == submitted) Last = null;
            return Task.CompletedTask;
        }
        public Task ForgetDraftAsync(RepositoryTarget target) => Task.CompletedTask;
    }
}
