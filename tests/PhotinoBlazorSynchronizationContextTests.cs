using System.Globalization;
using Photino.Blazor;
using Photino.NET;

namespace PhotinoX.Blazor.Tests;

[TestClass]
public sealed class PhotinoBlazorSynchronizationContextTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(5);

    [TestMethod]
    public async Task InvokeAsync_AsyncActionWithYield_Completes()
    {
        var context = CreateContext();

        var callbackStarted = false;
        var callbackCompleted = false;

        await context.InvokeAsync(async () =>
        {
            callbackStarted = true;

            await Task.Yield();

            callbackCompleted = true;
        }).WaitAsync(s_timeout);

        Assert.IsTrue(callbackStarted);
        Assert.IsTrue(callbackCompleted);
    }

    [TestMethod]
    public async Task InvokeAsync_AsyncFunctionWithYield_ReturnsResult()
    {
        var context = CreateContext();

        var result = await context.InvokeAsync(async () =>
        {
            await Task.Yield();
            return 42;
        }).WaitAsync(s_timeout);

        Assert.AreEqual(42, result);
    }

    [TestMethod]
    public async Task InvokeAsync_AsyncContinuation_IsSerializedWithQueuedWork()
    {
        var context = CreateContext();
        var executionOrder = new List<string>();

        var firstTask = context.InvokeAsync(async () =>
        {
            executionOrder.Add("first-start");

            await Task.Yield();

            executionOrder.Add("first-complete");
        });

        var secondTask = context.InvokeAsync(() =>
        {
            executionOrder.Add("second");
        });

        await Task.WhenAll(firstTask, secondTask).WaitAsync(s_timeout);

        Assert.AreSequenceEqual(
            [
                "first-start",
                "first-complete",
                "second"
            ],
            executionOrder);
    }

    [TestMethod]
    public async Task InvokeAsync_ExceptionAfterYield_FaultsReturnedTask()
    {
        var context = CreateContext();

        var task = context.InvokeAsync(async () =>
        {
            await Task.Yield();
            throw new InvalidOperationException("Expected test exception.");
        });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await task.WaitAsync(s_timeout));

        Assert.AreEqual("Expected test exception.", exception.Message);
        Assert.IsTrue(task.IsFaulted);
    }

    [TestMethod]
    public async Task InvokeAsync_CancellationAfterYield_CancelsReturnedTask()
    {
        var context = CreateContext();

        using var cancellationTokenSource = new CancellationTokenSource();
        var token = cancellationTokenSource.Token;
        cancellationTokenSource.Cancel();

        var task = context.InvokeAsync(async () =>
        {
            await Task.Yield();
            token.ThrowIfCancellationRequested();
        });

        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await task.WaitAsync(s_timeout));

        Assert.IsTrue(task.IsCanceled);
    }

    [TestMethod]
    public async Task InvokeAsync_SynchronouslyCompletedTask_Completes()
    {
        var context = CreateContext();

        var callbackInvoked = false;

        var task = context.InvokeAsync(() =>
        {
            callbackInvoked = true;
            return Task.CompletedTask;
        });

        await task.WaitAsync(s_timeout);

        Assert.IsTrue(callbackInvoked);
        Assert.IsTrue(task.IsCompletedSuccessfully);
    }

    [TestMethod]
    public async Task InvokeAsync_SynchronouslyCompletedFunction_ReturnsResult()
    {
        var context = CreateContext();

        var task = context.InvokeAsync(() => Task.FromResult(42));

        var result = await task.WaitAsync(s_timeout);

        Assert.AreEqual(42, result);
        Assert.IsTrue(task.IsCompletedSuccessfully);
    }

    [TestMethod]
    public void InvokeAsync_RestoresPreviousSynchronizationContext()
    {
        var previous = SynchronizationContext.Current;
        var baseContext = new SynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(baseContext);

        try
        {
            var context = CreateContext();
            SynchronizationContext? observed = null;

            context.InvokeAsync(() => observed = SynchronizationContext.Current).GetAwaiter().GetResult();

            Assert.AreSame(context, observed);
            Assert.AreSame(baseContext, SynchronizationContext.Current);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [TestMethod]
    public void InvokeAsync_AsyncContinuation_IsNestedInBaseContext()
    {
        var previous = SynchronizationContext.Current;
        var baseContext = new SynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(baseContext);

        try
        {
            var context = CreateContext();
            SynchronizationContext? startup = null;
            SynchronizationContext? afterYield = null;

            context.InvokeAsync(async () =>
            {
                startup = SynchronizationContext.Current;
                await Task.Yield();
                afterYield = SynchronizationContext.Current;
            }).GetAwaiter().GetResult();

            Assert.AreSame(context, startup);
            Assert.AreSame(context, afterYield);
            Assert.AreSame(baseContext, SynchronizationContext.Current);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [TestMethod]
    public void InvokeAsync_FuncTask_UsesContextInsteadOfAmbientContext()
    {
        var previous = SynchronizationContext.Current;
        var ambient = new CountingSynchronizationContext();
        var target = new PhotinoBlazorSynchronizationContext(new RejectingUiDispatcher());
        SynchronizationContext.SetSynchronizationContext(ambient);

        try
        {
            SynchronizationContext? startup = null;
            SynchronizationContext? afterYield = null;

            var operation = target.InvokeAsync(async () =>
            {
                startup = SynchronizationContext.Current;
                await Task.Yield();
                afterYield = SynchronizationContext.Current;
            });

            Assert.AreSame(ambient, SynchronizationContext.Current);

            operation.WaitAsync(s_timeout).GetAwaiter().GetResult();

            Assert.AreSame(target, startup);
            Assert.AreSame(target, afterYield);
            Assert.AreEqual(0, ambient.PostCount);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [TestMethod]
    public void CreateCopy_CheckAccess_UsesContextInstanceIdentity()
    {
        var dispatcher = new PhotinoUiDispatcher(new PhotinoDispatcher());
        var context = new PhotinoBlazorSynchronizationContext(dispatcher);
        var rendererDispatcher = new PhotinoBlazorDispatcher(context);
        var copy = (PhotinoBlazorSynchronizationContext)context.CreateCopy();

        bool originalAccess = false;
        bool copyAccess = true;

        context.InvokeAsync(() => originalAccess = rendererDispatcher.CheckAccess()).GetAwaiter().GetResult();
        copy.InvokeAsync(() => copyAccess = rendererDispatcher.CheckAccess()).GetAwaiter().GetResult();

        Assert.IsTrue(originalAccess);
        // Open question for 5.7.0: this pins the current identity check behaviour.
        Assert.IsFalse(copyAccess);
    }

    [TestMethod]
    public async Task InvokeAsync_FromBackgroundThread_PreservesExecutionContext()
    {
        using var uiDispatcher = new TestUiDispatcher();
        var context = new PhotinoBlazorSynchronizationContext(uiDispatcher);
        var asyncLocal = new AsyncLocal<string?>();
        string? observedValue = null;
        CultureInfo? observedCulture = null;

        await Task.Run(async () =>
        {
            asyncLocal.Value = "background";
            CultureInfo.CurrentCulture = new CultureInfo("fr-FR");

            await context.InvokeAsync(() =>
            {
                observedValue = asyncLocal.Value;
                observedCulture = CultureInfo.CurrentCulture;
            });
        }).WaitAsync(s_timeout);

        Assert.AreEqual("background", observedValue);
        Assert.AreEqual("fr-FR", observedCulture?.Name);
    }

    [TestMethod]
    public async Task InvokeAsync_AfterAwait_PreservesExecutionContext()
    {
        using var uiDispatcher = new TestUiDispatcher();
        var context = new PhotinoBlazorSynchronizationContext(uiDispatcher);
        var asyncLocal = new AsyncLocal<string?>();
        var observedValues = new List<string?>();

        await Task.Run(async () =>
        {
            await context.InvokeAsync(async () =>
            {
                asyncLocal.Value = "before-await";
                observedValues.Add(asyncLocal.Value);

                await Task.Yield();

                observedValues.Add(asyncLocal.Value);
            });
        }).WaitAsync(s_timeout);

        Assert.AreSequenceEqual(
            [
                "before-await",
                "before-await"
            ],
            observedValues);
    }

    [TestMethod]
    public async Task Post_FromBackgroundThread_PreservesExecutionContext()
    {
        using var uiDispatcher = new TestUiDispatcher();
        var context = new PhotinoBlazorSynchronizationContext(uiDispatcher);
        var asyncLocal = new AsyncLocal<string?>();
        string? observedValue = null;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await Task.Run(() =>
        {
            asyncLocal.Value = "posted";
            context.Post(_ =>
            {
                observedValue = asyncLocal.Value;
                completed.TrySetResult();
            }, null);
        }).WaitAsync(s_timeout);

        await completed.Task.WaitAsync(s_timeout);

        Assert.AreEqual("posted", observedValue);
    }

    [TestMethod]
    public async Task InvokeAsync_FromBackgroundThread_PreservesQueuedOrder()
    {
        using var uiDispatcher = new TestUiDispatcher();
        var context = new PhotinoBlazorSynchronizationContext(uiDispatcher);
        var executionOrder = new List<string>();

        await Task.Run(async () =>
        {
            var first = context.InvokeAsync(async () =>
            {
                executionOrder.Add("first-start");

                await Task.Yield();

                executionOrder.Add("first-complete");
            });

            var second = context.InvokeAsync(() =>
            {
                executionOrder.Add("second");
            });

            await Task.WhenAll(first, second);
        }).WaitAsync(s_timeout);

        Assert.AreSequenceEqual(
            [
                "first-start",
                "first-complete",
                "second"
            ],
            executionOrder);
    }

    [TestMethod]
    public async Task InlineInvokeAsync_OnUiThread_PreservesCurrentContextAndQueuedCallbackIsIsolated()
    {
        using var uiDispatcher = new TestUiDispatcher();
        var context = new PhotinoBlazorSynchronizationContext(uiDispatcher);
        var asyncLocal = new AsyncLocal<string?>();
        string? inlineObserved = null;
        string? afterInline = null;
        string? queuedObserved = null;
        var queuedCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        uiDispatcher.TryInvoke<object?>(
            _ =>
            {
                asyncLocal.Value = "ui";

                context.InvokeAsync(() =>
                {
                    inlineObserved = asyncLocal.Value;
                    asyncLocal.Value = "inline-change";
                }).GetAwaiter().GetResult();

                afterInline = asyncLocal.Value;
            },
            null);

        await Task.Run(() =>
        {
            asyncLocal.Value = "queued";
            context.Post(_ =>
            {
                queuedObserved = asyncLocal.Value;
                queuedCompleted.TrySetResult();
            }, null);
        }).WaitAsync(s_timeout);

        await queuedCompleted.Task.WaitAsync(s_timeout);

        Assert.AreEqual("ui", inlineObserved);
        Assert.AreEqual("inline-change", afterInline);
        Assert.AreEqual("queued", queuedObserved);
    }

    [TestMethod]
    public async Task InvokeAsync_CallbackExecutionContextDoesNotLeakToLaterCallbacks()
    {
        using var uiDispatcher = new TestUiDispatcher();
        var context = new PhotinoBlazorSynchronizationContext(uiDispatcher);
        var asyncLocal = new AsyncLocal<string?>();
        string? secondValue = "not-run";

        await context.InvokeAsync(() => asyncLocal.Value = "first");
        await context.InvokeAsync(() => secondValue = asyncLocal.Value);

        Assert.IsNull(secondValue);
    }

    [TestMethod]
    public async Task Post_WhenDispatcherUnavailable_FallsBackAndPreservesOrderAndContext()
    {
        var context = new PhotinoBlazorSynchronizationContext(new RejectingUiDispatcher());
        var asyncLocal = new AsyncLocal<string?>();
        var observed = new List<string>();
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await Task.Run(() =>
        {
            asyncLocal.Value = "fallback";
            context.Post(_ => observed.Add($"first:{asyncLocal.Value}"), null);
            context.Post(_ => observed.Add($"second:{asyncLocal.Value}"), null);
            context.Post(_ =>
            {
                observed.Add($"third:{asyncLocal.Value}");
                completed.TrySetResult();
            }, null);
        }).WaitAsync(s_timeout);

        await completed.Task.WaitAsync(s_timeout);

        Assert.AreSequenceEqual(
            [
                "first:fallback",
                "second:fallback",
                "third:fallback"
            ],
            observed);
    }

    [TestMethod]
    public async Task InvokeAsync_WhenDispatcherUnavailable_ExecutesOnCallingThread()
    {
        var context = new PhotinoBlazorSynchronizationContext(new RejectingUiDispatcher());
        var asyncLocal = new AsyncLocal<string?>();
        var callerThread = -1;
        var callbackThread = -1;
        SynchronizationContext? observedContext = null;
        string? observedValue = null;

        await Task.Run(async () =>
        {
            callerThread = Environment.CurrentManagedThreadId;
            asyncLocal.Value = "fallback";
            await context.InvokeAsync(() =>
            {
                callbackThread = Environment.CurrentManagedThreadId;
                observedContext = SynchronizationContext.Current;
                observedValue = asyncLocal.Value;
            });
        }).WaitAsync(s_timeout);

        // With native dispatch unavailable the context runs the work item on the calling thread,
        // preserving serialization and ExecutionContext but not UI-thread affinity.
        Assert.AreEqual(callerThread, callbackThread);
        Assert.AreSame(context, observedContext);
        Assert.AreEqual("fallback", observedValue);
    }

    [TestMethod]
    public async Task PhotinoBlazorDispatcher_InvokeAsyncFromBackgroundThread_PreservesExecutionContext()
    {
        using var uiDispatcher = new TestUiDispatcher();
        var context = new PhotinoBlazorSynchronizationContext(uiDispatcher);
        var rendererDispatcher = new PhotinoBlazorDispatcher(context);
        var asyncLocal = new AsyncLocal<string?>();
        string? observedValue = null;

        await Task.Run(async () =>
        {
            asyncLocal.Value = "renderer";
            await rendererDispatcher.InvokeAsync(() => observedValue = asyncLocal.Value);
        }).WaitAsync(s_timeout);

        Assert.AreEqual("renderer", observedValue);
    }

    private static PhotinoBlazorSynchronizationContext CreateContext() =>
        new(new PhotinoUiDispatcher(new PhotinoDispatcher()));

    private sealed class CountingSynchronizationContext : SynchronizationContext
    {
        public int PostCount;

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref PostCount);
            base.Post(d, state);
        }
    }

    private sealed class RejectingUiDispatcher : IPhotinoUiDispatcher
    {
        public bool CheckAccess() => false;

        public bool TryInvoke<TState>(Action<TState> callback, TState state) => false;
    }
}
