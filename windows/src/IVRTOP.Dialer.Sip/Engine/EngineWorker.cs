using System.Collections.Concurrent;

namespace IVRTOP.Dialer.Sip.Engine;

/// <summary>
/// Single dedicated thread that executes every native SIP command in order.
/// - Serializes access to PJSUA from managed code (no lock-order inversions with PJSUA locks).
/// - Keeps all blocking native work off the UI thread.
/// - Commands are never awaited from inside a native callback (callbacks only enqueue events),
///   which rules out the callback → command → callback deadlock.
/// </summary>
internal sealed class EngineWorker : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new(new ConcurrentQueue<Action>());
    private readonly Thread _thread;
    private int _threadId;

    public EngineWorker(string name)
    {
        _thread = new Thread(Run) { IsBackground = true, Name = name, Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public bool IsWorkerThread => Environment.CurrentManagedThreadId == _threadId;

    public Task<T> InvokeAsync<T>(Func<T> func)
    {
        if (IsWorkerThread) return Task.FromResult(func());
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_queue.TryAdd(() =>
            {
                try { tcs.SetResult(func()); }
                catch (Exception ex) { tcs.SetException(ex); }
            }))
        {
            tcs.SetException(new ObjectDisposedException(nameof(EngineWorker)));
        }
        return tcs.Task;
    }

    public Task InvokeAsync(Action action) => InvokeAsync(() => { action(); return true; });

    private void Run()
    {
        _threadId = Environment.CurrentManagedThreadId;
        foreach (var work in _queue.GetConsumingEnumerable())
        {
            try { work(); } catch { /* exceptions are routed to the awaiting task */ }
        }
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        if (!IsWorkerThread) _thread.Join(TimeSpan.FromSeconds(5));
        _queue.Dispose();
    }
}
