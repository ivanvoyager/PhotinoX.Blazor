using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;

namespace Photino.Blazor;

/// <summary>
/// Provides window-scoped services and associates the underlying service scope with the Blazor window's
/// resource handler and application base URI.
/// </summary>
/// <remarks>
/// <para>
/// The provider owns its own service scope and keeps a registry of nested scopes created through
/// <see cref="CreateScope"/>. Blazor creates one nested scope per attached page and normally disposes it
/// after the page renderer; the registry is a fallback so a scope Blazor could not dispose is still released
/// when the window is disposed.
/// </para>
/// <para>
/// The first call to <see cref="Dispose"/> or <see cref="DisposeAsync"/> starts disposal; later calls on the
/// same provider do nothing. A scope is therefore never released twice, and synchronous and asynchronous
/// disposal never compete for it.
/// </para>
/// <para>
/// A nested scope stays in the registry until its disposal has actually finished, and every
/// <see cref="DisposeAsync"/> caller observes the same completion. Disposing a parent therefore also waits for
/// nested scopes that were already being disposed when the parent disposal started.
/// </para>
/// </remarks>
internal sealed class PhotinoWindowServiceProvider : IKeyedServiceProvider, IServiceScopeFactory, IServiceScope, IAsyncDisposable
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IServiceScope _scope;
    private readonly IPhotinoWebResourceHandler _resourceHandler;
    private readonly Uri _appBaseUri;
    private readonly PhotinoWindowServiceProvider? _parent;
#if NET9_0_OR_GREATER
    private readonly Lock _gate = new();
#else
    private readonly object _gate = new();
