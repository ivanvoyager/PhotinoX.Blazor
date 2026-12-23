using System.Net;

namespace Photino.Blazor;

/// <summary>
/// Owns the shared HTTP message handler used by window-scoped HttpClients.
/// </summary>
internal sealed class PhotinoHttpMessageHandlerProvider : IDisposable
{
    /// <summary>
    /// Initializes a new provider with a shared <see cref="SocketsHttpHandler"/>.
    /// </summary>
    public PhotinoHttpMessageHandlerProvider()
    {
        Handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(15)
        };
    }

    /// <summary>
    /// Gets the shared handler used for outbound HTTP requests.
    /// </summary>
    internal SocketsHttpHandler Handler { get; }

    /// <inheritdoc />
    public void Dispose() => Handler.Dispose();
}
