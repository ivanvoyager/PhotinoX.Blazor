using System.Diagnostics;

namespace Photino.Blazor;
// Most UI platforms have a built-in SynchronizationContext/Dispatcher, e.g. Windows Forms and WPF,
// which Blazor can normally use directly.
//
// Photino provides an application dispatcher, but Blazor still needs a SynchronizationContext
// that serializes renderer work items, flows ExecutionContext, and sets SynchronizationContext.Current
// while executing component work.
//
// During pre-dispatch initialization, or after native dispatch has been disabled during shutdown,
// work items are executed directly instead of going through the Photino dispatcher.
internal sealed class PhotinoBlazorSynchronizationContext : SynchronizationContext
{
    private static readonly Action<Task, object?> s_backgroundWorkThunk = static (task, state) =>
    {
        var item = (WorkItem)state!;
        item.SynchronizationContext.ExecuteBackground(item);
    };

    private readonly IPhotinoUiDispatcher _dispatcher;

    internal PhotinoBlazorSynchronizationContext(IPhotinoUiDispatcher dispatcher)
        : this(dispatcher, new State())
    {
    }

    private PhotinoBlazorSynchronizationContext(IPhotinoUiDispatcher dispatcher, State state)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(state);

        _dispatcher = dispatcher;
        _state = state;
    }

    private readonly State _state;

    public event UnhandledExceptionEventHandler? UnhandledException;

    public Task InvokeAsync(Action action)
    {
        var completion = new PhotinoSynchronizationTaskCompletionSource<Action>(action);
        ExecuteSynchronouslyIfPossible(static state =>
        {
            var completion = (PhotinoSynchronizationTaskCompletionSource<Action>)state!;
            try
            {
                completion.Callback();
                completion.SetResult();
            }
            catch (OperationCanceledException)
            {
                completion.SetCanceled();
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        }, completion);

        return completion.Task;
    }

    public Task InvokeAsync(Func<Task> asyncAction)
    {
        var completion = new PhotinoSynchronizationTaskCompletionSource<Func<Task>>(asyncAction);
        ExecuteSynchronouslyIfPossible(static state =>
        {
            var completion = (PhotinoSynchronizationTaskCompletionSource<Func<Task>>)state!;
            try
            {
                var task = completion.Callback();

                if (task.IsCompleted)
                {
                    task.GetAwaiter().GetResult();
                    completion.SetResult();
                    return;
                }

                _ = CompleteAsyncOperationAsync(task, completion);
            }
            catch (OperationCanceledException)
            {
                completion.SetCanceled();
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        }, completion);

        return completion.Task;
    }

    public Task<TResult> InvokeAsync<TResult>(Func<TResult> function)
    {
        var completion = new PhotinoSynchronizationTaskCompletionSource<Func<TResult>, TResult>(function);
        ExecuteSynchronouslyIfPossible(static state =>
        {
            var completion = (PhotinoSynchronizationTaskCompletionSource<Func<TResult>, TResult>)state!;
            try
            {
                var result = completion.Callback();
                completion.SetResult(result);
            }
            catch (OperationCanceledException)
            {
                completion.SetCanceled();
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        }, completion);

        return completion.Task;
    }

    public Task<TResult> InvokeAsync<TResult>(Func<Task<TResult>> asyncFunction)
    {
        var completion = new PhotinoSynchronizationTaskCompletionSource<Func<Task<TResult>>, TResult>(asyncFunction);
        ExecuteSynchronouslyIfPossible(static state =>
        {
            var completion = (PhotinoSynchronizationTaskCompletionSource<Func<Task<TResult>>, TResult>)state!;
            try
            {
                var task = completion.Callback();

                if (task.IsCompleted)
                {
                    var result = task.GetAwaiter().GetResult();
                    completion.SetResult(result);
                    return;
                }

                _ = CompleteAsyncOperationAsync(task, completion);
            }
            catch (OperationCanceledException)
            {
                completion.SetCanceled();
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        }, completion);

        return completion.Task;
    }

    // Runs the callback asynchronously.
    //
    // NOTE: this must always run async. It's not legal here to execute the work item synchronously.
    public override void Post(SendOrPostCallback d, object? state)
    {
        lock (_state.Lock)
        {
            _state.Task = Enqueue(_state.Task, d, state, forceAsync: true);
        }
    }

    // Runs the callback synchronously.
    public override void Send(SendOrPostCallback d, object? state)
    {
        var executionContext = CaptureExecutionContext();
        Task antecedent;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_state.Lock)
        {
            antecedent = _state.Task;
            _state.Task = completion.Task;
        }

        // We have to block. That's the contract of Send - we don't expect this to be used
        // in many scenarios in Components.
        //
        // Using Wait here is ok because the antecedent task will never throw.
        antecedent.Wait();

        ExecuteSynchronously(executionContext, completion, d, state);
    }

    // shallow copy
    public override SynchronizationContext CreateCopy()
    {
        return new PhotinoBlazorSynchronizationContext(_dispatcher, _state);
    }

    // Runs the callback synchronously when the context is idle; otherwise, queues it
    // after the current operation.
    private void ExecuteSynchronouslyIfPossible(SendOrPostCallback d, object? state)
    {
        TaskCompletionSource completion;

        lock (_state.Lock)
        {
            if (!_state.Task.IsCompleted)
            {
                _state.Task = Enqueue(_state.Task, d, state);
                return;
            }

            // We can execute this synchronously because nothing is currently running or queued.
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _state.Task = completion.Task;
        }

        ExecuteSynchronously(CaptureExecutionContext(), completion, d, state);
    }

    private Task Enqueue(Task antecedent, SendOrPostCallback d, object? state, bool forceAsync = false)
    {
        // If we get here, it means that a callback is being explicitly queued. Let's instead add it to the queue and yield.
        //
        // We use our own queue here to maintain the execution order of the callbacks scheduled here. Also,
        // we need a queue rather than just scheduling an item in the thread pool - those items would immediately
        // block and hurt scalability.
        //
        // We need to capture the execution context so we can restore it later. This code is similar to
        // the call path of ThreadPool.QueueUserWorkItem and System.Threading.QueueUserWorkItemCallback.
        var executionContext = CaptureExecutionContext();

        var flags = forceAsync ? TaskContinuationOptions.RunContinuationsAsynchronously : TaskContinuationOptions.None;
        return antecedent.ContinueWith(s_backgroundWorkThunk, new WorkItem(
            SynchronizationContext: this,
            ExecutionContext: executionContext,
            Callback: d,
            State: state
        ), CancellationToken.None, flags, TaskScheduler.Default);
    }

    private void ExecuteSynchronously(ExecutionContext? executionContext, TaskCompletionSource? completion, SendOrPostCallback callback, object? state)
    {
        if (_dispatcher.CheckAccess())
        {
            ExecuteSynchronouslyCore(completion, callback, state);
            return;
        }

        var execution = new ExecutionState(this, executionContext, completion, callback, state);

        // Anything run on the sync context should be dispatched through Photino when
        // dispatch is available, so native window/WebView access stays on the dispatcher thread.
        if (!_dispatcher.TryInvoke(static value => ((ExecutionState)value!).Execute(), execution))
            execution.Execute();
    }

    private void ExecuteSynchronouslyCore(TaskCompletionSource? completion, SendOrPostCallback callback, object? state)
    {
        var original = Current;
        try
        {
            var busyCount = Interlocked.Increment(ref _state.BusyCount);
            Debug.Assert(busyCount == 1, $"Executing callback. BusyCount: {busyCount}");

            SetSynchronizationContext(this);
            callback(state);
        }
        finally
        {
            SetSynchronizationContext(original);

            var busyCount = Interlocked.Decrement(ref _state.BusyCount);
            Debug.Assert(busyCount == 0, $"Finished executing callback. BusyCount: {busyCount}");

            completion?.SetResult();
        }
    }

    private void ExecuteBackground(WorkItem item)
    {
        try
        {
            ExecuteSynchronously(item.ExecutionContext, null, item.Callback, item.State);
        }
        catch (Exception ex)
        {
            DispatchException(ex);
        }
    }

    // Observes the asynchronous callback after its synchronous portion has left the
    // synchronization context queue and propagates its completion to the caller.
    private static async Task CompleteAsyncOperationAsync(Task task, PhotinoSynchronizationTaskCompletionSource<Func<Task>> completion)
    {
        try
        {
            await task.ConfigureAwait(false);
            completion.SetResult();
        }
        catch (OperationCanceledException)
        {
            completion.SetCanceled();
        }
        catch (Exception exception)
        {
            completion.SetException(exception);
        }
    }

    private static async Task CompleteAsyncOperationAsync<TResult>(Task<TResult> task, PhotinoSynchronizationTaskCompletionSource<Func<Task<TResult>>, TResult> completion)
    {
        try
        {
            var result = await task.ConfigureAwait(false);
            completion.SetResult(result);
        }
        catch (OperationCanceledException)
        {
            completion.SetCanceled();
        }
        catch (Exception exception)
        {
            completion.SetException(exception);
        }
    }

    private void DispatchException(Exception ex)
    {
        UnhandledException?.Invoke(this, new UnhandledExceptionEventArgs(ex, isTerminating: false));
    }

    private sealed class State
    {
        internal int BusyCount;
        private bool IsBusy => Volatile.Read(ref BusyCount) > 0; // Just for debugging
#if NET9_0_OR_GREATER
        public readonly Lock Lock = new();
#else
        public readonly object Lock = new();
#endif
        public Task Task = Task.CompletedTask;

        public override string ToString()
        {
            return $"{{ Busy: {IsBusy}, Pending Task: {Task} }}";
        }
    }

    private record WorkItem(
        PhotinoBlazorSynchronizationContext SynchronizationContext,
        ExecutionContext? ExecutionContext,
        SendOrPostCallback Callback,
        object? State);

    private sealed class ExecutionState(
        PhotinoBlazorSynchronizationContext synchronizationContext,
        ExecutionContext? executionContext,
        TaskCompletionSource? completion,
        SendOrPostCallback callback,
        object? state)
    {
        private static readonly ContextCallback s_executeCore = static value =>
        {
            ((ExecutionState)value!).ExecuteCore();
        };

        public void Execute()
        {
            if (executionContext is null)
            {
                ExecuteCore();
                return;
            }

            ExecutionContext.Run(executionContext, s_executeCore, this);
        }

        private void ExecuteCore()
        {
            synchronizationContext.ExecuteSynchronouslyCore(completion, callback, state);
        }
    }

    private static ExecutionContext? CaptureExecutionContext()
    {
        return ExecutionContext.IsFlowSuppressed() ? null : ExecutionContext.Capture();
    }

    private sealed class PhotinoSynchronizationTaskCompletionSource<TCallback>(TCallback callback)
        : TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
    {
        public TCallback Callback { get; } = callback;
    }

    private sealed class PhotinoSynchronizationTaskCompletionSource<TCallback, TResult>(TCallback callback)
        : TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously)
    {
        public TCallback Callback { get; } = callback;
    }
}