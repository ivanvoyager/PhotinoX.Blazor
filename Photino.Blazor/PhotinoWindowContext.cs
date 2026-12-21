namespace Photino.Blazor;

/// <summary>
/// Holds the window-scoped resource handler and application base URI used by window services.
/// </summary>
internal sealed class PhotinoWindowContext
{
    private IPhotinoWebResourceHandler? _resourceHandler;
    private Uri? _appBaseUri;

    /// <summary>
    /// Gets the resource handler for the owning Photino window.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the context has not been configured.</exception>
    internal IPhotinoWebResourceHandler ResourceHandler =>
        _resourceHandler ?? throw new InvalidOperationException("The Photino window context has not been configured.");

    /// <summary>
    /// Gets the application base URI for the owning Photino window.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the context has not been configured.</exception>
    internal Uri AppBaseUri =>
        _appBaseUri ?? throw new InvalidOperationException("The Photino window context has not been configured.");

    /// <summary>
    /// Associates the context with the window resource handler and application base URI.
    /// </summary>
    /// <param name="resourceHandler">The resource handler for the window.</param>
    /// <param name="appBaseUri">The application base URI.</param>
    internal void Configure(IPhotinoWebResourceHandler resourceHandler, Uri appBaseUri)
    {
        ArgumentNullException.ThrowIfNull(resourceHandler);
        ArgumentNullException.ThrowIfNull(appBaseUri);

        _resourceHandler = resourceHandler;
        _appBaseUri = appBaseUri;
    }
}
