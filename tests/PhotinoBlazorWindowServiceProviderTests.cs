using Microsoft.Extensions.DependencyInjection;
using Photino.Blazor;

namespace PhotinoX.Blazor.Tests;

[TestClass]
public sealed class PhotinoBlazorWindowServiceProviderTests
{
    [TestMethod]
    public void GetKeyedService_ResolvesKeyedServiceFromWindowScope()
    {
        using var root = BuildRootServices(services =>
        {
            services.AddKeyedScoped<TestService>("key", (_, _) => new TestService("keyed"));
            services.AddSingleton(new TestService("unkeyed"));
        });
        var windowBinding = new PhotinoBlazorWindowBinding(new Uri("app://localhost/"));
        using var windowServices = new PhotinoBlazorWindowServiceProvider(root, windowBinding);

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
        var windowBinding = new PhotinoBlazorWindowBinding(new Uri("app://localhost/"));
        using var windowServices = new PhotinoBlazorWindowServiceProvider(root, windowBinding);

        Assert.AreSame(windowBinding, windowServices.GetRequiredService<PhotinoBlazorWindowScopeContext>().WindowBinding);
        Assert.AreSame(
            windowServices.GetService(typeof(PhotinoBlazorWindowScopeContext)),
            windowServices.GetRequiredKeyedService(typeof(PhotinoBlazorWindowScopeContext), null));
    }

    [TestMethod]
    public void GetRequiredKeyedService_ThrowsWhenKeyedServiceIsMissing()
    {
        using var root = BuildRootServices();
        using var windowServices = new PhotinoBlazorWindowServiceProvider(
            root,
            new PhotinoBlazorWindowBinding(new Uri("app://localhost/")));

        Assert.ThrowsExactly<InvalidOperationException>(
            () => windowServices.GetRequiredKeyedService(typeof(TestService), "missing"));
    }

    [TestMethod]
    public void HttpClient_IsScopedPerWindowAndNestedScopeInheritsContext()
    {
        using var root = BuildRootServices();
        var firstWindowBinding = new PhotinoBlazorWindowBinding(new Uri("app://localhost/"));
        var secondWindowBinding = new PhotinoBlazorWindowBinding(new Uri("app://second/"));
        using var firstWindow = new PhotinoBlazorWindowServiceProvider(root, firstWindowBinding);
        using var secondWindow = new PhotinoBlazorWindowServiceProvider(root, secondWindowBinding);

        var firstClient = firstWindow.GetRequiredService<HttpClient>();
        var secondClient = secondWindow.GetRequiredService<HttpClient>();

        Assert.AreSame(firstClient, firstWindow.GetRequiredService<HttpClient>());
        Assert.AreNotSame(firstClient, secondClient);
        Assert.AreEqual(new Uri("app://localhost/"), firstClient.BaseAddress);
        Assert.AreEqual(new Uri("app://second/"), secondClient.BaseAddress);
        Assert.AreSame(firstWindowBinding, firstWindow.GetRequiredService<PhotinoBlazorWindowScopeContext>().WindowBinding);
        Assert.AreSame(secondWindowBinding, secondWindow.GetRequiredService<PhotinoBlazorWindowScopeContext>().WindowBinding);

        using var nestedScope = firstWindow.CreateScope();
        var nestedClient = nestedScope.ServiceProvider.GetRequiredService<HttpClient>();

        Assert.AreNotSame(firstClient, nestedClient);
        Assert.AreEqual(new Uri("app://localhost/"), nestedClient.BaseAddress);
        Assert.AreSame(firstWindowBinding, nestedScope.ServiceProvider.GetRequiredService<PhotinoBlazorWindowScopeContext>().WindowBinding);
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
        var windowBinding = new PhotinoBlazorWindowBinding(new Uri("app://localhost/"));
        using var windowServices = new PhotinoBlazorWindowServiceProvider(root, windowBinding);

        var service = windowServices.GetRequiredService<WindowService>();

        Assert.AreSame(windowServices.GetRequiredService<HttpClient>(), service.HttpClient);
        Assert.AreSame(windowBinding, service.WindowBinding);
    }

