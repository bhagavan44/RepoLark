using System.Diagnostics;
using Avalonia.Threading;

namespace RepoLark.Benchmark;

// Asks the UI thread for an answer again and again from outside, at the priority of a key press. The longest wait for
// one is how long the window would have ignored a key.
internal sealed class UiThread : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _thread;
    private long _longest;

    public UiThread()
    {
        _thread = new(Ask) { IsBackground = true };
        _thread.Start();
    }

    public double LongestMs => Stopwatch.GetElapsedTime(0, Volatile.Read(ref _longest)).TotalMilliseconds;

    private void Ask()
    {
        using var answered = new ManualResetEventSlim();
        while (!_stop.IsCancellationRequested)
        {
            answered.Reset();
            var asked = Stopwatch.GetTimestamp();
            Dispatcher.UIThread.Post(answered.Set, DispatcherPriority.Input);
            try
            {
                answered.Wait(_stop.Token);
            }
            catch (OperationCanceledException)
            {
                // Still waiting at the end counts as well.
            }
            var waited = Stopwatch.GetTimestamp() - asked;
            if (waited > _longest) Volatile.Write(ref _longest, waited);
            Thread.Sleep(2);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _thread.Join();
        _stop.Dispose();
    }
}
