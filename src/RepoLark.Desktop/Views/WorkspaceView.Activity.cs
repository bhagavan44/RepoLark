using RepoLark.Core;

namespace RepoLark.Desktop;

// What this tab does to its repository, as one stream of events for the status bar and the activity list.
public partial class WorkspaceView
{
    // Cancels a write and says how it went. It belongs to the write, so both work after the tab is closed.
    private sealed class WriteOperation : CancellationTokenSource
    {
        private readonly AppState? _state;
        private readonly RepositoryItem? _item;

        public WriteOperation(AppState? state, RepositoryItem? item, OperationKind kind)
        {
            (_state, _item) = (state, item);
            Run = Start(kind);
        }

        // Null in a view without an app around it.
        public OperationRun? Run { get; private set; }

        private OperationRun? Start(OperationKind kind) =>
            _item == null ? null : _state?.Activity.Start(kind, _item.Name, _item.Path, Cancel);

        // Goes on with something else under the same Cancel. The one before has its outcome.
        public void Follow(OperationKind kind)
        {
            Run = Start(kind);
            Run?.Begin();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Run?.Dispose();
            base.Dispose(disposing);
        }
    }

    // The write in progress. An outcome given here comes before the one a finished call would give.
    private OperationRun? Run => (_operation as WriteOperation)?.Run;

    // What the status bar shows instead of Message while this tab writes.
    internal OperationEvent? Activity => Run?.Latest;
}