    [TestMethod]
    public void Constructor_DisposesScopeWhenContextResolutionThrows()
    {
        var disposed = false;
        using var root = BuildRootServices(services =>
        {
            services.AddScoped(_ => new TrackedDisposable(() => disposed = true));
            services.AddScoped<PhotinoBlazorWindowScopeContext>(serviceProvider =>
            {
                _ = serviceProvider.GetRequiredService<TrackedDisposable>();
                throw new InvalidOperationException("Context resolution failed.");
            });
        });

        var exception = Assert.ThrowsExactly<InvalidOperationException>(
            () => new PhotinoBlazorWindowServiceProvider(
                root,
                new PhotinoBlazorWindowBinding(new Uri("app://localhost/"))));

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
        var windowBinding = new PhotinoBlazorWindowBinding(new Uri("app://localhost/"));
        using var windowServices = new PhotinoBlazorWindowServiceProvider(root, windowBinding);

        var client = windowServices.GetRequiredService<HttpClient>();
        var windowService = windowServices.GetRequiredService<WindowService>();

        Assert.AreEqual(new Uri("app://localhost/"), client.BaseAddress);
        Assert.AreSame(client, windowService.HttpClient);
        Assert.AreSame(windowBinding, windowService.WindowBinding);

        await using (var nestedScope = ((IServiceProvider)windowServices).CreateAsyncScope())
        {
            var nestedClient = nestedScope.ServiceProvider.GetRequiredService<HttpClient>();

            Assert.AreNotSame(client, nestedClient);
            Assert.AreEqual(client.BaseAddress, nestedClient.BaseAddress);
            Assert.AreSame(windowBinding, nestedScope.ServiceProvider.GetRequiredService<PhotinoBlazorWindowScopeContext>().WindowBinding);
            _ = nestedScope.ServiceProvider.GetRequiredService<TrackedDisposable>();
        }

        Assert.IsTrue(nestedServiceDisposed);
    }

    [TestMethod]
    public void HttpClient_UserRegistrationWins()
    {
        var userClient = new HttpClient();
        using var root = BuildRootServices(services => services.AddScoped(_ => userClient));
        using var windowServices = new PhotinoBlazorWindowServiceProvider(
            root,
            new PhotinoBlazorWindowBinding(new Uri("app://localhost/")));

        Assert.AreSame(userClient, windowServices.GetRequiredService<HttpClient>());
    }

    [TestMethod]
    public async Task DisposeAsync_ReleasesNestedScopeThatWasNotDisposed()
    {
        var disposeCount = 0;
        using var root = BuildRootServices(
            services => services.AddScoped(_ => new TrackedDisposable(() => Interlocked.Increment(ref disposeCount))));
        var windowServices = new PhotinoBlazorWindowServiceProvider(root, new PhotinoBlazorWindowBinding(new Uri("app://localhost/")));

        var nested = windowServices.CreateScope();
        _ = nested.ServiceProvider.GetRequiredService<TrackedDisposable>();

        await windowServices.DisposeAsync();

        Assert.AreEqual(1, disposeCount);

        await windowServices.DisposeAsync();
        windowServices.Dispose();

        Assert.AreEqual(1, disposeCount);
    }

    [TestMethod]
    public async Task DisposeAsync_DisposedNestedScope_IsNotDisposedAgainByParent()
    {
        var disposeCount = 0;
        using var root = BuildRootServices(
            services => services.AddScoped(_ => new TrackedDisposable(() => Interlocked.Increment(ref disposeCount))));
        using var windowServices = new PhotinoBlazorWindowServiceProvider(root, new PhotinoBlazorWindowBinding(new Uri("app://localhost/")));

        var nested = (PhotinoBlazorWindowServiceProvider)windowServices.CreateScope();
        _ = nested.ServiceProvider.GetRequiredService<TrackedDisposable>();

        await nested.DisposeAsync();

        Assert.AreEqual(1, disposeCount);

        await windowServices.DisposeAsync();

        Assert.AreEqual(1, disposeCount);
    }

    [TestMethod]
    public async Task DisposeAsync_ContinuesReleasingRemainingScopesAfterFailure()
    {
        var remainingScopeDisposeCount = 0;
        using var root = BuildRootServices(services =>
        {
            services.AddScoped<FailingAsyncDisposable>();
            services.AddScoped(_ => new TrackedDisposable(() => Interlocked.Increment(ref remainingScopeDisposeCount)));
        });
        using var windowServices = new PhotinoBlazorWindowServiceProvider(root, new PhotinoBlazorWindowBinding(new Uri("app://localhost/")));

        var failing = windowServices.CreateScope();
        _ = failing.ServiceProvider.GetRequiredService<FailingAsyncDisposable>();

        var remaining = windowServices.CreateScope();
        _ = remaining.ServiceProvider.GetRequiredService<TrackedDisposable>();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => windowServices.DisposeAsync().AsTask());

