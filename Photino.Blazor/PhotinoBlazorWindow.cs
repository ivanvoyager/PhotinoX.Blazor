using Microsoft.AspNetCore.Components;
using Photino.NET;

namespace Photino.Blazor;

/// <summary>
/// Represents a Photino window that hosts Blazor content.
/// </summary>
public sealed partial class PhotinoBlazorWindow : IPhotinoWebResourceHandler
{
    private readonly PhotinoWindowServiceProvider _services;
    private readonly HashSet<string> _externalUriSchemes;
    private bool _isStarted;
    private bool _areRootComponentsAttached;
    private int _disposed;
    private bool _suppressNextUrlLoading;

    internal PhotinoBlazorWindow(
        PhotinoWindow window,
        PhotinoWebViewManager webViewManager,
        RootComponentsCollection rootComponents,
        PhotinoWindowServiceProvider services,
        PhotinoBlazorOptions options)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(webViewManager);
        ArgumentNullException.ThrowIfNull(rootComponents);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        Window = window;
        WebViewManager = webViewManager;
        RootComponents = rootComponents;
        _services = services;
        _externalUriSchemes = new HashSet<string>(options.ExternalUriSchemes, StringComparer.OrdinalIgnoreCase);

        Window.NavigationStarting += OnNavigationStarting;
        Window.NewWindowRequested += OnNewWindowRequested;
    }

    /// <summary>
    /// Gets the native Photino window.
    /// </summary>
    public PhotinoWindow Window { get; }

    /// <summary>
    /// Gets the root components configured for this window. Root components should be configured before <see cref="Show"/> is called.
    /// </summary>
    public RootComponentsCollection RootComponents { get; }

    internal PhotinoWebViewManager WebViewManager { get; }

    /// <summary>
    /// Occurs before the Blazor WebView loads a top-level URL.
    /// </summary>
    /// <remarks>
    /// Anchor tags with <c>target="_blank"</c> and JavaScript <c>window.open(...)</c>
    /// are opened externally and do not raise this event.
    /// </remarks>
    public event EventHandler<UrlLoadingEventArgs>? UrlLoading;

    private void OnNavigationStarting(object? sender, NavigationStartingEventArgs e)
    {
        if (_suppressNextUrlLoading)
        {
            _suppressNextUrlLoading = false;
            return;
        }

        var args = UrlLoadingEventArgs.CreateWithDefaultLoadingStrategy(e.Uri, WebViewManager.AppOriginUri);
        UrlLoading?.Invoke(this, args);

        switch (args.UrlLoadingStrategy)
        {
            case UrlLoadingStrategy.OpenInWebView:
                e.Cancel = false;
                break;

            case UrlLoadingStrategy.OpenExternally:
                e.Cancel = true;
                TryOpenExternally(args.Url);
                break;

            case UrlLoadingStrategy.CancelLoad:
                e.Cancel = true;
                break;

            default:
                e.Cancel = true;
                Window.Log($"Unsupported URL loading strategy: {args.UrlLoadingStrategy}.");
                break;
        }
    }

    private void OnNewWindowRequested(object? sender, NewWindowRequestedEventArgs e)
    {
        // Application URLs use a scheme that only this WebView can resolve, so the operating system cannot open them.
        if (IsApplicationUri(e.Uri, WebViewManager.AppOriginUri))
        {
            Window.Log($"Ignored new window request for application URL: {e.Uri}.");
            return;
        }

        TryOpenExternally(e.Uri);
    }

    internal static bool IsApplicationUri(Uri uri, Uri appBaseUri)
    {
        return uri.IsAbsoluteUri && appBaseUri.IsBaseOf(uri);
    }

    internal static bool IsAllowedExternalUri(Uri uri, IReadOnlySet<string> allowedSchemes)
    {
        return uri.IsAbsoluteUri && allowedSchemes.Contains(uri.Scheme);
    }

    private bool TryOpenExternally(Uri uri)
    {
        // Shell execution runs whatever the OS associates with the URI (executables for file:, protocol handlers
        // for custom schemes), so only explicitly allowed schemes may leave the WebView.
        if (!IsAllowedExternalUri(uri, _externalUriSchemes))
        {
            Window.Log($"Refused to open URL externally because its scheme is not allowed: {uri}.");
            return false;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true
            });

            return true;
        }
        catch (Exception ex)
        {
            Window.Log($"Failed to open URL externally: {uri}. {ex}");
            return false;
        }
    }

    /// <summary>
    /// Starts the Blazor content without showing the native window.
    /// </summary>
    internal void Start()
    {
        ThrowIfDisposed();

        if (_isStarted)
            return;

        _isStarted = true;

        try
        {
            if (string.IsNullOrWhiteSpace(Window.StartUrl))
                Window.StartUrl = "/";

            if (RootComponents.Count == 0)
                ThrowRootComponentsNotConfigured();

            AttachRootComponentsAsync().GetAwaiter().GetResult();

            _suppressNextUrlLoading = true;
            WebViewManager.Navigate(Window.StartUrl);
        }
        catch
        {
            _isStarted = false;
            throw;
        }
    }

    /// <summary>
    /// Starts the Blazor content and shows the native window on the current thread.
    /// </summary>
    /// <remarks>
    /// On Windows, the calling thread must be an STA thread. Use <see cref="PhotinoBlazorApp.Run"/>
    /// to run the main application window with automatic STA thread handling.
    /// On macOS and Linux, initial native window creation must run on the process main thread.
    /// </remarks>
    public void Show()
    {
        Start();
        Window.Show();
    }

    /// <inheritdoc />
    public Stream? HandleWebRequest(string url, out string? contentType)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            contentType = null;
            return null;
        }

        return WebViewManager.HandleWebRequestCore(url, out contentType);
    }

    internal Stream? HandleWebRequest(object? sender, string scheme, string url, out string? contentType)
    {
        _ = sender;
        _ = scheme;

        return HandleWebRequest(url, out contentType);
    }

    internal async ValueTask DisposeAsyncCore()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Window.NavigationStarting -= OnNavigationStarting;
        Window.NewWindowRequested -= OnNewWindowRequested;

        try
        {
            // The closed handler runs on the dispatcher thread while the application run
            // context is current. Clearing it for the synchronous start of the framework
            // disposal keeps its internal awaits from capturing a context that is invalidated
            // when the native loop exits.
            await InvokeWithoutSynchronizationContext(WebViewManager.DisposeAsync).ConfigureAwait(false);
        }
        finally
        {
            await _services.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task AttachRootComponentsAsync()
    {
        if (_areRootComponentsAttached)
            return;

        try
        {
            foreach (var component in RootComponents)
            {
                component.Validate();

                var parameters = component.Parameters is null
                    ? ParameterView.Empty
                    : ParameterView.FromDictionary(component.Parameters);

                await WebViewManager.Dispatcher.InvokeAsync(() =>
                    WebViewManager.AddRootComponentAsync(component.ComponentType, component.Selector, parameters));
            }

            _areRootComponentsAttached = true;
        }
        catch
        {
            _areRootComponentsAttached = false;
            throw;
        }
    }
}