#endif
    private List<PhotinoWindowServiceProvider>? _children;
    private TaskCompletionSource? _disposeCompletion;
    private List<Exception>? _disposeExceptions;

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
            appBaseUri ?? throw new ArgumentNullException(nameof(appBaseUri)),
            parent: null)
    {
    }

    /// <summary>
    /// Initializes a window service provider for a nested scope, sharing the resource handler, base URI,
    /// and scope factory with the parent provider.
    /// </summary>
    /// <param name="scopeFactory">The underlying scope factory used to create the new scope.</param>
    /// <param name="resourceHandler">The resource handler exposed for this window.</param>
    /// <param name="appBaseUri">The application base URI used as the HttpClient base address.</param>
    /// <param name="parent">The provider that created and tracks this nested scope.</param>
    private PhotinoWindowServiceProvider(
        IServiceScopeFactory scopeFactory,
        IPhotinoWebResourceHandler resourceHandler,
        Uri appBaseUri,
        PhotinoWindowServiceProvider? parent)
    {
        _scopeFactory = scopeFactory;
        _scope = scopeFactory.CreateScope();
        _resourceHandler = resourceHandler;
        _appBaseUri = appBaseUri;
        _parent = parent;
        ConfigureScopeContext();
    }

    /// <summary>
    /// Gets a value indicating whether this provider has started disposal.
    /// </summary>
    private bool IsDisposed => Volatile.Read(ref _disposeCompletion) is not null;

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
    /// <remarks>
    /// The nested scope is registered with this provider and released by it when the scope was not disposed
    /// by its own owner. Nested scopes cannot be created once disposal has started. A scope created while
    /// disposal starts is released before the call fails; a failure of that cleanup is traced and does not
    /// replace the <see cref="ObjectDisposedException"/> that reports why no scope was returned.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">Thrown when this provider has already started disposal.</exception>
    public IServiceScope CreateScope()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        var child = new PhotinoWindowServiceProvider(_scopeFactory, _resourceHandler, _appBaseUri, this);

        var registered = false;
        lock (_gate)
        {
            if (!IsDisposed)
            {
                (_children ??= []).Add(child);
                registered = true;
            }
        }

        if (!registered)
        {
            // Disposal started while this scope was being created. The new scope is not registered with this
            // provider, so release it here and keep the cleanup failure from replacing the original reason.
            try
            {
                child.Dispose();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Error disposing Photino window service scope created during disposal: {ex}");
            }
        }

        ObjectDisposedException.ThrowIf(!registered, this);
        return child;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Releases the nested scopes that are still active and then this provider's own service scope.
    /// Failures are collected so every remaining scope is released; a single failure is rethrown as is,
    /// several are rethrown as an <see cref="AggregateException"/>. A call that finds disposal already
    /// started returns without waiting for its completion.
    /// </remarks>
    public void Dispose()
    {
        if (!TryBeginDispose(out var children, out var completion))
            return;

        List<Exception>? exceptions = null;

        try
        {
            foreach (var child in children)
            {
                try
                {
                    child.Dispose();
                }
                catch (Exception ex)
                {
                    (exceptions ??= []).Add(ex);
                }
            }

            try
            {
                _scope.Dispose();
            }
            catch (Exception ex)
            {
                (exceptions ??= []).Add(ex);
            }
        }
        finally
        {
            CompleteDisposal(completion, exceptions);
        }

        ThrowIfFailed(exceptions);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Releases the nested scopes that are still active and then this provider's own service scope,
    /// preferring asynchronous disposal when a scope supports it. Failures are collected so every remaining
    /// scope is released; a single failure is rethrown as is, several are rethrown as an
    /// <see cref="AggregateException"/>. A call that finds disposal already started waits for that disposal,
    /// including nested scopes that were already being disposed, and reports its result.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        if (!TryBeginDispose(out var children, out var completion))
        {
            await completion.Task.ConfigureAwait(false);
            ThrowIfFailed(Volatile.Read(ref _disposeExceptions));
            return;
        }

        List<Exception>? exceptions = null;

        try
        {
            foreach (var child in children)
            {
                try
                {
                    await child.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    (exceptions ??= []).Add(ex);
                }
            }

            try
            {
                if (_scope is IAsyncDisposable asyncDisposable)
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                else
                    _scope.Dispose();
            }
            catch (Exception ex)
            {
                (exceptions ??= []).Add(ex);
            }
        }
        finally
        {
            CompleteDisposal(completion, exceptions);
        }

        ThrowIfFailed(exceptions);
    }

    /// <summary>
    /// Atomically starts disposal of this provider and takes over the nested scopes that are still active,
    /// including scopes whose own disposal has already started.
    /// </summary>
    /// <param name="children">The nested scopes to release, if this call started disposal.</param>
    /// <param name="completion">The completion source shared by every caller of disposal on this provider.</param>
    /// <returns>
    /// <see langword="true"/> if this call started disposal; <see langword="false"/> when disposal has
    /// already started by another call, in which case the provider must not touch its scopes again.
    /// </returns>
    private bool TryBeginDispose(out PhotinoWindowServiceProvider[] children, out TaskCompletionSource completion)
    {
        lock (_gate)
        {
            if (_disposeCompletion is not null)
            {
                children = [];
                completion = _disposeCompletion;
                return false;
            }

            completion = _disposeCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            children = _children is { Count: > 0 } ? [.. _children] : [];
            _children = null;
        }

        return true;
    }

    /// <summary>
    /// Publishes the disposal result, unregisters this scope from its parent and completes the shared
    /// disposal source once the service scope has been released.
    /// </summary>
    /// <param name="completion">The completion source owned by the caller that started disposal.</param>
    /// <param name="exceptions">The failures collected while releasing scopes.</param>
    private void CompleteDisposal(TaskCompletionSource completion, List<Exception>? exceptions)
    {
        Volatile.Write(ref _disposeExceptions, exceptions);
        _parent?.RemoveChild(this);
        completion.TrySetResult();
    }

    /// <summary>
    /// Removes a nested scope whose disposal has finished from this provider's registry.
    /// </summary>
    /// <param name="child">The nested scope whose disposal finished.</param>
    private void RemoveChild(PhotinoWindowServiceProvider child)
    {
        lock (_gate)
            _children?.Remove(child);
    }

    /// <summary>
    /// Rethrows the failures collected while releasing scopes.
    /// </summary>
    /// <param name="exceptions">The collected failures, if any.</param>
    private static void ThrowIfFailed(List<Exception>? exceptions)
    {
        if (exceptions is null)
            return;

        if (exceptions.Count == 1)
            ExceptionDispatchInfo.Capture(exceptions[0]).Throw();

        throw new AggregateException("One or more Photino window service scopes failed to dispose.", exceptions);
    }

    /// <summary>
    /// Associates the window resource handler and application base URI with the window context of the new scope.
    /// </summary>
    /// <remarks>
    /// When the context cannot be resolved or configured, the scope is released and the failure is rethrown.
    /// </remarks>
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
