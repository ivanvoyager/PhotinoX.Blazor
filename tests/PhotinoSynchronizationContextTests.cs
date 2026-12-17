using Photino.Blazor;
using Photino.NET;

using PhotinoBlazorSynchronizationContext = Photino.Blazor.PhotinoSynchronizationContext;

namespace PhotinoX.Blazor.Tests;

[TestClass]
public sealed class PhotinoSynchronizationContextTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(5);

    [TestMethod]
    public async Task InvokeAsync_AsyncActionWithYield_Completes()
    {
        var context = new PhotinoBlazorSynchronizationContext(new PhotinoDispatcher());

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
        var context = new PhotinoBlazorSynchronizationContext(new PhotinoDispatcher());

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
        var context = new PhotinoBlazorSynchronizationContext(new PhotinoDispatcher());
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
        var context = new PhotinoBlazorSynchronizationContext(new PhotinoDispatcher());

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
        var context = new PhotinoBlazorSynchronizationContext(new PhotinoDispatcher());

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
        var context = new PhotinoBlazorSynchronizationContext(new PhotinoDispatcher());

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
        var context = new PhotinoBlazorSynchronizationContext(new PhotinoDispatcher());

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
            var context = new PhotinoBlazorSynchronizationContext(new PhotinoDispatcher());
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
            var context = new PhotinoBlazorSynchronizationContext(new PhotinoDispatcher());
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
    public void InvokeWithoutSynchronizationContext_DoesNotCaptureAmbientContext()
    {
        var previous = SynchronizationContext.Current;
        var context = new CountingSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(context);

        try
        {
            PhotinoBlazorWindow.InvokeWithoutSynchronizationContext(static async () =>
            {
                await Task.Yield();
            }).AsTask().WaitAsync(s_timeout).GetAwaiter().GetResult();

            Assert.AreEqual(0, context.PostCount);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [TestMethod]
    public void CreateCopy_CheckAccess_UsesContextInstanceIdentity()
    {
        var dispatcher = new PhotinoDispatcher();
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

    private sealed class CountingSynchronizationContext : SynchronizationContext
    {
        public int PostCount;

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref PostCount);
            base.Post(d, state);
        }
    }
}