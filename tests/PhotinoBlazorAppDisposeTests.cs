using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Photino.Blazor;

namespace PhotinoX.Blazor.Tests;

[TestClass]
[DoNotParallelize]
public sealed class PhotinoBlazorAppDisposeTests
{
    [TestMethod]
    public async Task DisposeAsync_AwaitsWindowDisposalWithoutBlockingBeforeDisposeCallback()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var windowServiceDisposalCount = 0;
        var beforeDisposeCount = 0;

        var host = BlazorAppTestHost.Create(builder =>
        {
            builder.RootComponents.Add<TestComponent>("#app");
            builder.Services.AddScoped(_ => new BlockingAsyncDisposable(
                gate.Task,
                started,
                () => Interlocked.Increment(ref windowServiceDisposalCount)));
            builder.ConfigureBeforeDispose(_ => beforeDisposeCount++);
        });

        Task? disposeTask = null;

        try
        {
            _ = host.App.MainBlazorWindow.WindowServices.GetRequiredService<BlockingAsyncDisposable>();

            disposeTask = host.App.DisposeAsync().AsTask();

            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.IsFalse(disposeTask.IsCompleted);
            Assert.AreEqual(1, beforeDisposeCount);

            gate.SetResult();
            await disposeTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.AreEqual(1, windowServiceDisposalCount);
            Assert.AreEqual(1, beforeDisposeCount);
        }
        finally
        {
            gate.TrySetResult();

            if (disposeTask is not null)
            {
                try
                {
                    await disposeTask.ConfigureAwait(false);
                }
                catch
                {
                }
            }

            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    [TestMethod]
    public async Task DisposeAsync_ConcurrentCallersShareInFlightDisposal()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var windowServiceDisposalCount = 0;

        var host = CreateHostWithBlockingWindowService(
            gate.Task,
            started,
            () => Interlocked.Increment(ref windowServiceDisposalCount));

        Task? first = null;
        Task? second = null;

        try
        {
            _ = host.App.MainBlazorWindow.WindowServices.GetRequiredService<BlockingAsyncDisposable>();

            first = host.App.DisposeAsync().AsTask();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            second = host.App.DisposeAsync().AsTask();

            Assert.AreSame(first, second);
            Assert.IsFalse(first.IsCompleted);

            gate.SetResult();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.AreEqual(1, windowServiceDisposalCount);
        }
        finally
        {
            gate.TrySetResult();

            if (first is not null || second is not null)
            {
                try
                {
                    await Task.WhenAll(first ?? Task.CompletedTask, second ?? Task.CompletedTask).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    [TestMethod]
    public async Task DisposeAsync_WaitsForInFlightSynchronousDisposal()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var windowServiceDisposalCount = 0;

        var host = CreateHostWithBlockingWindowService(
            gate.Task,
            started,
            () => Interlocked.Increment(ref windowServiceDisposalCount));

        Task? syncDisposeTask = null;
        Task? asyncDisposeTask = null;

        try
        {
            _ = host.App.MainBlazorWindow.WindowServices.GetRequiredService<BlockingAsyncDisposable>();

            syncDisposeTask = Task.Run(host.App.Dispose);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            asyncDisposeTask = host.App.DisposeAsync().AsTask();

            Assert.IsFalse(syncDisposeTask.IsCompleted);
            Assert.IsFalse(asyncDisposeTask.IsCompleted);

            gate.SetResult();
            await Task.WhenAll(syncDisposeTask, asyncDisposeTask).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.AreEqual(1, windowServiceDisposalCount);
        }
        finally
        {
            gate.TrySetResult();

            if (syncDisposeTask is not null || asyncDisposeTask is not null)
            {
                try
                {
                    await Task.WhenAll(syncDisposeTask ?? Task.CompletedTask, asyncDisposeTask ?? Task.CompletedTask).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    [TestMethod]
    public async Task Dispose_WaitsForInFlightAsyncDisposal()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var windowServiceDisposalCount = 0;

        var host = CreateHostWithBlockingWindowService(
            gate.Task,
            started,
            () => Interlocked.Increment(ref windowServiceDisposalCount));

        Task? asyncDisposeTask = null;
        Task? syncDisposeTask = null;

        try
        {
            _ = host.App.MainBlazorWindow.WindowServices.GetRequiredService<BlockingAsyncDisposable>();

            asyncDisposeTask = host.App.DisposeAsync().AsTask();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            syncDisposeTask = Task.Run(host.App.Dispose);
            await Task.Delay(100);

            Assert.IsFalse(asyncDisposeTask.IsCompleted);
            Assert.IsFalse(syncDisposeTask.IsCompleted);

            gate.SetResult();
            await Task.WhenAll(asyncDisposeTask, syncDisposeTask).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.AreEqual(1, windowServiceDisposalCount);
        }
        finally
        {
            gate.TrySetResult();

            if (asyncDisposeTask is not null || syncDisposeTask is not null)
            {
                try
                {
                    await Task.WhenAll(asyncDisposeTask ?? Task.CompletedTask, syncDisposeTask ?? Task.CompletedTask).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    [TestMethod]
    public async Task DisposeWindows_ConcurrentCallersWaitForSameInFlightDisposal()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var windowServiceDisposalCount = 0;

        var host = BlazorAppTestHost.Create(builder =>
        {
            builder.RootComponents.Add<TestComponent>("#app");
            builder.Services.AddScoped(_ => new BlockingAsyncDisposable(
                gate.Task,
                started,
                () => Interlocked.Increment(ref windowServiceDisposalCount)));
        });

        Task? first = null;
        Task? second = null;

        try
        {
            _ = host.App.MainBlazorWindow.WindowServices.GetRequiredService<BlockingAsyncDisposable>();

            first = Task.Run(host.App.DisposeWindows);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            second = Task.Run(host.App.DisposeWindows);
            await Task.Delay(100);

            Assert.IsFalse(first.IsCompleted);
            Assert.IsFalse(second.IsCompleted);

            gate.SetResult();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.AreEqual(1, windowServiceDisposalCount);
        }
        finally
        {
            gate.TrySetResult();

            if (first is not null || second is not null)
            {
                try
                {
                    await Task.WhenAll(first ?? Task.CompletedTask, second ?? Task.CompletedTask).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    [TestMethod]
    public async Task Dispose_FirstSynchronousCallPropagatesDisposalException()
    {
        var expected = new InvalidOperationException("Disposal failed.");
        var host = BlazorAppTestHost.Create(builder =>
        {
            builder.RootComponents.Add<TestComponent>("#app");
            builder.ConfigureBeforeDispose(_ => throw expected);
        });

        try
        {
            var exception = Assert.ThrowsExactly<InvalidOperationException>(() => host.App.Dispose());
            Assert.AreSame(expected, exception);

            await Assert.ThrowsAsync<InvalidOperationException>(() => host.App.DisposeAsync().AsTask());
        }
        finally
        {
            try
            {
                await host.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    [TestMethod]
    public async Task CreateWindow_ConfigureFailure_DoesNotTrackWindow()
    {
        await using var host = BlazorAppTestHost.Create(builder => builder.RootComponents.Add<TestComponent>("#app"));
        var initialCount = host.App.BlazorWindowCount;

        var exception = Assert.ThrowsExactly<InvalidOperationException>(
            () => host.App.CreateWindow(configure: _ => throw new InvalidOperationException("Configure failed.")));

        Assert.AreEqual("Configure failed.", exception.Message);
        Assert.AreEqual(initialCount, host.App.BlazorWindowCount);
    }

    [TestMethod]
    public async Task DisposeAsync_OrdersBeforeDisposeWindowServicesAndApplicationServices()
    {
        var events = new List<string>();

        var host = BlazorAppTestHost.Create(builder =>
        {
            builder.RootComponents.Add<TestComponent>("#app");
            builder.Services.AddScoped(_ => new TrackedWindowDisposable(() => events.Add("WindowServiceDisposed")));
            builder.Services.AddSingleton(_ => new TrackedApplicationDisposable(() => events.Add("ApplicationServiceDisposed")));
            builder.ConfigureBeforeDispose(_ => events.Add("BeforeDispose"));
        });

        try
        {
            _ = host.App.MainBlazorWindow.WindowServices.GetRequiredService<TrackedWindowDisposable>();
            _ = host.App.Services.GetRequiredService<TrackedApplicationDisposable>();

            await host.App.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.AreSequenceEqual(
                [
                    "BeforeDispose",
                    "WindowServiceDisposed",
                    "ApplicationServiceDisposed"
                ],
                events);
        }
        finally
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    [TestMethod]
    public async Task Run_ConcurrentWithDisposeAsync_DoesNotStartAfterDisposalBegins()
    {
        var enteredBeforeDispose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var host = BlazorAppTestHost.Create(builder =>
        {
            builder.RootComponents.Add<TestComponent>("#app");
            builder.ConfigureBeforeDispose(_ =>
            {
                enteredBeforeDispose.TrySetResult();
                release.Task.GetAwaiter().GetResult();
            });
        });

        Task? disposeTask = null;

        try
        {
            disposeTask = Task.Run(() => host.App.DisposeAsync().AsTask());
            await enteredBeforeDispose.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Disposal has begun and is blocked in the callback: starting the message loop must be rejected
            // instead of racing with the transition to the disposing state.
            var exception = Assert.ThrowsExactly<ObjectDisposedException>(() => host.App.Run());
            Assert.AreEqual(typeof(PhotinoBlazorApp).FullName, exception.ObjectName);
            Assert.IsFalse(host.App.IsRunning);
        }
        finally
        {
            release.TrySetResult();

            if (disposeTask is not null)
            {
                try
                {
                    await disposeTask.ConfigureAwait(false);
                }
                catch
                {
                }
            }

            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    [TestMethod]
    public async Task Dispose_WhileRunning_ThrowsWithoutChangingState()
    {
        await using var host = BlazorAppTestHost.Create(builder => builder.RootComponents.Add<TestComponent>("#app"));

        host.App.TryBeginRun();

        try
        {
            var syncException = Assert.ThrowsExactly<InvalidOperationException>(() => host.App.Dispose());
            Assert.AreEqual("The PhotinoBlazorApp cannot be disposed while it is running.", syncException.Message);

            var asyncException = await Assert.ThrowsAsync<InvalidOperationException>(
                () => host.App.DisposeAsync().AsTask());
            Assert.AreEqual("The PhotinoBlazorApp cannot be disposed while it is running.", asyncException.Message);
        }
        finally
        {
            host.App.EndRun();
        }

        // The rejected disposal must not poison the application: disposal still succeeds after the run loop exits.
        await host.App.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public async Task BeforeDispose_ConcurrentUnderlyingAppDisposal_InvokedOnce()
    {
        var enteredBeforeDispose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var beforeDisposeCount = 0;

        var host = BlazorAppTestHost.Create(builder =>
        {
            builder.RootComponents.Add<TestComponent>("#app");
            builder.ConfigureBeforeDispose(_ =>
            {
                Interlocked.Increment(ref beforeDisposeCount);
                enteredBeforeDispose.TrySetResult();
                release.Task.GetAwaiter().GetResult();
            });
        });

        Task? asyncDisposeTask = null;
        Task? underlyingDisposeTask = null;

        try
        {
            asyncDisposeTask = Task.Run(() => host.App.DisposeAsync().AsTask());
            await enteredBeforeDispose.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Disposing the underlying PhotinoApp directly runs its before-dispose hook. The hook must wait for
            // the Blazor cleanup already in progress instead of invoking the Blazor callbacks a second time.
            var underlyingApp = host.App.UnderlyingApp;
            underlyingDisposeTask = Task.Run(underlyingApp.Dispose);
            await Task.Delay(100);

            Assert.AreEqual(1, beforeDisposeCount);
            Assert.IsFalse(underlyingDisposeTask.IsCompleted);

            release.SetResult();
            await Task.WhenAll(asyncDisposeTask, underlyingDisposeTask).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.AreEqual(1, beforeDisposeCount);
        }
        finally
        {
            release.TrySetResult();

            if (asyncDisposeTask is not null)
            {
                try
                {
                    await asyncDisposeTask.ConfigureAwait(false);
                }
                catch
                {
                }
            }

            if (underlyingDisposeTask is not null)
            {
                try
                {
                    await underlyingDisposeTask.ConfigureAwait(false);
                }
                catch
                {
                }
            }

            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    [TestMethod]
    public async Task Dispose_WhenBlazorAndUnderlyingAppFail_ReportsBothFailures()
    {
        var blazorFailure = new InvalidOperationException("Blazor cleanup failed.");
        var appFailure = new InvalidOperationException("Application service disposal failed.");
        var host = BlazorAppTestHost.Create(builder =>
        {
            builder.RootComponents.Add<TestComponent>("#app");
            builder.Services.AddSingleton(_ => new FailingDisposable(appFailure));
            builder.ConfigureBeforeDispose(_ => throw blazorFailure);
        });

        try
        {
            _ = host.App.Services.GetRequiredService<FailingDisposable>();

            var exception = Assert.ThrowsExactly<AggregateException>(() => host.App.Dispose());

            Assert.AreEqual(2, exception.InnerExceptions.Count);
            Assert.AreSame(blazorFailure, exception.InnerExceptions[0]);
            Assert.AreSame(appFailure, exception.InnerExceptions[1]);
        }
        finally
        {
            await DisposeHostAfterFailureAsync(host).ConfigureAwait(false);
        }
    }

    [TestMethod]
    public async Task DisposeAsync_WhenBlazorAndUnderlyingAppFail_ReportsBothFailures()
    {
        var blazorFailure = new InvalidOperationException("Blazor cleanup failed.");
        var appFailure = new InvalidOperationException("Application service disposal failed.");
        var host = BlazorAppTestHost.Create(builder =>
        {
            builder.RootComponents.Add<TestComponent>("#app");
            builder.Services.AddSingleton(_ => new FailingAsyncDisposable(appFailure));
            builder.ConfigureBeforeDispose(_ => throw blazorFailure);
        });

        try
        {
            _ = host.App.Services.GetRequiredService<FailingAsyncDisposable>();

            var exception = await Assert.ThrowsAsync<AggregateException>(
                () => host.App.DisposeAsync().AsTask());

            Assert.AreEqual(2, exception.InnerExceptions.Count);
            Assert.AreSame(blazorFailure, exception.InnerExceptions[0]);
            Assert.AreSame(appFailure, exception.InnerExceptions[1]);
        }
        finally
        {
            await DisposeHostAfterFailureAsync(host).ConfigureAwait(false);
        }
    }

    private static async Task DisposeHostAfterFailureAsync(BlazorAppTestHost host)
    {
        try
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private sealed class FailingDisposable(Exception failure) : IDisposable
    {
        public void Dispose() => throw failure;
    }

    private sealed class FailingAsyncDisposable(Exception failure) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.FromException(failure);
    }

    private static BlazorAppTestHost CreateHostWithBlockingWindowService(Task gate, TaskCompletionSource started, Action onDispose)
    {
        return BlazorAppTestHost.Create(builder =>
        {
            builder.RootComponents.Add<TestComponent>("#app");
            builder.Services.AddScoped(_ => new BlockingAsyncDisposable(gate, started, onDispose));
        });
    }

    private sealed class BlockingAsyncDisposable(Task gate, TaskCompletionSource started, Action onDispose) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            started.TrySetResult();
            await gate.ConfigureAwait(false);
            onDispose();
        }
    }

    private sealed class TrackedWindowDisposable(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private sealed class TrackedApplicationDisposable(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private sealed class TestComponent : ComponentBase;
}
