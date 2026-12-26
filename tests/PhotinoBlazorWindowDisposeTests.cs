using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Photino.Blazor;
using Photino.NET;

using PhotinoBlazorSynchronizationContext = Photino.Blazor.PhotinoSynchronizationContext;

namespace PhotinoX.Blazor.Tests;

[TestClass]
public sealed class PhotinoBlazorWindowDisposeTests
{
    [TestMethod]
    public async Task Start_AfterDisposed_ThrowsObjectDisposedException()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gate.SetResult();

        using var fixture = new WindowFixture(gate, static () => { });

        await fixture.BlazorWindow.DisposeAsyncCore();

        Assert.ThrowsExactly<ObjectDisposedException>(fixture.BlazorWindow.Start);
    }

    [TestMethod]
    public void DisposeAsyncCore_ReturnsSameInFlightTaskAndDisposesServicesOnce()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposalCount = 0;

        using var fixture = new WindowFixture(gate, () => Interlocked.Increment(ref disposalCount));

        var first = fixture.BlazorWindow.DisposeAsyncCore();
        var second = fixture.BlazorWindow.DisposeAsyncCore();

        Assert.AreSame(first, second);
        Assert.IsFalse(first.IsCompleted);

        gate.SetResult();
        first.GetAwaiter().GetResult();

        Assert.IsTrue(first.IsCompletedSuccessfully);
        Assert.AreEqual(1, disposalCount);
    }

    private sealed class BlockingAsyncDisposable(Task gate, Action onDispose) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await gate.ConfigureAwait(false);
            onDispose();
        }
    }

    private sealed class WindowFixture : IDisposable
    {
        private readonly ServiceProvider _rootServices;
        private readonly TaskCompletionSource _gate;

        public WindowFixture(TaskCompletionSource gate, Action onDispose)
        {
            _gate = gate;

            var services = new ServiceCollection();
            services.AddScoped(_ => new BlockingAsyncDisposable(gate.Task, onDispose));
            _rootServices = services.BuildServiceProvider();

            Window = new PhotinoWindow();
            var options = Options.Create(new PhotinoBlazorOptions());
            var resourceHandler = new PhotinoWindowResourceHandler();
            var windowServices = new PhotinoWindowServiceProvider(_rootServices, resourceHandler, options.Value.AppBaseUri);
            _ = windowServices.GetRequiredService<BlockingAsyncDisposable>();

            var synchronizationContext = new PhotinoBlazorSynchronizationContext(new PhotinoUiDispatcher(new PhotinoDispatcher()));
            var dispatcher = new PhotinoBlazorDispatcher(synchronizationContext);
            var logger = NullLogger<PhotinoBlazorWindow>.Instance;
            var webViewManager = new PhotinoWebViewManager(
                Window,
                windowServices,
                dispatcher,
                new NullFileProvider(),
                new RootComponentsCollection().JSComponents,
                options,
                logger);

            BlazorWindow = new PhotinoBlazorWindow(Window, webViewManager, new RootComponentsCollection(), windowServices, options.Value, logger);
            resourceHandler.Handler = BlazorWindow;
        }

        public PhotinoWindow Window { get; }

        public PhotinoBlazorWindow BlazorWindow { get; }

        public void Dispose()
        {
            _gate.TrySetResult();
            BlazorWindow.DisposeAsyncCore().GetAwaiter().GetResult();
            _rootServices.Dispose();
        }
    }
}
