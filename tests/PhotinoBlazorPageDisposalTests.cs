using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebView;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Photino.Blazor;

namespace PhotinoX.Blazor.Tests;

[TestClass]
[DoNotParallelize]
public sealed class PhotinoBlazorPageDisposalTests
{
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "AttachToPageAsync")]
    private static extern Task AttachToPageAsync(WebViewManager manager, string baseUrl, string startUrl);

    [TestMethod]
    public async Task WindowDispose_WhenComponentDisposeThrows_ReleasesPageScopeAndReportsFailure()
    {
        var log = new CapturingLoggerProvider();
        var pageServiceDisposeCount = 0;

        await using var host = CreateHost(log, () => Interlocked.Increment(ref pageServiceDisposeCount));
        var window = host.App.MainBlazorWindow;

        window.Start();
        await AttachPageAsync(window);

        var failure = await Assert.ThrowsAsync<IOException>(
            () => window.DisposeAsyncCore().WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.AreEqual("component failure", failure.Message);
        Assert.AreEqual(1, pageServiceDisposeCount);

        // The framework reports the component exception to the page first; the notification is logged
        // before the transport is touched and carries the exception text and stack trace.
        var notifications = Errors(log, "Unhandled exception in a Blazor component");
        Assert.AreEqual(1, notifications.Count);
        Assert.IsNull(notifications[0].Exception);
        StringAssert.Contains(notifications[0].Message, "component failure");

        // The failure is not swallowed: window disposal reports it with the original exception object.
        var disposalFailures = Errors(log, "Error disposing the Photino Blazor window.");
        Assert.AreEqual(1, disposalFailures.Count);
        Assert.AreSame(failure, disposalFailures[0].Exception);
    }

    [TestMethod]
    public async Task WindowServicesDispose_ReleasesPageScopeLeftByFailedRendererDisposal()
    {
        var log = new CapturingLoggerProvider();
        var pageServiceDisposeCount = 0;

        await using var host = CreateHost(log, () => Interlocked.Increment(ref pageServiceDisposeCount));
        var window = host.App.MainBlazorWindow;

        window.Start();
        await AttachPageAsync(window);

        // Disposing the WebView manager on the Blazor synchronization context is the path a real window
        // close takes: the renderer reports the component exception through the dispatcher, the frame
        // disposal throws, and the framework leaves the page service scope behind.
        var failure = await Assert.ThrowsAsync<IOException>(
            () => window.WebViewManager.Dispatcher.InvokeAsync(() => window.WebViewManager.DisposeAsync().AsTask()))
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual("component failure", failure.Message);
        Assert.AreEqual(0, pageServiceDisposeCount);

        await window.DisposeAsyncCore().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(1, pageServiceDisposeCount);

        var notifications = Errors(log, "Unhandled exception in a Blazor component");
        Assert.AreEqual(1, notifications.Count);
        StringAssert.Contains(notifications[0].Message, "component failure");
    }

    [TestMethod]
    public async Task WindowDispose_WhenSyncComponentDisposeThrows_ReleasesPageScopeAndReportsFailure()
    {
        var log = new CapturingLoggerProvider();
        var pageServiceDisposeCount = 0;

        await using var host = BlazorAppTestHost.Create(builder =>
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(log);
            builder.RootComponents.Add<FailingSyncComponent>("#app");
            builder.Services.AddScoped(_ => new TrackedAsyncDisposable(() => Interlocked.Increment(ref pageServiceDisposeCount)));
        });
        var window = host.App.MainBlazorWindow;

        window.Start();
        await AttachPageAsync(window);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => window.DisposeAsyncCore().WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.AreEqual("sync component failure", failure.Message);
        Assert.AreEqual(1, pageServiceDisposeCount);

        var notifications = Errors(log, "Unhandled exception in a Blazor component");
        Assert.AreEqual(1, notifications.Count);
        StringAssert.Contains(notifications[0].Message, "sync component failure");

        var disposalFailures = Errors(log, "Error disposing the Photino Blazor window.");
        Assert.AreEqual(1, disposalFailures.Count);
        Assert.AreSame(failure, disposalFailures[0].Exception);
    }

    [TestMethod]
    public async Task WindowDispose_WhenMultipleComponentsFail_ReportsAggregateAndReleasesPageScope()
    {
        var log = new CapturingLoggerProvider();
        var pageServiceDisposeCount = 0;

        await using var host = BlazorAppTestHost.Create(builder =>
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(log);
            builder.RootComponents.Add<FailingComponentA>("#app");
            builder.RootComponents.Add<FailingComponentB>("#other");
            builder.Services.AddScoped(_ => new TrackedAsyncDisposable(() => Interlocked.Increment(ref pageServiceDisposeCount)));
        });
        var window = host.App.MainBlazorWindow;

        window.Start();
        await AttachPageAsync(window);

        var failure = await Assert.ThrowsAsync<AggregateException>(
            () => window.DisposeAsyncCore().WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.AreEqual(2, failure.InnerExceptions.Count);
        Assert.AreEqual(1, pageServiceDisposeCount);

        var notifications = Errors(log, "Unhandled exception in a Blazor component");
        Assert.AreEqual(1, notifications.Count);
        StringAssert.Contains(notifications[0].Message, "Exceptions were encountered while disposing components.");

        var disposalFailures = Errors(log, "Error disposing the Photino Blazor window.");
        Assert.AreEqual(1, disposalFailures.Count);
        Assert.AreSame(failure, disposalFailures[0].Exception);
    }

    [TestMethod]
    public async Task WindowDispose_WithShortRendererDisposeTimeout_LogsTimeoutAndCompletes()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new CapturingLoggerProvider();

        await using var host = BlazorAppTestHost.Create(builder =>
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(log);
            builder.ConfigureBlazor(options => options.RendererDisposeTimeout = TimeSpan.FromMilliseconds(100));
            builder.RootComponents.Add<BlockingDisposeComponent>("#app");
            builder.Services.AddScoped(_ => new DisposeGate(gate.Task, started));
        });
        var window = host.App.MainBlazorWindow;

        window.Start();
        await AttachPageAsync(window);

        try
        {
            await window.DisposeAsyncCore().WaitAsync(TimeSpan.FromSeconds(5));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var timeouts = Warnings(log, "Timed out while disposing the Blazor renderer after");
            Assert.AreEqual(1, timeouts.Count);
        }
        finally
        {
            gate.TrySetResult();
        }
    }

    [TestMethod]
    public async Task WindowDispose_WithInfiniteRendererDisposeTimeout_WaitsForBlockingComponent()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new CapturingLoggerProvider();

        await using var host = BlazorAppTestHost.Create(builder =>
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(log);
            builder.ConfigureBlazor(options => options.RendererDisposeTimeout = Timeout.InfiniteTimeSpan);
            builder.RootComponents.Add<BlockingDisposeComponent>("#app");
            builder.Services.AddScoped(_ => new DisposeGate(gate.Task, started));
        });
        var window = host.App.MainBlazorWindow;

        window.Start();
        await AttachPageAsync(window);

        var disposeTask = window.DisposeAsyncCore();

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(disposeTask.IsCompleted);

        gate.SetResult();
        await disposeTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(0, Warnings(log, "Timed out while disposing the Blazor renderer").Count);
    }

    [TestMethod]
    public async Task DisposeAsync_WhenRendererAndServiceScopeDisposalFail_ReportsBothFailures()
    {
        var log = new CapturingLoggerProvider();

        await using var host = BlazorAppTestHost.Create(builder =>
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(log);
            builder.RootComponents.Add<FailingComponent>("#app");
            builder.Services.AddScoped(_ => new TrackedAsyncDisposable(static () => { }));
            builder.Services.AddScoped(_ => new ThrowingAsyncDisposable());
        });
        var window = host.App.MainBlazorWindow;

        window.Start();
        await AttachPageAsync(window);
        _ = window.WindowServices.GetRequiredService<ThrowingAsyncDisposable>();

        var failure = await Assert.ThrowsAsync<AggregateException>(
            () => window.DisposeAsyncCore().WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.AreEqual(2, failure.InnerExceptions.Count);
        Assert.IsInstanceOfType<IOException>(failure.InnerExceptions[0]);
        Assert.IsInstanceOfType<InvalidOperationException>(failure.InnerExceptions[1]);
        Assert.AreEqual("component failure", failure.InnerExceptions[0].Message);
        Assert.AreEqual("service disposal failed", failure.InnerExceptions[1].Message);

        var disposalFailures = Errors(log, "Error disposing the Photino Blazor window.");
        Assert.AreEqual(1, disposalFailures.Count);
        Assert.AreSame(failure, disposalFailures[0].Exception);
    }

    private static List<CapturedLogEntry> Errors(CapturingLoggerProvider log, string messagePart)
    {
        var matches = new List<CapturedLogEntry>();

        foreach (var entry in log.Entries)
        {
            if (entry.Level == LogLevel.Error && entry.Message.Contains(messagePart, StringComparison.Ordinal))
                matches.Add(entry);
        }

        return matches;
    }

    private static List<CapturedLogEntry> Warnings(CapturingLoggerProvider log, string messagePart)
    {
        var matches = new List<CapturedLogEntry>();

        foreach (var entry in log.Entries)
        {
            if (entry.Level == LogLevel.Warning && entry.Message.Contains(messagePart, StringComparison.Ordinal))
                matches.Add(entry);
        }

        return matches;
    }

    private static BlazorAppTestHost CreateHost(ILoggerProvider logProvider, Action onPageServiceDisposed)
    {
        return BlazorAppTestHost.Create(builder =>
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(logProvider);
            builder.RootComponents.Add<FailingComponent>("#app");
            builder.Services.AddScoped(_ => new TrackedAsyncDisposable(onPageServiceDisposed));
        });
    }

    private static Task AttachPageAsync(PhotinoBlazorWindow window)
    {
        var baseUrl = window.WebViewManager.AppOriginUri.ToString();

        // The renderer requires dispatcher access while the page attaches.
        return window.WebViewManager.Dispatcher.InvokeAsync(
            () => AttachToPageAsync(window.WebViewManager, baseUrl, baseUrl));
    }

    private sealed class FailingComponent : ComponentBase, IAsyncDisposable
    {
        // Property injection: the component activator uses constructor injection only from .NET 9.
        [Inject]
        public TrackedAsyncDisposable PageService { get; set; } = null!;

        public ValueTask DisposeAsync() => throw new IOException("component failure");
    }

    private sealed class FailingSyncComponent : ComponentBase, IDisposable
    {
        [Inject]
        public TrackedAsyncDisposable PageService { get; set; } = null!;

        public void Dispose() => throw new InvalidOperationException("sync component failure");
    }

    private sealed class FailingComponentA : ComponentBase, IAsyncDisposable
    {
        [Inject]
        public TrackedAsyncDisposable PageService { get; set; } = null!;

        public ValueTask DisposeAsync() => throw new IOException("component failure a");
    }

    private sealed class FailingComponentB : ComponentBase, IAsyncDisposable
    {
        [Inject]
        public TrackedAsyncDisposable PageService { get; set; } = null!;

        public ValueTask DisposeAsync() => throw new InvalidOperationException("component failure b");
    }

    private sealed class DisposeGate(Task gate, TaskCompletionSource started)
    {
        public async ValueTask WaitAsync()
        {
            started.TrySetResult();
            await gate.ConfigureAwait(false);
        }
    }

    private sealed class BlockingDisposeComponent : ComponentBase, IAsyncDisposable
    {
        [Inject]
        public DisposeGate Gate { get; set; } = null!;

        public ValueTask DisposeAsync() => Gate.WaitAsync();
    }

    private sealed class TrackedAsyncDisposable(Action onDispose) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            onDispose();
            return default;
        }
    }

    private sealed class ThrowingAsyncDisposable : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => throw new InvalidOperationException("service disposal failed");
    }
}
