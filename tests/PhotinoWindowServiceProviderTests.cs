using Microsoft.Extensions.DependencyInjection;
using Photino.Blazor;

namespace PhotinoX.Blazor.Tests;

[TestClass]
public sealed class PhotinoWindowServiceProviderTests
{
    [TestMethod]
    public void GetKeyedService_ResolvesKeyedServiceFromWindowScope()
    {
        using var root = BuildRootServices(services =>
        {
            services.AddKeyedScoped<TestService>("key", (_, _) => new TestService("keyed"));
            services.AddSingleton(new TestService("unkeyed"));
        });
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
        using var root = BuildRootServices();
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
        using var root = BuildRootServices();
        using var windowServices = new PhotinoWindowServiceProvider(
            root,
            new PhotinoWindowResourceHandler(),
            new Uri("app://localhost/"));

        Assert.ThrowsExactly<InvalidOperationException>(
            () => windowServices.GetRequiredKeyedService(typeof(TestService), "missing"));
    }

    [TestMethod]
    public void HttpClient_IsScopedPerWindowAndNestedScopeInheritsContext()
    {
        using var root = BuildRootServices();
        var firstResourceHandler = new PhotinoWindowResourceHandler();
        var secondResourceHandler = new PhotinoWindowResourceHandler();
        using var firstWindow = new PhotinoWindowServiceProvider(root, firstResourceHandler, new Uri("app://localhost/"));
        using var secondWindow = new PhotinoWindowServiceProvider(root, secondResourceHandler, new Uri("app://second/"));

        var firstClient = firstWindow.GetRequiredService<HttpClient>();
        var secondClient = secondWindow.GetRequiredService<HttpClient>();

        Assert.AreSame(firstClient, firstWindow.GetRequiredService<HttpClient>());
        Assert.AreNotSame(firstClient, secondClient);
        Assert.AreEqual(new Uri("app://localhost/"), firstClient.BaseAddress);
        Assert.AreEqual(new Uri("app://second/"), secondClient.BaseAddress);
        Assert.AreSame(firstResourceHandler, firstWindow.GetRequiredService<IPhotinoWebResourceHandler>());
        Assert.AreSame(secondResourceHandler, secondWindow.GetRequiredService<IPhotinoWebResourceHandler>());

        using var nestedScope = firstWindow.CreateScope();
        var nestedClient = nestedScope.ServiceProvider.GetRequiredService<HttpClient>();

        Assert.AreNotSame(firstClient, nestedClient);
        Assert.AreEqual(new Uri("app://localhost/"), nestedClient.BaseAddress);
        Assert.AreSame(firstResourceHandler, nestedScope.ServiceProvider.GetRequiredService<IPhotinoWebResourceHandler>());
    }

    [TestMethod]
    public void HttpClient_UsesSharedSocketsHttpHandlerWithPooledConnectionLifetime()
    {
        using var root = BuildRootServices();
        var messageHandlerProvider = root.GetRequiredService<PhotinoHttpMessageHandlerProvider>();
        var handler = messageHandlerProvider.Handler;

        Assert.AreEqual(TimeSpan.FromMinutes(15), handler.PooledConnectionLifetime);
        Assert.AreSame(messageHandlerProvider, root.GetRequiredService<PhotinoHttpMessageHandlerProvider>());
    }

    [TestMethod]
    public void HttpClient_IsInjectedIntoWindowScopedServices()
    {
        using var root = BuildRootServices(services => services.AddScoped<WindowService>());
        var resourceHandler = new PhotinoWindowResourceHandler();
        using var windowServices = new PhotinoWindowServiceProvider(root, resourceHandler, new Uri("app://localhost/"));

        var service = windowServices.GetRequiredService<WindowService>();

        Assert.AreSame(windowServices.GetRequiredService<HttpClient>(), service.HttpClient);
        Assert.AreSame(resourceHandler, service.ResourceHandler);
    }

    [TestMethod]
    public void Constructor_DisposesScopeWhenContextResolutionThrows()
    {
        var disposed = false;
        using var root = BuildRootServices(services =>
        {
            services.AddScoped(_ => new TrackedDisposable(() => disposed = true));
            services.AddScoped<PhotinoWindowContext>(serviceProvider =>
            {
                _ = serviceProvider.GetRequiredService<TrackedDisposable>();
                throw new InvalidOperationException("Context resolution failed.");
            });
        });

        var exception = Assert.ThrowsExactly<InvalidOperationException>(
            () => new PhotinoWindowServiceProvider(
                root,
                new PhotinoWindowResourceHandler(),
                new Uri("app://localhost/")));

        Assert.AreEqual("Context resolution failed.", exception.Message);
        Assert.IsTrue(disposed);
    }

    [TestMethod]
    public async Task HttpClient_WithCustomServiceProviderFactory_UsesCustomScopesAndNestedContext()
    {
        var nestedServiceDisposed = false;
        var services = new ServiceCollection();
        services.AddPhotinoWindowServices();
        services.AddScoped<WindowService>();
        services.AddScoped(_ => new TrackedDisposable(() => nestedServiceDisposed = true));

        var factory = new CustomServiceProviderFactory();
        var builder = factory.CreateBuilder(services);
        using var root = (CustomRootServiceProvider)factory.CreateServiceProvider(builder);
        var resourceHandler = new PhotinoWindowResourceHandler();
        using var windowServices = new PhotinoWindowServiceProvider(root, resourceHandler, new Uri("app://localhost/"));

        var client = windowServices.GetRequiredService<HttpClient>();
        var windowService = windowServices.GetRequiredService<WindowService>();

        Assert.AreEqual(new Uri("app://localhost/"), client.BaseAddress);
        Assert.AreSame(client, windowService.HttpClient);
        Assert.AreSame(resourceHandler, windowService.ResourceHandler);

        await using (var nestedScope = ((IServiceProvider)windowServices).CreateAsyncScope())
        {
            var nestedClient = nestedScope.ServiceProvider.GetRequiredService<HttpClient>();

            Assert.AreNotSame(client, nestedClient);
            Assert.AreEqual(client.BaseAddress, nestedClient.BaseAddress);
            Assert.AreSame(resourceHandler, nestedScope.ServiceProvider.GetRequiredService<IPhotinoWebResourceHandler>());
            _ = nestedScope.ServiceProvider.GetRequiredService<TrackedDisposable>();
        }

        Assert.IsTrue(nestedServiceDisposed);
    }

    [TestMethod]
    public void HttpClient_UserRegistrationWins()
    {
        var userClient = new HttpClient();
        using var root = BuildRootServices(services => services.AddScoped(_ => userClient));
        using var windowServices = new PhotinoWindowServiceProvider(
            root,
            new PhotinoWindowResourceHandler(),
            new Uri("app://localhost/"));

        Assert.AreSame(userClient, windowServices.GetRequiredService<HttpClient>());
    }

    private static ServiceProvider BuildRootServices(Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddPhotinoWindowServices();
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private sealed class TestService(string value)
    {
        public string Value { get; } = value;
    }

    private sealed class WindowService(HttpClient httpClient, IPhotinoWebResourceHandler resourceHandler)
    {
        public HttpClient HttpClient { get; } = httpClient;
        public IPhotinoWebResourceHandler ResourceHandler { get; } = resourceHandler;
    }

    private sealed class TrackedDisposable(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }
}
