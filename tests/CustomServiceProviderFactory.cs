using Microsoft.Extensions.DependencyInjection;

namespace PhotinoX.Blazor.Tests;

internal sealed class CustomServiceProviderFactory : IServiceProviderFactory<CustomServiceProviderFactory.ContainerBuilder>
{
    public ContainerBuilder? LastBuilder { get; private set; }

    public CustomRootServiceProvider? LastProvider { get; private set; }

    public ContainerBuilder CreateBuilder(IServiceCollection services)
    {
        LastBuilder = new ContainerBuilder(services);
        return LastBuilder;
    }

    public IServiceProvider CreateServiceProvider(ContainerBuilder containerBuilder)
    {
        LastProvider = containerBuilder.Build();
        return LastProvider;
    }

    public sealed class ContainerBuilder(IServiceCollection services)
    {
        public IServiceCollection Services { get; } = services;

        public bool Configured { get; set; }

        internal CustomRootServiceProvider Build()
        {
            var provider = Services.BuildServiceProvider();
            return new CustomRootServiceProvider(provider);
        }
    }
}

internal sealed class CustomRootServiceProvider : IServiceProvider, IServiceScopeFactory, IDisposable, IAsyncDisposable
{
    private readonly ServiceProvider _root;
    private readonly IServiceScopeFactory _scopeFactory;

    public CustomRootServiceProvider(ServiceProvider root)
    {
        _root = root;
        _scopeFactory = root.GetRequiredService<IServiceScopeFactory>();
    }

    public bool IsDisposed { get; private set; }

    public object? GetService(Type serviceType)
    {
        if (serviceType == typeof(IServiceProvider) || serviceType == typeof(IServiceScopeFactory))
            return this;

        return _root.GetService(serviceType);
    }

    public IServiceScope CreateScope()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return new CustomServiceScope(_scopeFactory.CreateScope());
    }

    public void Dispose()
    {
        if (IsDisposed)
            return;

        IsDisposed = true;
        _root.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (IsDisposed)
            return;

        IsDisposed = true;
        await _root.DisposeAsync().ConfigureAwait(false);
    }
}

internal sealed class CustomServiceScope : IServiceScope, IAsyncDisposable
{
    private readonly IServiceScope _scope;

    public CustomServiceScope(IServiceScope scope)
    {
        _scope = scope;
        ServiceProvider = new CustomScopeServiceProvider(scope.ServiceProvider);
    }

    public IServiceProvider ServiceProvider { get; }

    public bool IsDisposed { get; private set; }

    public void Dispose()
    {
        if (IsDisposed)
            return;

        IsDisposed = true;
        _scope.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (IsDisposed)
            return;

        IsDisposed = true;
        if (_scope is IAsyncDisposable asyncDisposable)
            await asyncDisposable.DisposeAsync().ConfigureAwait(false);
        else
            _scope.Dispose();
    }
}

internal sealed class CustomScopeServiceProvider(IServiceProvider inner) : IServiceProvider
{
    public object? GetService(Type serviceType)
    {
        if (serviceType == typeof(IServiceProvider))
            return this;

        return inner.GetService(serviceType);
    }
}
