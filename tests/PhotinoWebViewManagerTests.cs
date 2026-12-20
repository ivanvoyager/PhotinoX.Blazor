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

            var synchronizationContext = new PhotinoBlazorSynchronizationContext(new PhotinoDispatcher());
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
