using System.Net;

namespace Photino.Blazor;

/// <summary>
/// Represents the result of a code-initiated resource request handled by a Photino window.
/// </summary>
/// <param name="StatusCode">The HTTP status code for the response.</param>
/// <param name="ContentType">The response content type, if available.</param>
/// <param name="Content">The response content stream, owned by the caller.</param>
internal readonly record struct PhotinoResourceRequestResult(
    HttpStatusCode StatusCode,
    string? ContentType,
    Stream Content);
