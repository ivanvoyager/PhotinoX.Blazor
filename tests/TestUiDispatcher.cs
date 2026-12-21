using System.Collections.Concurrent;
using Photino.Blazor;

namespace PhotinoX.Blazor.Tests;

/// <summary>
/// Runs UI callbacks on a dedicated thread without flowing ExecutionContext,
/// matching the Photino application dispatcher behavior.
/// </summary>
internal sealed class TestUiDispatcher : IPhotinoUiDispatcher, IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;
    private readonly int _threadId;
    private int _disposed;

    public TestUiDispatcher()
    {
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "Test UI Dispatcher"
        };
        _thread.Start();
        _threadId = _thread.ManagedThreadId;
    }

    public bool CheckAccess() => Environment.CurrentManagedThreadId == _threadId;

    public bool TryInvoke(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return TryInvokeCore(callback);
    }

    public bool TryInvoke<TState>(Action<TState> callback, TState state)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return TryInvokeCore(() => callback(state));
    }

    private bool TryInvokeCore(Action callback)
    {
        if (CheckAccess())
        {
            callback();
            return true;
        }

        if (Volatile.Read(ref _disposed) != 0)
            return false;

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            _queue.Add(() =>
            {
                try
                {
                    callback();
                    completion.TrySetResult();
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            });
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        completion.Task.GetAwaiter().GetResult();
        return true;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _queue.CompleteAdding();
        if (_thread.Join(TimeSpan.FromSeconds(5)))
            _queue.Dispose();
    }

    private void Run()
    {
        foreach (var callback in _queue.GetConsumingEnumerable())
            callback();
    }
}
