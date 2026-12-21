using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Photino.Blazor;

/// <summary>
/// Provides window-scoped services and associates the underlying service scope with the Blazor window's
/// resource handler and application base URI.
/// </summary>
internal sealed class PhotinoWindowServiceProvider : IKeyedServiceProvider, IServiceScopeFactory, IServiceScope, IAsyncDisposable
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IServiceScope _scope;
    private readonly IPhotinoWebResourceHandler _resourceHandler;
    private readonly Uri _appBaseUri;

    /// <summary>
    /// Initializes a new window service provider and creates its underlying service scope.
    /// </summary>
    /// <param name="rootServices">The application root services.</param>
    /// <param name="resourceHandler">The resource handler exposed for this window.</param>
    /// <param name="appBaseUri">The application base URI used as the HttpClient base address.</param>
    internal PhotinoWindowServiceProvider(IServiceProvider rootServices, IPhotinoWebResourceHandler resourceHandler, Uri appBaseUri)
        : this(
            (rootServices ?? throw new ArgumentNullException(nameof(rootServices))).GetRequiredService<IServiceScopeFactory>(),
            resourceHandler ?? throw new ArgumentNullException(nameof(resourceHandler)),
            appBaseUri ?? throw new ArgumentNullException(nameof(appBaseUri)))
    {
    }

    /// <summary>
    /// Initializes a window service provider for a nested scope, sharing the resource handler, base URI,
    /// and scope factory with the parent provider.
    /// </summary>
    /// <param name="scopeFactory">The underlying scope factory used to create the new scope.</param>
    /// <param name="resourceHandler">The resource handler exposed for this window.</param>
    /// <param name="appBaseUri">The application base URI used as the HttpClient base address.</param>
    private PhotinoWindowServiceProvider(IServiceScopeFactory scopeFactory, IPhotinoWebResourceHandler resourceHandler, Uri appBaseUri)
    {
        _scopeFactory = scopeFactory;
        _scope = scopeFactory.CreateScope();
        _resourceHandler = resourceHandler;
        _appBaseUri = appBaseUri;
        ConfigureScopeContext();
    }

    /// <inheritdoc />
    public IServiceProvider ServiceProvider => this;

    /// <inheritdoc />
    public object? GetService(Type serviceType)
    {
        if (serviceType == typeof(IServiceProvider))
            return this;

        if (serviceType == typeof(IServiceScopeFactory))
            return this;

        return _scope.ServiceProvider.GetService(serviceType);
    }

    /// <inheritdoc />
    public object? GetKeyedService(Type serviceType, object? serviceKey)
    {
        if (serviceKey is null)
            return GetService(serviceType);

        return _scope.ServiceProvider is IKeyedServiceProvider keyedServiceProvider
            ? keyedServiceProvider.GetKeyedService(serviceType, serviceKey)
            : null;
    }

    /// <inheritdoc />
    public object GetRequiredKeyedService(Type serviceType, object? serviceKey)
    {
        if (serviceKey is null)
            return this.GetRequiredService(serviceType);

        if (_scope.ServiceProvider is IKeyedServiceProvider keyedServiceProvider)
            return keyedServiceProvider.GetRequiredKeyedService(serviceType, serviceKey);

        throw new InvalidOperationException($"The service provider does not support keyed services for type '{serviceType}'.");
    }

    /// <summary>
    /// Creates a nested scope whose services inherit the owning window's resource handler and base URI.
    /// </summary>
    /// <returns>A new window service provider for the nested scope.</returns>
    public IServiceScope CreateScope()
    {
        return new PhotinoWindowServiceProvider(_scopeFactory, _resourceHandler, _appBaseUri);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _scope.Dispose();
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (_scope is IAsyncDisposable asyncDisposable)
            return asyncDisposable.DisposeAsync();

        _scope.Dispose();
        return default;
    }

    private void ConfigureScopeContext()
    {
        try
        {
            if (_scope.ServiceProvider.GetService<PhotinoWindowContext>() is { } context)
                context.Configure(_resourceHandler, _appBaseUri);
        }
        catch
        {
            try
            {
                _scope.Dispose();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Error disposing Photino window service scope after initialization failure: {ex}");
            }

            throw;
        }
    }
}
