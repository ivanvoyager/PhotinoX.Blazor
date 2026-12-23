namespace Photino.Blazor;

internal static class UriExtensions
{
    extension(Uri uri)
    {
        internal bool IsApplicationUri(Uri appBaseUri)
        {
            return uri.IsAbsoluteUri && appBaseUri.IsBaseOf(uri);
        }

        internal bool IsAllowedExternalUri(IReadOnlySet<string> allowedSchemes)
        {
            return uri.IsAbsoluteUri && allowedSchemes.Contains(uri.Scheme);
        }

        // PhotinoWindow.RegisterCustomSchemeHandler rejects these schemes.
        internal bool IsCustomScheme()
        {
            return uri.Scheme != Uri.UriSchemeHttp
                && uri.Scheme != Uri.UriSchemeHttps
                && uri.Scheme != Uri.UriSchemeFile;
        }

        // Without a trailing slash, Uri.IsBaseOf treats sibling paths (app://localhost/other for
        // app://localhost/app) as part of the application.
        internal bool IsBaseUri()
        {
            return uri.AbsolutePath.EndsWith('/')
                && string.IsNullOrEmpty(uri.Query)
                && string.IsNullOrEmpty(uri.Fragment);
        }

        // The browser may report the startup document with a different fragment than the one
        // requested in StartUrl, while scheme, authority, path and query still identify it.
        internal bool MatchesIgnoringFragment(Uri other)
        {
            return uri.IsAbsoluteUri
                && other.IsAbsoluteUri
                && Uri.Compare(
                    uri,
                    other,
                    UriComponents.SchemeAndServer | UriComponents.PathAndQuery,
                    UriFormat.UriEscaped,
                    StringComparison.Ordinal) == 0;
        }
    }
}