        Assert.AreEqual("Scope disposal failed.", exception.Message);
        Assert.AreEqual(1, remainingScopeDisposeCount);
    }

    [TestMethod]
    public async Task CreateScope_AfterDisposalStarted_ThrowsObjectDisposedException()
    {
        using var root = BuildRootServices();
        var windowServices = new PhotinoBlazorWindowServiceProvider(root, new PhotinoBlazorWindowBinding(new Uri("app://localhost/")));

        await windowServices.DisposeAsync();

        Assert.ThrowsExactly<ObjectDisposedException>(() => { _ = windowServices.CreateScope(); });
    }

    [TestMethod]
    public void CreateScope_WhenDisposalStartsDuringCreation_ThrowsObjectDisposedException()
    {
        var scopeFactory = new DisposingScopeFactory();
        var windowServices = new PhotinoBlazorWindowServiceProvider(
            new ServiceProviderStub(scopeFactory),
            new PhotinoBlazorWindowBinding(new Uri("app://localhost/")));

        scopeFactory.Parent = windowServices;

        // The nested scope creation disposes the parent first, so registration fails and the new scope is
        // released on the rollback path. Its disposal failure must not replace the ObjectDisposedException.
        Assert.ThrowsExactly<ObjectDisposedException>(() => { _ = windowServices.CreateScope(); });

        Assert.AreEqual(1, scopeFactory.FailingScopeDisposeCount);
        Assert.ThrowsExactly<ObjectDisposedException>(() => { _ = windowServices.CreateScope(); });
    }

    [TestMethod]
    public async Task Dispose_DoesNotCompeteWithAsynchronousDisposalOfSameScope()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposeCount = 0;
        using var root = BuildRootServices(
            services => services.AddScoped(_ => new BlockingAsyncDisposable(
                gate.Task,
                started,
                () => Interlocked.Increment(ref disposeCount))));
        var windowServices = new PhotinoBlazorWindowServiceProvider(root, new PhotinoBlazorWindowBinding(new Uri("app://localhost/")));

        var nested = windowServices.CreateScope();
        _ = nested.ServiceProvider.GetRequiredService<BlockingAsyncDisposable>();

        var asyncDispose = windowServices.DisposeAsync().AsTask();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        windowServices.Dispose();

        Assert.IsFalse(asyncDispose.IsCompleted);
        Assert.AreEqual(0, disposeCount);

        gate.SetResult();
        await asyncDispose.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(1, disposeCount);
    }

    [TestMethod]
    public async Task DisposeAsync_WaitsForAlreadyDisposingChild()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposeCount = 0;
        using var root = BuildRootServices(
            services => services.AddScoped(_ => new BlockingAsyncDisposable(
                gate.Task,
                started,
                () => Interlocked.Increment(ref disposeCount))));
        var windowServices = new PhotinoBlazorWindowServiceProvider(root, new PhotinoBlazorWindowBinding(new Uri("app://localhost/")));

        var nested = (PhotinoBlazorWindowServiceProvider)windowServices.CreateScope();
        _ = nested.ServiceProvider.GetRequiredService<BlockingAsyncDisposable>();

        var childDispose = nested.DisposeAsync().AsTask();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var parentDispose = windowServices.DisposeAsync().AsTask();

        Assert.IsFalse(parentDispose.IsCompleted);
        Assert.IsFalse(childDispose.IsCompleted);

        gate.SetResult();
        await Task.WhenAll(childDispose, parentDispose).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(1, disposeCount);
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

    private sealed class WindowService(HttpClient httpClient, PhotinoBlazorWindowScopeContext context)
    {
        public HttpClient HttpClient { get; } = httpClient;
        public PhotinoBlazorWindowBinding WindowBinding { get; } = context.WindowBinding;
    }

    private sealed class TrackedDisposable(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private sealed class FailingAsyncDisposable : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => throw new InvalidOperationException("Scope disposal failed.");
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

    private sealed class ServiceProviderStub(IServiceScopeFactory scopeFactory) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(IServiceScopeFactory) ? scopeFactory : null;
    }

    private sealed class DisposingScopeFactory : IServiceScopeFactory
    {
        private int _created;

        public PhotinoBlazorWindowServiceProvider? Parent { get; set; }

        public int FailingScopeDisposeCount { get; private set; }

        public IServiceScope CreateScope()
        {
            if (Interlocked.Increment(ref _created) == 1)
                return new DisposingScope(this, failOnDispose: false);

            // Dispose the parent while the nested scope is still being constructed.
            Parent!.Dispose();
            return new DisposingScope(this, failOnDispose: true);
        }

        private sealed class DisposingScope(DisposingScopeFactory owner, bool failOnDispose) : IServiceScope, IServiceProvider
        {
            public IServiceProvider ServiceProvider => this;

            public object? GetService(Type serviceType) => null;

            public void Dispose()
            {
                if (!failOnDispose)
                    return;

                owner.FailingScopeDisposeCount++;
                throw new InvalidOperationException("Nested scope disposal failed.");
            }
        }
    }
}
