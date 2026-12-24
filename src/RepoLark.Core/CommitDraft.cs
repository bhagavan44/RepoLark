namespace RepoLark.Core;

// Linked trees have different Git directories. A newly created directory at an old path
// must not inherit the old tree's message.
public sealed record DraftKey(RepositoryTarget Target, long GitDirectoryCreated);
public sealed record CommitDraft(Guid Revision, string? Summary, string? Description, string Type);

public interface ICommitDraftStore
{
    Task<CommitDraft?> ReadDraftAsync(DraftKey key);
    Task SaveDraftAsync(DraftKey key, CommitDraft draft);
    Task ClearDraftAsync(DraftKey key, Guid submitted);
    // Follows a moved working tree: only a draft of the very same Git directory, by its creation time, goes along.
    Task MoveDraftAsync(RepositoryTarget from, DraftKey to);
    Task ForgetDraftAsync(RepositoryTarget target);
}
