namespace Photino.Blazor;

/// <summary>
/// Keeps a stable <see cref="IPhotinoWebResourceHandler"/> reference for a Blazor window while the window
/// is being created and delegates requests to the owning <see cref="PhotinoBlazorWindow"/> once it is attached.
/// </summary>
/// <remarks>
/// The window service provider and its scoped <c>HttpClient</c> need a resource handler before the owning window
/// and its WebView manager exist, so the window is attached after construction.
/// </remarks>
internal sealed class PhotinoWindowResourceHandler : IPhotinoWebResourceHandler
{
    /// <summary>
    /// Gets the window that handles resource requests, or <see langword="null"/> until the window is attached.
    /// </summary>
    public PhotinoBlazorWindow? Handler { get; internal set; }

    /// <summary>
    /// Handles a web resource request by delegating to the owning window.
    /// </summary>
    /// <param name="url">The absolute request URL.</param>
    /// <param name="contentType">The response content type, if a resource was found.</param>
    /// <returns>
    /// A new response stream, or <see langword="null"/> when no window is attached or the request is not handled.
    /// </returns>
    public Stream? HandleWebRequest(string url, out string? contentType)
    {
        if (Handler is null)
        {
            contentType = null;
            return null;
        }

        return Handler.HandleWebRequest(url, out contentType);
    }
}
