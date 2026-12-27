using Autofac;
using Autofac.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Photino.Blazor;

namespace PhotinoX.Blazor.Tests;

[TestClass]
[DoNotParallelize]
public sealed class PhotinoBlazorAutofacTests
{
    [TestMethod]
    public async Task Build_WithAutofac_ResolvesContainerRegistrationAndWindowServices()
    {
        var factory = new AutofacServiceProviderFactory();
        var host = BlazorAppTestHost.Create(builder =>
        {
            builder.RootComponents.Add<TestComponent>("#app");
            builder.Services.AddScoped<WindowConsumer>();
            builder.ConfigureContainer(factory, container =>
            {
                container.RegisterType<AutofacRegisteredService>().As<IAutofacRegisteredService>().SingleInstance();
            });
        });

        var disposed = false;
        try
        {
            var autofacService = host.App.Services.GetRequiredService<IAutofacRegisteredService>();
            Assert.IsInstanceOfType<AutofacRegisteredService>(autofacService);
            Assert.AreSame(autofacService, host.App.Services.GetRequiredService<IAutofacRegisteredService>());

            var windowServices = host.App.MainBlazorWindow.WindowServices;
            var client = windowServices.GetRequiredService<HttpClient>();
            var windowBinding = windowServices.GetRequiredService<PhotinoBlazorWindowScopeContext>().WindowBinding;
            var consumer = windowServices.GetRequiredService<WindowConsumer>();

            Assert.AreEqual(new Uri("app://localhost/"), client.BaseAddress);
            Assert.AreSame(client, consumer.HttpClient);
            Assert.AreSame(windowBinding, consumer.WindowBinding);

            await host.DisposeAsync();
            disposed = true;
        }
        finally
        {
            if (!disposed)
                await host.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task WindowScopes_WithAutofac_InheritContextAndIsolateWindows()
    {
        var factory = new AutofacServiceProviderFactory();
        var host = BlazorAppTestHost.Create(builder =>
        {
            builder.RootComponents.Add<TestComponent>("#app");
            builder.Services.AddScoped<WindowConsumer>();
            builder.ConfigureContainer(factory);
        });

        var disposed = false;
        try
        {
            var firstWindowServices = host.App.MainBlazorWindow.WindowServices;
            var secondWindow = host.App.CreateWindow<TestComponent>("#app");
            var secondWindowServices = secondWindow.WindowServices;

            var firstClient = firstWindowServices.GetRequiredService<HttpClient>();
            var secondClient = secondWindowServices.GetRequiredService<HttpClient>();
            var firstWindowBinding = firstWindowServices.GetRequiredService<PhotinoBlazorWindowScopeContext>().WindowBinding;
            var secondWindowBinding = secondWindowServices.GetRequiredService<PhotinoBlazorWindowScopeContext>().WindowBinding;
            var firstConsumer = firstWindowServices.GetRequiredService<WindowConsumer>();
            var secondConsumer = secondWindowServices.GetRequiredService<WindowConsumer>();

            Assert.AreSame(firstClient, firstWindowServices.GetRequiredService<HttpClient>());
            Assert.AreNotSame(firstClient, secondClient);
            Assert.AreSame(firstClient, firstConsumer.HttpClient);
            Assert.AreSame(secondClient, secondConsumer.HttpClient);
            Assert.AreSame(firstWindowBinding, firstConsumer.WindowBinding);
            Assert.AreSame(secondWindowBinding, secondConsumer.WindowBinding);
            Assert.AreNotSame(firstWindowBinding, secondWindowBinding);

            await using (var nestedScope = ((IServiceProvider)firstWindowServices).CreateAsyncScope())
            {
                var nestedClient = nestedScope.ServiceProvider.GetRequiredService<HttpClient>();

                Assert.AreNotSame(firstClient, nestedClient);
                Assert.AreEqual(firstClient.BaseAddress, nestedClient.BaseAddress);
                Assert.AreSame(firstWindowBinding, nestedScope.ServiceProvider.GetRequiredService<PhotinoBlazorWindowScopeContext>().WindowBinding);
            }

            await host.DisposeAsync();
            disposed = true;
        }
        finally
        {
            if (!disposed)
                await host.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task DisposeAsync_WithAutofac_DisposesWindowAndApplicationServices()
    {
        var factory = new AutofacServiceProviderFactory();
        var windowServiceDisposalCount = 0;
        var applicationServiceDisposed = false;
        var host = BlazorAppTestHost.Create(builder =>
        {
            builder.RootComponents.Add<TestComponent>("#app");
            builder.Services.AddScoped(_ => new TrackedWindowService(() => Interlocked.Increment(ref windowServiceDisposalCount)));
            builder.Services.AddSingleton(_ => new TrackedApplicationService(() => applicationServiceDisposed = true));
            builder.ConfigureContainer(factory);
        });

        var disposed = false;
        try
        {
            var firstWindow = host.App.MainBlazorWindow;
            var secondWindow = host.App.CreateWindow<TestComponent>("#app");
            _ = firstWindow.WindowServices.GetRequiredService<TrackedWindowService>();
            _ = secondWindow.WindowServices.GetRequiredService<TrackedWindowService>();
            _ = host.App.Services.GetRequiredService<TrackedApplicationService>();

            await host.DisposeAsync();
            disposed = true;

            Assert.AreEqual(2, windowServiceDisposalCount);
            Assert.IsTrue(applicationServiceDisposed);
        }
        finally
        {
            if (!disposed)
                await host.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task GetRequiredKeyedService_WithAutofac_ResolvesKeyedServices()
    {
        var factory = new AutofacServiceProviderFactory();
        var host = BlazorAppTestHost.Create(builder =>
        {
            builder.RootComponents.Add<TestComponent>("#app");
            builder.Services.AddKeyedScoped<KeyedService>("registered", (_, _) => new KeyedService("registered"));
            builder.ConfigureContainer(factory);
        });

        var disposed = false;
        try
        {
            var windowServices = host.App.MainBlazorWindow.WindowServices;
            var keyed = windowServices.GetRequiredKeyedService<KeyedService>("registered");
            var optionalKeyed = windowServices.GetKeyedService<KeyedService>("registered");

            Assert.AreEqual("registered", keyed.Value);
            Assert.AreSame(keyed, optionalKeyed);

            await host.DisposeAsync();
            disposed = true;
        }
        finally
        {
            if (!disposed)
                await host.DisposeAsync();
        }
    }

    private interface IAutofacRegisteredService;

    private sealed class AutofacRegisteredService : IAutofacRegisteredService;

    private sealed class WindowConsumer(HttpClient httpClient, PhotinoBlazorWindowScopeContext context)
    {
        public HttpClient HttpClient { get; } = httpClient;

        public PhotinoBlazorWindowBinding WindowBinding { get; } = context.WindowBinding;
    }

    private sealed class TrackedWindowService(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private sealed class TrackedApplicationService(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private sealed class KeyedService(string value)
    {
        public string Value { get; } = value;
    }

    private sealed class TestComponent : ComponentBase;
}
