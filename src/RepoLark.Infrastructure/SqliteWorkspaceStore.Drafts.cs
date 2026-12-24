using RepoLark.Core;

namespace RepoLark.Infrastructure;

public sealed partial class SqliteWorkspaceStore : ICommitDraftStore
{
    private const string MatchTree = "root=$0 AND git_dir=$1 AND common_dir=$2";
    private const string MatchKey = MatchTree + " AND created=$3";

    public async Task<CommitDraft?> ReadDraftAsync(DraftKey key)
    {
        CommitDraft? found = null;
        var tree = key.Target;
        await Enqueue(tx => found = tx.Query(
            "SELECT revision,summary,description,kind FROM drafts WHERE " + MatchKey,
            r => new CommitDraft(Guid.Parse(r.GetString(0)), r.IsDBNull(1) ? null : r.GetString(1),
                r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3)),
            tree.WorkTree, tree.GitDirectory, tree.CommonDirectory, key.GitDirectoryCreated).SingleOrDefault());
        return found;
    }

    public Task SaveDraftAsync(DraftKey key, CommitDraft draft)
    {
        var tree = key.Target;
        return Enqueue(tx =>
        {
            if (string.IsNullOrEmpty(draft.Summary) && string.IsNullOrEmpty(draft.Description))
                tx.Execute("DELETE FROM drafts WHERE " + MatchKey,
                    tree.WorkTree, tree.GitDirectory, tree.CommonDirectory, key.GitDirectoryCreated);
            else
                tx.Execute("INSERT OR REPLACE INTO drafts VALUES($0,$1,$2,$3,$4,$5,$6,$7)",
                    tree.WorkTree, tree.GitDirectory, tree.CommonDirectory, key.GitDirectoryCreated,
                    draft.Revision.ToString(), draft.Summary, draft.Description, draft.Type);
        });
    }

    public Task ClearDraftAsync(DraftKey key, Guid submitted) => Enqueue(tx =>
        tx.Execute("DELETE FROM drafts WHERE " + MatchKey + " AND revision=$4",
            key.Target.WorkTree, key.Target.GitDirectory, key.Target.CommonDirectory,
            key.GitDirectoryCreated, submitted.ToString()));

    public Task MoveDraftAsync(RepositoryTarget from, DraftKey to) => Enqueue(tx =>
        tx.Execute("UPDATE OR IGNORE drafts SET root=$4, git_dir=$5, common_dir=$6 WHERE " + MatchKey,
            from.WorkTree, from.GitDirectory, from.CommonDirectory, to.GitDirectoryCreated,
            to.Target.WorkTree, to.Target.GitDirectory, to.Target.CommonDirectory));

    public Task ForgetDraftAsync(RepositoryTarget target) => Enqueue(tx =>
        tx.Execute("DELETE FROM drafts WHERE " + MatchTree, target.WorkTree, target.GitDirectory, target.CommonDirectory));
}
