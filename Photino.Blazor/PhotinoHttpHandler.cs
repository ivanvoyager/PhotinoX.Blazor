using System.Net;
using System.Net.Http.Headers;

namespace Photino.Blazor;

/// <summary>
/// Handles HTTP requests for resources served by a Photino Blazor host.
/// </summary>
/// <remarks>
/// <para>
/// Requests using a Photino Blazor window's built-in resource handler are resolved against the window's
/// application origin: missing resources return 404, methods other than GET and HEAD return 405 with an
/// <c>Allow</c> header, HEAD returns metadata without a body, and external HTTP(S) requests are sent to the
/// inner handler. Custom <see cref="IPhotinoWebResourceHandler"/> implementations keep their legacy behavior.
/// </para>
/// <para>
/// The handler owns its <see cref="DelegatingHandler.InnerHandler"/>: disposing an <see cref="HttpClient"/>
/// created with disposal enabled also disposes the inner handler. Use <c>disposeHandler: false</c> or a
/// non-owning wrapper when the inner handler is shared.
/// </para>
/// </remarks>
public sealed class PhotinoHttpHandler : DelegatingHandler
{
    private readonly IPhotinoWebResourceHandler _resourceHandler;

    /// <summary>
    /// Initializes a new instance of the <see cref="PhotinoHttpHandler"/> class.
    /// </summary>
    /// <param name="resourceHandler">The Photino web resource handler.</param>
    public PhotinoHttpHandler(IPhotinoWebResourceHandler resourceHandler)
        : this(resourceHandler, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PhotinoHttpHandler"/> class.
    /// </summary>
    /// <param name="resourceHandler">The Photino web resource handler.</param>
    /// <param name="innerHandler">The inner HTTP handler used for requests not handled by Photino.</param>
    public PhotinoHttpHandler(IPhotinoWebResourceHandler resourceHandler, HttpMessageHandler? innerHandler)
    {
        ArgumentNullException.ThrowIfNull(resourceHandler);

        _resourceHandler = resourceHandler;

        // The last inner handler in the pipeline must be a real HTTP handler.
        // Use HttpClientHandler for requests that are not handled by Photino.
        InnerHandler = innerHandler ?? new HttpClientHandler();
    }

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        // HttpClient resolves RequestUri against BaseAddress; do not intercept non-absolute URIs.
        if (request.RequestUri is not { IsAbsoluteUri: true })
            return base.SendAsync(request, cancellationToken);

        var windowHandler = _resourceHandler switch
        {
            PhotinoWindowResourceHandler { Handler: { } window } => window,
            PhotinoBlazorWindow window => window,
            _ => null
        };

        if (windowHandler is not null)
            return SendWindowResourceRequestAsync(request, windowHandler, cancellationToken);

        var content = _resourceHandler.HandleWebRequest(
            request.RequestUri.AbsoluteUri,
            out var contentType);

        if (content is not null)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StreamContent(content)
            };

            SetContentType(response, contentType);
            return Task.FromResult(response);
        }

        return base.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// Handles a code-initiated resource request for the window's Blazor application origin.
    /// </summary>
    /// <param name="request">The HTTP request to handle.</param>
    /// <param name="windowHandler">The window that owns the application resources.</param>
    /// <param name="cancellationToken">The request cancellation token.</param>
    /// <returns>
    /// The resource response, or the inner handler's response for external HTTP(S) requests.
    /// </returns>
    /// <remarks>
    /// Requests outside the application origin use the inner handler only for HTTP(S); other schemes
    /// return 404. External HTTP(S) requests are forwarded before the window disposal check, so window
    /// disposal only stops serving the window's own application resources. Owned resources of a disposed
    /// window return 404 and accept only GET and HEAD; HEAD keeps the status and headers without returning
    /// the resource body.
    /// </remarks>
    private Task<HttpResponseMessage> SendWindowResourceRequestAsync(
        HttpRequestMessage request,
        PhotinoBlazorWindow windowHandler,
        CancellationToken cancellationToken)
    {
        var requestUri = request.RequestUri!;
        var webViewManager = windowHandler.WebViewManager;

        // Check ownership first: 405 applies only to resources of this window, and external HTTP(S)
        // requests must stay with the inner handler regardless of the window lifecycle state.
        if (!webViewManager.OwnsUri(requestUri, out var resourceUri))
        {
            // Only HTTP(S) requests outside the application origin belong to the network handler;
            // other schemes cannot be served by the inner HttpClientHandler.
            if (requestUri.Scheme == Uri.UriSchemeHttp || requestUri.Scheme == Uri.UriSchemeHttps)
                return base.SendAsync(request, cancellationToken);

            return Task.FromResult(CreateErrorResponse(request, HttpStatusCode.NotFound));
        }

        // A disposed window stops serving only its own application resources; external HTTP(S) requests
        // were already forwarded to the inner handler above. Keep this check after ownership.
        if (windowHandler.IsDisposed)
            return Task.FromResult(CreateErrorResponse(request, HttpStatusCode.NotFound));

        // Application resources are static files; there is no endpoint that could accept other methods.
        if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head)
            return Task.FromResult(CreateErrorResponse(request, HttpStatusCode.MethodNotAllowed));

        var resource = webViewManager.HandleOwnedResourceRequestCore(resourceUri, allowFallbackOnHostPage: false);
        if (resource is not { } response)
        {
            // Owned URLs normally produce a result (including the provider's 404); a null result is still 404.
            return Task.FromResult(CreateErrorResponse(request, HttpStatusCode.NotFound));
        }

        var httpResponse = new HttpResponseMessage(response.StatusCode)
        {
            RequestMessage = request
        };

        if (request.Method == HttpMethod.Head)
        {
            // HEAD returns metadata only; the resource body must not be sent to the client.
            response.Content.Dispose();
            httpResponse.Content = new ByteArrayContent([]);
        }
        else
        {
            httpResponse.Content = new StreamContent(response.Content);
        }

        SetContentType(httpResponse, response.ContentType);
        return Task.FromResult(httpResponse);
    }

    /// <summary>
    /// Creates an error response for a rejected application resource request.
    /// </summary>
    /// <param name="request">The request associated with the response.</param>
    /// <param name="statusCode">The HTTP status code for the response.</param>
    /// <returns>The created error response.</returns>
    private static HttpResponseMessage CreateErrorResponse(HttpRequestMessage request, HttpStatusCode statusCode)
    {
        var response = new HttpResponseMessage(statusCode)
        {
            RequestMessage = request
        };

        if (statusCode == HttpStatusCode.MethodNotAllowed)
        {
            // RFC 9110 requires the Allow header on 405 responses. System.Net.Http classifies it as
            // a content header, so an empty content collection must be attached to the response.
            response.Content = new ByteArrayContent([]);
            response.Content.Headers.TryAddWithoutValidation("Allow", "GET, HEAD");
        }

        return response;
    }

    /// <summary>
    /// Sets the response content type when the supplied value is a valid media type.
    /// </summary>
    /// <param name="response">The response whose content headers are updated.</param>
    /// <param name="contentType">The content type to apply, if available.</param>
    private static void SetContentType(HttpResponseMessage response, string? contentType)
    {
        if (!string.IsNullOrWhiteSpace(contentType) &&
            MediaTypeHeaderValue.TryParse(contentType, out var mediaType))
        {
            response.Content.Headers.ContentType = mediaType;
        }
    }
}
