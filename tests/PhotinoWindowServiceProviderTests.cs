using Microsoft.Extensions.DependencyInjection;
using Photino.Blazor;

namespace PhotinoX.Blazor.Tests;

[TestClass]
public sealed class PhotinoWindowServiceProviderTests
{
    [TestMethod]
    public void GetKeyedService_ResolvesKeyedServiceFromWindowScope()
    {
        var services = new ServiceCollection();
        services.AddKeyedScoped<TestService>("key", (_, _) => new TestService("keyed"));
        services.AddSingleton(new TestService("unkeyed"));
        using var root = services.BuildServiceProvider();
        var resourceHandler = new PhotinoWindowResourceHandler();
        using var windowServices = new PhotinoWindowServiceProvider(root, resourceHandler, new Uri("app://localhost/"));

        var keyed = windowServices.GetKeyedService(typeof(TestService), "key");
        var unkeyed = windowServices.GetKeyedService(typeof(TestService), null);

        Assert.IsInstanceOfType<TestService>(keyed);
        Assert.AreEqual("keyed", ((TestService)keyed!).Value);
        Assert.IsInstanceOfType<TestService>(unkeyed);
        Assert.AreEqual("unkeyed", ((TestService)unkeyed!).Value);
    }

    [TestMethod]
    public void GetKeyedService_NullKeyPreservesWindowOverrides()
    {
        using var root = new ServiceCollection().BuildServiceProvider();
        var resourceHandler = new PhotinoWindowResourceHandler();
        using var windowServices = new PhotinoWindowServiceProvider(root, resourceHandler, new Uri("app://localhost/"));

        Assert.AreSame(resourceHandler, windowServices.GetKeyedService(typeof(IPhotinoWebResourceHandler), null));
        Assert.AreSame(
            windowServices.GetService(typeof(IPhotinoWebResourceHandler)),
            windowServices.GetRequiredKeyedService(typeof(IPhotinoWebResourceHandler), null));
    }

    [TestMethod]
    public void GetRequiredKeyedService_ThrowsWhenKeyedServiceIsMissing()
    {
        using var root = new ServiceCollection().BuildServiceProvider();
        using var windowServices = new PhotinoWindowServiceProvider(
            root,
            new PhotinoWindowResourceHandler(),
            new Uri("app://localhost/"));

        Assert.ThrowsExactly<InvalidOperationException>(
            () => windowServices.GetRequiredKeyedService(typeof(TestService), "missing"));
    }

    private sealed class TestService(string value)
    {
        public string Value { get; } = value;
    }
}
