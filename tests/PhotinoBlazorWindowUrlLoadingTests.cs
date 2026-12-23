using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Photino.Blazor;
using Photino.NET;

using PhotinoBlazorSynchronizationContext = Photino.Blazor.PhotinoSynchronizationContext;

namespace PhotinoX.Blazor.Tests;

[TestClass]
public sealed class PhotinoBlazorWindowUrlLoadingTests
{
    private static readonly MethodInfo s_onNavigationStarting =
        typeof(PhotinoWindow).GetMethod("OnNavigationStarting", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("PhotinoWindow.OnNavigationStarting was not found.");

    [TestMethod]
    public void StartupNavigation_SkipsUrlLoadingPolicyOnceIgnoringFragment()
    {
        using var fixture = new WindowFixture("/index.html#requested");

        var urlLoadingCalls = 0;
        fixture.BlazorWindow.UrlLoading += (_, _) => urlLoadingCalls++;

        fixture.BlazorWindow.NavigateToStartUrl();

        Assert.AreEqual(0, RaiseNavigationStarting(fixture.Window, "app://localhost/index.html#reported"));
        Assert.AreEqual(0, urlLoadingCalls);

        // The startup URI is consumed by the matching navigation and must not suppress later navigations.
        Assert.AreEqual(0, RaiseNavigationStarting(fixture.Window, "app://localhost/index.html"));
        Assert.AreEqual(1, urlLoadingCalls);

        Assert.AreEqual(0, RaiseNavigationStarting(fixture.Window, "app://localhost/index.html#other"));
        Assert.AreEqual(2, urlLoadingCalls);
    }

    [TestMethod]
    public void StartupNavigation_IsNotConsumedByDifferentFirstNavigation()
    {
        using var fixture = new WindowFixture("/start");

        var loadedUrls = new List<Uri>();
        fixture.BlazorWindow.UrlLoading += (_, e) => loadedUrls.Add(e.Url);

        fixture.BlazorWindow.NavigateToStartUrl();

        Assert.AreEqual(0, RaiseNavigationStarting(fixture.Window, "app://localhost/other"));
        Assert.AreEqual(1, loadedUrls.Count);
        Assert.AreEqual(new Uri("app://localhost/other"), loadedUrls[0]);

        Assert.AreEqual(0, RaiseNavigationStarting(fixture.Window, "app://localhost/start"));
        Assert.AreEqual(1, loadedUrls.Count);

        Assert.AreEqual(0, RaiseNavigationStarting(fixture.Window, "app://localhost/start"));
        Assert.AreEqual(2, loadedUrls.Count);
    }

    [TestMethod]
    public void StartupNavigation_MatchesOnlySchemeAuthorityPathAndQuery()
    {
        using var fixture = new WindowFixture("/index.html?view=1");

        var loadedUrls = new List<Uri>();
        fixture.BlazorWindow.UrlLoading += (_, e) => loadedUrls.Add(e.Url);

        fixture.BlazorWindow.NavigateToStartUrl();

        Assert.AreEqual(0, RaiseNavigationStarting(fixture.Window, "app://localhost/index.html?view=2"));
        Assert.AreEqual(0, RaiseNavigationStarting(fixture.Window, "app://localhost/other"));
        Assert.AreEqual(2, loadedUrls.Count);

        Assert.AreEqual(0, RaiseNavigationStarting(fixture.Window, "app://localhost/index.html?view=1#fragment"));
        Assert.AreEqual(2, loadedUrls.Count);
    }

    [TestMethod]
    [DataRow("", "app://localhost/")]
    [DataRow("index.html", "app://localhost/index.html")]
    [DataRow("/settings", "app://localhost/settings")]
    [DataRow("app://localhost/custom#fragment", "app://localhost/custom#fragment")]
    public void StartupNavigation_ResolvesRelativeStartUrlAgainstAppBaseUri(string startUrl, string expectedUri)
    {
        using var fixture = new WindowFixture(startUrl);

        var urlLoadingCalls = 0;
        fixture.BlazorWindow.UrlLoading += (_, _) => urlLoadingCalls++;

        fixture.BlazorWindow.NavigateToStartUrl();

        Assert.AreEqual(expectedUri, fixture.Window.StartUrl);

        Assert.AreEqual(0, RaiseNavigationStarting(fixture.Window, expectedUri));
        Assert.AreEqual(0, urlLoadingCalls);
    }

    private static byte RaiseNavigationStarting(PhotinoWindow window, string uri)
    {
        return (byte)s_onNavigationStarting.Invoke(window, [uri])!;
    }

    private sealed class WindowFixture : IDisposable
    {
        private readonly ServiceProvider _rootServices;

        public WindowFixture(string startUrl)
        {
            _rootServices = new ServiceCollection().BuildServiceProvider();
            Window = new PhotinoWindow { StartUrl = startUrl };

            var options = Options.Create(new PhotinoBlazorOptions());
            var resourceHandler = new PhotinoWindowResourceHandler();
            var services = new PhotinoWindowServiceProvider(_rootServices, resourceHandler, options.Value.AppBaseUri);
            var synchronizationContext = new PhotinoBlazorSynchronizationContext(new PhotinoUiDispatcher(new PhotinoDispatcher()));
            var dispatcher = new PhotinoBlazorDispatcher(synchronizationContext);

            WebViewManager = new PhotinoWebViewManager(
                Window,
                services,
                dispatcher,
                new NullFileProvider(),
                new RootComponentsCollection().JSComponents,
                options);

            BlazorWindow = new PhotinoBlazorWindow(
                Window,
                WebViewManager,
                new RootComponentsCollection(),
                services,
                options.Value);

            resourceHandler.Handler = BlazorWindow;
        }

        public PhotinoWindow Window { get; }

        public PhotinoWebViewManager WebViewManager { get; }

        public PhotinoBlazorWindow BlazorWindow { get; }

        public void Dispose()
        {
            BlazorWindow.DisposeAsyncCore().GetAwaiter().GetResult();
            _rootServices.Dispose();
        }
    }
}
