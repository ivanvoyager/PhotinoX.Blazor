namespace Photino.Blazor;

/// <summary>
/// Handles web resource requests for a Photino Blazor host.
/// </summary>
public interface IPhotinoWebResourceHandler
{
    /// <summary>
    /// Handles a web resource request.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The handler can be called for any absolute request URI, including requests to external hosts.
    /// Implementations must return <see langword="null"/> unless they own the requested URL.
    /// </para>
    /// <para>
    /// Ownership of the returned stream transfers to the caller, which disposes it when the response is complete.
    /// Implementations must return a new stream for each request rather than a shared or cached stream.
    /// </para>
    /// </remarks>
    /// <param name="url">The absolute request URL.</param>
    /// <param name="contentType">The response content type, if available.</param>
    /// <returns>The response stream, or <see langword="null"/> if the request is not handled.</returns>
    Stream? HandleWebRequest(string url, out string? contentType);
}