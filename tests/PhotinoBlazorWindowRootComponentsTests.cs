using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Photino.Blazor;
using Photino.NET;

using PhotinoBlazorSynchronizationContext = Photino.Blazor.PhotinoSynchronizationContext;

namespace PhotinoX.Blazor.Tests;

[TestClass]
public sealed class PhotinoBlazorWindowRootComponentsTests
{
    [TestMethod]
    public void Start_ValidatesAllRootComponentsBeforeAttaching()
    {
        using var fixture = new WindowFixture();

        fixture.RootComponents.Add(new RootComponent
        {
            ComponentType = typeof(TestComponent),
            Selector = "#app"
        });
        fixture.RootComponents.Add(new RootComponent
        {
            ComponentType = typeof(TestComponent),
            Selector = "#app"
        });

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => fixture.BlazorWindow.Start());
        Assert.AreEqual("There is already a root component with selector '#app'.", exception.Message);

        // Validation must not leave earlier components attached to the WebView manager.
        fixture.RootComponents.RemoveAt(1);
        fixture.BlazorWindow.Start();

        Assert.AreEqual("app://localhost/", fixture.Window.StartUrl);
    }

    [TestMethod]
    public void Start_DoesNotInitializeNativeWindow()
    {
        using var fixture = new WindowFixture();

        fixture.RootComponents.Add(new RootComponent
        {
            ComponentType = typeof(TestComponent),
            Selector = "#app"
        });

        fixture.BlazorWindow.Start();

        Assert.IsFalse(fixture.Window.IsInitialized);
        Assert.AreEqual("app://localhost/", fixture.Window.StartUrl);
    }

    [TestMethod]
    public void Start_InvalidLaterRootComponent_DoesNotAttachEarlierComponents()
    {
        using var fixture = new WindowFixture();

        fixture.RootComponents.Add(new RootComponent
        {
            ComponentType = typeof(TestComponent),
            Selector = "#app"
        });
        fixture.RootComponents.Add(new RootComponent
        {
            ComponentType = typeof(TestComponent),
            Selector = string.Empty
        });

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => fixture.BlazorWindow.Start());
        Assert.AreEqual("RootComponent requires Selector.", exception.Message);

        fixture.RootComponents.RemoveAt(1);
        fixture.BlazorWindow.Start();

        Assert.AreEqual("app://localhost/", fixture.Window.StartUrl);
    }

    private sealed class TestComponent : ComponentBase;

    private sealed class WindowFixture : IDisposable
    {
        private readonly ServiceProvider _rootServices;
        private readonly PhotinoWindowServiceProvider _services;

        public WindowFixture()
        {
            _rootServices = new ServiceCollection().BuildServiceProvider();
            Window = new PhotinoWindow();

            var options = Options.Create(new PhotinoBlazorOptions());
            var resourceHandler = new PhotinoWindowResourceHandler();
            _services = new PhotinoWindowServiceProvider(_rootServices, resourceHandler, options.Value.AppBaseUri);
            var synchronizationContext = new PhotinoBlazorSynchronizationContext(new PhotinoUiDispatcher(new PhotinoDispatcher()));
            var dispatcher = new PhotinoBlazorDispatcher(synchronizationContext);
            var logger = NullLogger<PhotinoBlazorWindow>.Instance;

            WebViewManager = new PhotinoWebViewManager(
                Window,
                _services,
                dispatcher,
                new NullFileProvider(),
                RootComponents.JSComponents,
                options,
                logger);

            BlazorWindow = new PhotinoBlazorWindow(Window, WebViewManager, RootComponents, _services, options.Value, logger);
            resourceHandler.Handler = BlazorWindow;
        }

        public PhotinoWindow Window { get; }

        public PhotinoWebViewManager WebViewManager { get; }

        public RootComponentsCollection RootComponents { get; } = new();

        public PhotinoBlazorWindow BlazorWindow { get; }

        public void Dispose()
        {
            BlazorWindow.DisposeAsyncCore().GetAwaiter().GetResult();
            _rootServices.Dispose();
        }
    }
}
