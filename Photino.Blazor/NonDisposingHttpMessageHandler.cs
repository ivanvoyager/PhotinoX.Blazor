namespace Photino.Blazor;

/// <summary>
/// Wraps a shared HTTP message handler without taking ownership of it.
/// </summary>
internal sealed class NonDisposingHttpMessageHandler : HttpMessageHandler
{
    private readonly HttpMessageInvoker _invoker;

    /// <summary>
    /// Initializes a new non-owning wrapper around the specified handler.
    /// </summary>
    /// <param name="innerHandler">The shared handler that must outlive this wrapper.</param>
    public NonDisposingHttpMessageHandler(HttpMessageHandler innerHandler)
    {
        ArgumentNullException.ThrowIfNull(innerHandler);

        _invoker = new HttpMessageInvoker(innerHandler, disposeHandler: false);
    }

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        return _invoker.SendAsync(request, cancellationToken);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _invoker.Dispose();

        base.Dispose(disposing);
    }
}
