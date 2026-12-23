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
