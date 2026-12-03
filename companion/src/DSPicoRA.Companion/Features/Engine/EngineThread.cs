using System.Collections.Concurrent;

namespace DSPicoRA.Companion.Features.Engine;

/// <summary>
/// A thread with its own SynchronizationContext: everything posted to it, and every await continuation started on
/// it, runs on this one thread. rcheevos is not thread-safe, so the engine lives here.
/// </summary>
public sealed class EngineThread : IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Cb, object? State)> _queue = new();
    private readonly Thread _thread;
    private readonly Context _context;

    public event Action<Exception>? UnhandledException;

    public EngineThread(string name)
    {
        _context = new Context(this);
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        _thread.Start();
    }

    public bool IsCurrent => Thread.CurrentThread == _thread;

    public void Post(Action action) => Enqueue(_ => action(), null);

    /// <summary>Runs an async function on the engine thread and returns its task.</summary>
    public Task<T> Invoke<T>(Func<Task<T>> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async () =>
        {
            try { tcs.TrySetResult(await func()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    public Task<T> Invoke<T>(Func<T> func) => Invoke(() => Task.FromResult(func()));

    private void Enqueue(SendOrPostCallback cb, object? state)
    {
        try { _queue.Add((cb, state)); }
        catch (InvalidOperationException) { /* shutting down */ }
    }

    private void Run()
    {
        SynchronizationContext.SetSynchronizationContext(_context);
        foreach (var (cb, state) in _queue.GetConsumingEnumerable())
        {
            try { cb(state); }
            catch (Exception ex) { UnhandledException?.Invoke(ex); }
        }
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        if (!IsCurrent)
            _thread.Join(2000);
    }

    private sealed class Context : SynchronizationContext
    {
        private readonly EngineThread _owner;

        public Context(EngineThread owner)
        {
            _owner = owner;
        }

        public override void Post(SendOrPostCallback d, object? state) => _owner.Enqueue(d, state);

        public override void Send(SendOrPostCallback d, object? state)
        {
            if (_owner.IsCurrent)
            {
                d(state);
                return;
            }
            using var done = new ManualResetEventSlim();
            _owner.Enqueue(s => { try { d(s); } finally { done.Set(); } }, state);
            done.Wait();
        }

        public override SynchronizationContext CreateCopy() => this;
    }
}
