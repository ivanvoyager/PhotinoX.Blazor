using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Photino.Blazor;

namespace PhotinoX.Blazor.Tests;

[TestClass]
[DoNotParallelize]
public sealed class PhotinoBlazorAppBuilderTests
{
    [TestMethod]
    public void CreateBuilder_ConfiguresDefaultBlazorOptions()
    {
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);

        using var services = builder.Services.BuildServiceProvider();
        var options = services.GetRequiredService<IOptions<PhotinoBlazorOptions>>().Value;

        Assert.AreEqual(new Uri("app://localhost/"), options.AppBaseUri);
        Assert.AreEqual("index.html", options.HostPage);
        Assert.AreEqual(TimeSpan.FromSeconds(5), options.RendererDisposeTimeout);
    }

    [TestMethod]
    public void ConfigureBlazor_ConfiguresBlazorOptions()
    {
        var expectedBaseUri = new Uri("custom://host/");
        const string expectedHostPage = "main.html";
        var expectedRendererDisposeTimeout = TimeSpan.FromSeconds(2);

        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);

        builder.ConfigureBlazor(options =>
        {
            options.AppBaseUri = expectedBaseUri;
            options.HostPage = expectedHostPage;
            options.RendererDisposeTimeout = expectedRendererDisposeTimeout;
        });

        using var services = builder.Services.BuildServiceProvider();
        var options = services.GetRequiredService<IOptions<PhotinoBlazorOptions>>().Value;

        Assert.AreEqual(expectedBaseUri, options.AppBaseUri);
        Assert.AreEqual(expectedHostPage, options.HostPage);
        Assert.AreEqual(expectedRendererDisposeTimeout, options.RendererDisposeTimeout);
    }

    [TestMethod]
    public void ConfigureBlazor_AcceptsInfiniteRendererDisposeTimeout()
    {
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);

        builder.ConfigureBlazor(options => options.RendererDisposeTimeout = Timeout.InfiniteTimeSpan);

        using var services = builder.Services.BuildServiceProvider();

        Assert.AreEqual(
            Timeout.InfiniteTimeSpan,
            services.GetRequiredService<IOptions<PhotinoBlazorOptions>>().Value.RendererDisposeTimeout);
    }

    [TestMethod]
    public void ConfigureBlazor_BindsInfiniteRendererDisposeTimeoutFromConfiguration()
    {
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);
        builder.Configuration["PhotinoX:Blazor:RendererDisposeTimeout"] = "-00:00:00.0010000";

        using var services = builder.Services.BuildServiceProvider();

        Assert.AreEqual(
            Timeout.InfiniteTimeSpan,
            services.GetRequiredService<IOptions<PhotinoBlazorOptions>>().Value.RendererDisposeTimeout);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    public void ConfigureBlazor_ThrowsWhenRendererDisposeTimeoutIsNotPositive(int seconds)
    {
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);

        builder.ConfigureBlazor(options => options.RendererDisposeTimeout = TimeSpan.FromSeconds(seconds));

        using var services = builder.Services.BuildServiceProvider();

        Assert.ThrowsExactly<OptionsValidationException>(() =>
            _ = services.GetRequiredService<IOptions<PhotinoBlazorOptions>>().Value);
    }

    [TestMethod]
    public void UseFileProvider_ReplacesDefaultFileProvider()
    {
        var expected = new NullFileProvider();
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);

        builder.UseFileProvider(_ => expected);

        using var services = builder.Services.BuildServiceProvider();
        var actual = services.GetRequiredService<IFileProvider>();

        Assert.AreSame(expected, actual);
    }

    [TestMethod]
    public void ConfigureBlazor_ThrowsWhenHostPageIsEmpty()
    {
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);

        builder.ConfigureBlazor(options => options.HostPage = string.Empty);

        using var services = builder.Services.BuildServiceProvider();

        Assert.ThrowsExactly<OptionsValidationException>(() =>
            _ = services.GetRequiredService<IOptions<PhotinoBlazorOptions>>().Value);
    }

    [TestMethod]
    public void ConfigureBlazor_ThrowsWhenAppBaseUriIsRelative()
    {
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);

        builder.ConfigureBlazor(options => options.AppBaseUri = new Uri("relative", UriKind.Relative));

        using var services = builder.Services.BuildServiceProvider();

        Assert.ThrowsExactly<OptionsValidationException>(() =>
            _ = services.GetRequiredService<IOptions<PhotinoBlazorOptions>>().Value);
    }

    [TestMethod]
    [DataRow("https://app.local/")]
    [DataRow("http://localhost/")]
    [DataRow("file:///C:/app/")]
    [DataRow("app://localhost/sub")]
    [DataRow("app://localhost/?query=1")]
    [DataRow("app://localhost/#fragment")]
    public void ConfigureBlazor_ThrowsWhenAppBaseUriIsNotUsable(string appBaseUri)
    {
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);

        builder.ConfigureBlazor(options => options.AppBaseUri = new Uri(appBaseUri));

        using var services = builder.Services.BuildServiceProvider();

        Assert.ThrowsExactly<OptionsValidationException>(() =>
            _ = services.GetRequiredService<IOptions<PhotinoBlazorOptions>>().Value);
    }

    [TestMethod]
    [DataRow("app://localhost/")]
    [DataRow("custom://host/sub/")]
    public void ConfigureBlazor_AcceptsCustomSchemeBaseUri(string appBaseUri)
    {
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);

        builder.ConfigureBlazor(options => options.AppBaseUri = new Uri(appBaseUri));

        using var services = builder.Services.BuildServiceProvider();

        Assert.AreEqual(new Uri(appBaseUri), services.GetRequiredService<IOptions<PhotinoBlazorOptions>>().Value.AppBaseUri);
    }

    [TestMethod]
    public void Build_ThrowsWhenRootComponentsAreEmpty()
    {
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => builder.Build());

        Assert.AreEqual("At least one root component must be configured before building the application.", exception.Message);
    }

    [TestMethod]
    public void Build_ThrowsWhenRootComponentTypeIsMissing()
    {
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);

        builder.RootComponents.Add(new RootComponent
        {
            Selector = "app"
        });

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => builder.Build());

        Assert.AreEqual("RootComponent requires ComponentType.", exception.Message);
    }

    [TestMethod]
    public void Build_ThrowsWhenRootComponentSelectorIsEmpty()
    {
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);

        builder.RootComponents.Add(new RootComponent
        {
            ComponentType = typeof(TestComponent),
            Selector = string.Empty
        });

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => builder.Build());

        Assert.AreEqual("RootComponent requires Selector.", exception.Message);
    }

    [TestMethod]
    public void Build_ThrowsWhenRootComponentSelectorsAreDuplicated()
    {
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);

        builder.RootComponents.Add(new RootComponent
        {
            ComponentType = typeof(TestComponent),
            Selector = "#app"
        });
        builder.RootComponents.Add(new RootComponent
        {
            ComponentType = typeof(TestComponent),
            Selector = "#app"
        });

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => builder.Build());

        Assert.AreEqual("There is already a root component with selector '#app'.", exception.Message);
    }

    [TestMethod]
    public async Task Build_MainWindowSharesBuilderJSComponentStore()
    {
        PhotinoBlazorAppBuilder? builder = null;

        await using var host = BlazorAppTestHost.Create(b =>
        {
            builder = b;
            b.RootComponents.Add<TestComponent>("#app");
        });

        Assert.IsNotNull(builder);
        Assert.AreSame(builder.RootComponents.JSComponents, host.App.MainBlazorWindow.RootComponents.JSComponents);
    }

    [TestMethod]
    public async Task CreateWindow_SeparateWindowGetsOwnJSComponentStore()
    {
        await using var host = BlazorAppTestHost.Create(b => b.RootComponents.Add<TestComponent>("#app"));

        var mainStore = host.App.MainBlazorWindow.RootComponents.JSComponents;
        var secondWindow = host.App.CreateWindow<TestComponent>("#app");

        Assert.AreNotSame(mainStore, secondWindow.RootComponents.JSComponents);
    }

    [TestMethod]
    public void Build_DoesNotInvokeBeforeDisposeCallbacksWhenInitializationFails()
    {
        var callbackInvoked = false;
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);
        builder.RootComponents.Add<TestComponent>("#app");
        builder.ConfigureMainWindow(_ => throw new InvalidOperationException("Initialization failed."));
        builder.ConfigureBeforeDispose(_ => callbackInvoked = true);

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => builder.Build());

        Assert.AreEqual("Initialization failed.", exception.Message);
        Assert.IsFalse(callbackInvoked);
    }

    [TestMethod]
    public async Task Build_Failure_AllowsSubsequentBuild()
    {
        var failingBuilder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);
        failingBuilder.RootComponents.Add<TestComponent>("#app");
        failingBuilder.ConfigureMainWindow(_ => throw new InvalidOperationException("Initialization failed."));

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => failingBuilder.Build());
        Assert.AreEqual("Initialization failed.", exception.Message);

        var second = BlazorAppTestHost.Create(builder => builder.RootComponents.Add<TestComponent>("#app"));
        await second.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        // Disposing the second application releases the process-wide registration through its instance,
        // so a third application can be built.
        await using var third = BlazorAppTestHost.Create(builder => builder.RootComponents.Add<TestComponent>("#app"));
    }

    [TestMethod]
    public async Task Build_RegistersBeforeDisposeCallbacksAfterSuccessfulInitialization()
    {
        var callbackInvoked = false;
        var host = BlazorAppTestHost.Create(builder =>
        {
            builder.RootComponents.Add<TestComponent>("#app");
            builder.ConfigureBeforeDispose(_ => callbackInvoked = true);
        });

        await host.DisposeAsync();

        Assert.IsTrue(callbackInvoked);
    }

    [TestMethod]
    public void Build_ConfigureMainWindowFailure_PropagatesException()
    {
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);
        builder.RootComponents.Add<TestComponent>("#app");
        builder.ConfigureMainWindow(_ => throw new InvalidOperationException("Configure failed."));

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => builder.Build());

        Assert.AreEqual("Configure failed.", exception.Message);
    }

    [TestMethod]
    public async Task Build_WithCustomServiceProviderFactory_ResolvesWindowServicesAndDisposesResources()
    {
        var factory = new CustomServiceProviderFactory();
        var applicationServiceDisposed = false;
        var windowServiceDisposed = false;
        var configureCalled = false;

        var host = BlazorAppTestHost.Create(builder =>
        {
            builder.RootComponents.Add<TestComponent>("#app");
            builder.Services.AddSingleton(_ => new TrackedApplicationService(() => applicationServiceDisposed = true));
            builder.Services.AddScoped(_ => new TrackedWindowService(() => windowServiceDisposed = true));
            builder.ConfigureContainer(factory, container =>
            {
                configureCalled = true;
                container.Configured = true;
            });
        });

        var disposed = false;
        try
        {
            Assert.IsTrue(configureCalled);
            Assert.IsNotNull(factory.LastBuilder);
            Assert.IsTrue(factory.LastBuilder.Configured);
            Assert.IsNotNull(factory.LastProvider);
            Assert.IsInstanceOfType<CustomRootServiceProvider>(host.App.Services);

            var windowServices = host.App.MainBlazorWindow.WindowServices;
            var client = windowServices.GetRequiredService<HttpClient>();
            var windowBinding = windowServices.GetRequiredService<PhotinoBlazorWindowScopeContext>().WindowBinding;
            _ = windowServices.GetRequiredService<TrackedWindowService>();
            _ = host.App.Services.GetRequiredService<TrackedApplicationService>();

            Assert.AreEqual(new Uri("app://localhost/"), client.BaseAddress);
            Assert.AreSame(windowBinding, windowServices.GetRequiredService<PhotinoBlazorWindowScopeContext>().WindowBinding);

            using (var nestedScope = windowServices.CreateScope())
            {
                var nestedClient = nestedScope.ServiceProvider.GetRequiredService<HttpClient>();

                Assert.AreNotSame(client, nestedClient);
                Assert.AreEqual(client.BaseAddress, nestedClient.BaseAddress);
                Assert.AreSame(windowBinding, nestedScope.ServiceProvider.GetRequiredService<PhotinoBlazorWindowScopeContext>().WindowBinding);
            }

            await host.DisposeAsync();
            disposed = true;

            Assert.IsTrue(windowServiceDisposed);
            Assert.IsTrue(applicationServiceDisposed);
            Assert.IsTrue(factory.LastProvider.IsDisposed);
        }
        finally
        {
            if (!disposed)
                await host.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task Build_WithCustomServiceProviderFactory_UserHttpClientRegistrationWins()
    {
        var userClient = new HttpClient();
        await using var host = BlazorAppTestHost.Create(builder =>
        {
            builder.RootComponents.Add<TestComponent>("#app");
            builder.Services.AddScoped(_ => userClient);
            builder.ConfigureContainer(new CustomServiceProviderFactory());
        });

        var client = host.App.MainBlazorWindow.WindowServices.GetRequiredService<HttpClient>();

        Assert.AreSame(userClient, client);
    }

    [TestMethod]
    public void Build_WindowCreationFailureDisposesWindowServices()
    {
        var disposed = false;
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);
        builder.RootComponents.Add<TestComponent>("#app");
        builder.Services.AddScoped(_ => new TrackedWindowService(() => disposed = true));
        builder.Services.AddScoped<IFileProvider>(sp =>
        {
            _ = sp.GetRequiredService<TrackedWindowService>();
            throw new InvalidOperationException("File provider failed.");
        });

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => builder.Build());

        Assert.AreEqual("File provider failed.", exception.Message);
        Assert.IsTrue(disposed);
    }

    private sealed class TrackedWindowService(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private sealed class TrackedApplicationService(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private sealed class TestComponent : ComponentBase;
}