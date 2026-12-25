using RepoLark.Core;

namespace RepoLark.Desktop;

// Shared by the home list, sidebar and all workspace tabs in one window.
internal sealed class RepositoryOperations
{
    private readonly List<(RepositoryItem? Item, TaskCompletionSource<IDisposable> Slot, bool Background)> _waiting = [];
    private readonly Dictionary<string, SemaphoreSlim> _writers = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private int _available = 4;
    private bool _paused;

    // Holds back the reads nobody asked for, such as while the window is minimized. Those already running finish.
    public bool Paused
    {
        get => _paused;
        set
        {
            lock (_waiting)
            {
                _paused = value;
                HandOut();
            }
        }
    }

    public bool HasWaiting
    {
        get { lock (_waiting) return _waiting.Count > 0; }
    }

    public Func<RepositoryItem, bool>? Visible { get; set; }

    private sealed class Lease(Action release) : IDisposable
    {
        private Action? _release = release;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }

    public async Task<IDisposable> ReadAsync(RepositoryItem? item, CancellationToken token, bool background = false)
    {
        token.ThrowIfCancellationRequested();
        var slot = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_waiting)
        {
            if (_available > 0 && !(background && _paused))
            {
                _available--;
                return new Lease(Release);
            }
            _waiting.Add((item, slot, background));
        }
        using var registration = token.Register(() => slot.TrySetCanceled(token));
        return await slot.Task;
    }

    private void Release()
    {
        lock (_waiting)
        {
            _available++;
            HandOut();
        }
    }

    // Call with the lock held.
    private void HandOut()
    {
        while (_available > 0)
        {
            // Re-evaluate priorities when a slot opens, including after a tab switch.
            var index = _waiting.FindIndex(w => w.Item?.IsActive == true && MayStart(w.Background));
            if (index < 0) index = _waiting.FindIndex(w => w.Item != null && MayStart(w.Background) && Visible?.Invoke(w.Item) == true);
            if (index < 0) index = _waiting.FindIndex(w => MayStart(w.Background));
            if (index < 0) return;
            var slot = _waiting[index].Slot;
            _waiting.RemoveAt(index);
            if (slot.TrySetResult(new Lease(Release))) _available--;
        }

        bool MayStart(bool background) => !background || !_paused;
    }

    public async Task<IDisposable> WriteAsync(RepositoryItem item, Func<bool> trusted,
        CancellationToken lifetime, CancellationToken cancel)
    {
        var target = item.Target;
        var key = target?.CommonDirectory ?? item.Path;
        SemaphoreSlim gate;
        lock (_writers)
        {
            if (!_writers.TryGetValue(key, out gate!)) _writers.Add(key, gate = new(1, 1));
        }
        // Closing a tab cancels only a queued request. Never interrupt an admitted write on close.
        using var queued = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancel);
        await gate.WaitAsync(queued.Token);
        try
        {
            queued.Token.ThrowIfCancellationRequested();
            if (target != item.Target || !trusted())
                throw new RepositoryRefusedException("Repository trust changed. Open it again before writing.");
            item.Repository.Verify?.Invoke();
            item.Generation++;
            return new Lease(() =>
            {
                item.Generation++;
                gate.Release();
            });
        }
        catch
        {
            gate.Release();
            throw;
        }
    }
}
