using System.ComponentModel;
using RepoLark.Core;

namespace RepoLark.Desktop;

// One editor is bound to the verified target it opened, even if the path is later reused.
internal sealed class CommitDraftBinding(WorkingChangesViewModel model, ICommitDraftStore store,
    DraftKey key, Action warn) : IDisposable
{
    private bool _closed;
    private bool _applying;
    public Guid? Revision { get; private set; }

    public async Task RestoreAsync()
    {
        model.PropertyChanged += Edited;
        try
        {
            var saved = await store.ReadDraftAsync(key);
            if (saved == null || _closed || Revision != null) return;
            Revision = saved.Revision;
            _applying = true;
            model.Summary = saved.Summary;
            model.Description = saved.Description;
            if (CommitMessage.Types.Contains(saved.Type)) model.CommitType = saved.Type;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { warn(); }
        finally { _applying = false; }
    }

    private async void Edited(object? sender, PropertyChangedEventArgs args)
    {
        if (_applying || _closed || args.PropertyName is not (nameof(model.Summary) or nameof(model.Description)
            or nameof(model.CommitType))) return;
        var draft = new CommitDraft(Guid.NewGuid(), model.Summary, model.Description, model.CommitType);
        Revision = draft.Revision;
        // Enqueue before yielding. Closing the tab cannot strand a pending timer.
        try { await store.SaveDraftAsync(key, draft); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { warn(); }
    }

    public async Task SubmittedAsync(Guid? submitted)
    {
        if (submitted == null) return;
        if (!_closed && Revision == submitted)
        {
            _applying = true;
            try { model.ClearDraft(); }
            finally { _applying = false; }
        }
        try { await store.ClearDraftAsync(key, submitted.Value); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { warn(); }
    }

    public void Dispose()
    {
        _closed = true;
        model.PropertyChanged -= Edited;
    }
}
