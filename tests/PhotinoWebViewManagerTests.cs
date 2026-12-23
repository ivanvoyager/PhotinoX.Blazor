using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Photino.Blazor;
using Photino.NET;

using PhotinoBlazorSynchronizationContext = Photino.Blazor.PhotinoSynchronizationContext;

namespace PhotinoX.Blazor.Tests;

[TestClass]
public sealed class PhotinoWebViewManagerTests
{
    private static readonly MethodInfo s_sendMessage =
        typeof(PhotinoWebViewManager).GetMethod("SendMessage", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("PhotinoWebViewManager.SendMessage was not found.");

    [TestMethod]
    public async Task SendMessage_AfterMessagePumpsStopped_ThrowsJSDisconnectedException()
    {
        using var fixture = new ManagerFixture();

        await fixture.Manager.DisposeAsync();

        var invocation = Assert.ThrowsExactly<TargetInvocationException>(
            () => s_sendMessage.Invoke(fixture.Manager, ["__bwv:test"]));

        Assert.IsInstanceOfType<JSDisconnectedException>(invocation.InnerException);
        Assert.AreEqual("The Photino WebView message pump has been stopped.", invocation.InnerException!.Message);
    }

    [TestMethod]
    public async Task RunMessagePump_DoesNotCaptureAmbientExecutionContext()
    {
        var asyncLocal = new AsyncLocal<string?>();
        asyncLocal.Value = "ambient";
        string? observedValue = "not-run";

        await PhotinoWebViewManager.RunMessagePump(() =>
        {
            observedValue = asyncLocal.Value;
            return Task.CompletedTask;
        }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsNull(observedValue);
        Assert.AreEqual("ambient", asyncLocal.Value);
    }

    [TestMethod]
    public void OwnsUri_ReturnsUrlWithoutQueryAndFragment()
    {
        using var fixture = new ManagerFixture();

        Assert.IsTrue(
            fixture.Manager.OwnsUri(new Uri("app://localhost/index.html?cache=1#section"), out var url));
        Assert.AreEqual("app://localhost/index.html", url);

        Assert.IsFalse(
            fixture.Manager.OwnsUri(new Uri("https://example.com/index.html?cache=1#section"), out var externalUrl));
        Assert.AreEqual("https://example.com/index.html", externalUrl);
    }

    [TestMethod]
    public void HandleWebRequestCore_IgnoresUrlsOutsideApplicationOrigin()
    {
        using var fixture = new ManagerFixture();

        var content = fixture.Manager.HandleWebRequestCore("https://example.com/index.html", out var contentType);

        Assert.IsNull(content);
        Assert.IsNull(contentType);
    }

    [TestMethod]
    public void HandleWebRequestCore_ReturnsNewStreamPerRequestWithinApplicationOrigin()
    {
        using var fixture = new ManagerFixture();

        var first = fixture.Manager.HandleWebRequestCore("app://localhost/", out var firstContentType);
        var second = fixture.Manager.HandleWebRequestCore("app://localhost/", out var secondContentType);

        try
        {
            Assert.IsNotNull(first);
            Assert.IsNotNull(second);
            Assert.AreNotSame(first, second);
            Assert.AreEqual(firstContentType, secondContentType);
        }
        finally
        {
            first?.Dispose();
            second?.Dispose();
        }
    }

    private sealed class ManagerFixture : IDisposable
    {
        private readonly ServiceProvider _rootServices;
        private readonly PhotinoWindowServiceProvider _services;

        public ManagerFixture()
        {
            _rootServices = new ServiceCollection().BuildServiceProvider();
            var options = Options.Create(new PhotinoBlazorOptions());
            _services = new PhotinoWindowServiceProvider(
                _rootServices,
                new PhotinoWindowResourceHandler(),
                options.Value.AppBaseUri);

            var synchronizationContext = new PhotinoBlazorSynchronizationContext(new PhotinoUiDispatcher(new PhotinoDispatcher()));
            var dispatcher = new PhotinoBlazorDispatcher(synchronizationContext);

            Manager = new PhotinoWebViewManager(
                new PhotinoWindow(),
                _services,
                dispatcher,
                new NullFileProvider(),
                new RootComponentsCollection().JSComponents,
                options);
        }

        public PhotinoWebViewManager Manager { get; }

        public void Dispose()
        {
            _services.Dispose();
            _rootServices.Dispose();
        }
    }
}
