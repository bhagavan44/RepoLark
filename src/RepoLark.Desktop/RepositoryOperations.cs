using RepoLark.Core;

namespace RepoLark.Desktop;

// Shared by the home list, sidebar and all workspace tabs in one window.
internal sealed class RepositoryOperations
{
    private readonly List<(RepositoryItem? Item, TaskCompletionSource<IDisposable> Slot, bool Background)> _waiting = [];
    private readonly Dictionary<string, SemaphoreSlim> _writers = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    // How many reads run in a repository, and those that take no new ones nobody asked for.
    private readonly Dictionary<RepositoryItem, int> _reading = [];
    private readonly Dictionary<RepositoryItem, TaskCompletionSource> _held = [];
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
            if (_available > 0 && MayStart(item, background))
            {
                Count(item);
                return new Lease(() => Release(item));
            }
            _waiting.Add((item, slot, background));
        }
        using var registration = token.Register(() => slot.TrySetCanceled(token));
        return await slot.Task;
    }

    // Keeps background reads out of a repository whose folder is about to go, and waits for those that run in it.
    public async Task<IDisposable> HoldAsync(RepositoryItem item, CancellationToken token)
    {
        var quiet = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_waiting)
        {
            _held.Add(item, quiet);
            if (!_reading.ContainsKey(item)) quiet.SetResult();
        }
        // What was asked before does not count any more, and nor does what is asked meanwhile.
        item.Generation++;
        var hold = new Lease(() =>
        {
            item.Generation++;
            lock (_waiting)
            {
                _held.Remove(item);
                HandOut();
            }
        });
        try
        {
            await quiet.Task.WaitAsync(token);
            return hold;
        }
        catch
        {
            hold.Dispose();
            throw;
        }
    }

    // Call both with the lock held.
    private bool MayStart(RepositoryItem? item, bool background) => !background || !_paused && (item == null || !_held.ContainsKey(item));

    private void Count(RepositoryItem? item)
    {
        _available--;
        if (item != null) _reading[item] = _reading.GetValueOrDefault(item) + 1;
    }

    private void Release(RepositoryItem? item)
    {
        lock (_waiting)
        {
            _available++;
            if (item != null && --_reading[item] == 0)
            {
                _reading.Remove(item);
                if (_held.TryGetValue(item, out var quiet)) quiet.TrySetResult();
            }
            HandOut();
        }
    }

    // Call with the lock held.
    private void HandOut()
    {
        while (_available > 0)
        {
            // Re-evaluate priorities when a slot opens, including after a tab switch.
            var index = _waiting.FindIndex(w => w.Item?.IsActive == true && MayStart(w.Item, w.Background));
            if (index < 0) index = _waiting.FindIndex(w => w.Item != null && MayStart(w.Item, w.Background) && Visible?.Invoke(w.Item) == true);
            if (index < 0) index = _waiting.FindIndex(w => MayStart(w.Item, w.Background));
            if (index < 0) return;
            var (item, slot, _) = _waiting[index];
            _waiting.RemoveAt(index);
            if (slot.TrySetResult(new Lease(() => Release(item)))) Count(item);
        }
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
