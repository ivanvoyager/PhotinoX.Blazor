using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Photino.NET;

namespace Photino.Blazor;

/// <summary>
/// Represents a Photino window that hosts Blazor content.
/// </summary>
public sealed partial class PhotinoBlazorWindow
{
    private readonly PhotinoBlazorWindowServiceProvider _services;
    private readonly ILogger _logger;
    private readonly HashSet<string> _externalUriSchemes;
#if NET9_0_OR_GREATER
    private readonly Lock _disposeLock = new();
#else
    private readonly object _disposeLock = new();
#endif
    private bool _isStarted;
    private bool _areRootComponentsAttached;
    private TaskCompletionSource? _disposeCompletion;

    // The navigation to the startup URI bypasses UrlLoading exactly once.
    private Uri? _startupUri;

    internal PhotinoBlazorWindow(
        PhotinoWindow window,
        PhotinoWebViewManager webViewManager,
        RootComponentsCollection rootComponents,
        PhotinoBlazorWindowServiceProvider services,
        PhotinoBlazorOptions options,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(webViewManager);
        ArgumentNullException.ThrowIfNull(rootComponents);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        Window = window;
        WebViewManager = webViewManager;
        RootComponents = rootComponents;
        _services = services;
        _logger = logger;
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

    /// <summary>
    /// Gets the WebView manager for this Blazor window.
    /// </summary>
    internal PhotinoWebViewManager WebViewManager { get; }

    /// <summary>
    /// Gets a value indicating whether the window has started disposal.
    /// </summary>
    /// <remarks>
    /// This check rejects requests started after disposal; it does not synchronize requests that are
    /// already running concurrently with disposal.
    /// </remarks>
    internal bool IsDisposed => Volatile.Read(ref _disposeCompletion) is not null;

    /// <summary>
    /// Gets the window-scoped service provider for test access only.
    /// </summary>
    /// <remarks>
    /// This member exists only so tests can inspect window scope lifetime and service resolution.
    /// Do not use it outside tests.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    internal PhotinoBlazorWindowServiceProvider WindowServices => _services;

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
        if (_startupUri is { } startupUri && e.Uri.MatchesIgnoringFragment(startupUri))
        {
            _startupUri = null;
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
                _logger.LogWarning("Unsupported URL loading strategy: {UrlLoadingStrategy}.", args.UrlLoadingStrategy);
                break;
        }
    }

    private void OnNewWindowRequested(object? sender, NewWindowRequestedEventArgs e)
    {
        // Application URLs use a scheme that only this WebView can resolve, so the operating system cannot open them.
        if (e.Uri.IsApplicationUri(WebViewManager.AppOriginUri))
        {
            _logger.LogDebug("Ignored new window request for application URL: {Uri}.", e.Uri);
            return;
        }

        TryOpenExternally(e.Uri);
    }

    /// <summary>
    /// Tries to open the URI using the operating system's default handler.
    /// </summary>
    /// <param name="uri">The URI to open externally.</param>
    /// <returns>
    /// <see langword="true"/> if the URI scheme is allowed and the process was started; otherwise, <see langword="false"/>.
    /// </returns>
    /// <remarks>
    /// Only schemes in <see cref="PhotinoBlazorOptions.ExternalUriSchemes"/> may leave the WebView. Shell execution
    /// can run executables and registered protocol handlers, so other schemes are refused and logged.
    /// </remarks>
    private bool TryOpenExternally(Uri uri)
    {
        // Shell execution runs whatever the OS associates with the URI (executables for file:, protocol handlers
        // for custom schemes), so only explicitly allowed schemes may leave the WebView.
        if (!uri.IsAllowedExternalUri(_externalUriSchemes))
        {
            _logger.LogWarning("Refused to open URL externally because its scheme is not allowed: {Uri}.", uri);
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true
            });

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to open URL externally: {Uri}.", uri);
            return false;
        }
    }

    /// <summary>
    /// Starts the Blazor content without showing the native window.
    /// </summary>
    /// <exception cref="ObjectDisposedException">Thrown when the window has already been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no root components are configured or the configured root components are invalid.
    /// </exception>
    internal void Start()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        if (_isStarted)
            return;

        var wasInitialized = Window.IsInitialized;
        _isStarted = true;

        try
        {
            if (RootComponents.Count == 0)
                ThrowRootComponentsNotConfigured();

            AttachRootComponentsAsync().GetAwaiter().GetResult();

            NavigateToStartUrl();

            Debug.Assert(Window.IsInitialized == wasInitialized, "Starting Blazor content must not initialize the native window.");
        }
        catch
        {
            _isStarted = false;
            throw;
        }
    }

    /// <summary>
    /// Resolves <see cref="PhotinoWindow.StartUrl"/> against the application base URI, records the startup
    /// navigation URI, and starts navigation.
    /// </summary>
    /// <remarks>
    /// The recorded URI lets the first matching navigation bypass the UrlLoading policy only once.
    /// </remarks>
    internal void NavigateToStartUrl()
    {
        var startUrl = Window.StartUrl;
        if (string.IsNullOrWhiteSpace(startUrl))
        {
            startUrl = "/";
            Window.StartUrl = startUrl;
        }

        var startupUri = new Uri(WebViewManager.AppOriginUri, startUrl);
        _startupUri = startupUri;

        try
        {
            WebViewManager.Navigate(startUrl);
        }
        catch
        {
            _startupUri = null;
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

    /// <summary>
    /// Handles a custom scheme request registered with the native window.
    /// </summary>
    /// <param name="sender">The sender supplied by the native window; not used.</param>
    /// <param name="scheme">The requested scheme supplied by the native window; not used.</param>
    /// <param name="url">The absolute request URL.</param>
    /// <param name="contentType">The response content type, if a resource was found.</param>
    /// <returns>
    /// A new response stream for application resources, or <see langword="null"/> when the request is outside
    /// the application origin, the window is disposed, or the resource cannot be served.
    /// </returns>
    internal Stream? HandleWebRequest(object? sender, string scheme, string url, out string? contentType)
    {
        _ = sender;
        _ = scheme;

        if (IsDisposed)
        {
            contentType = null;
            return null;
        }

        return WebViewManager.HandleWebRequestCore(url, out contentType);
    }

    /// <summary>
    /// Disposes the window once and returns the shared in-flight disposal task to all callers.
    /// </summary>
    internal Task DisposeAsyncCore()
    {
        TaskCompletionSource completion;

        lock (_disposeLock)
        {
            if (_disposeCompletion is not null)
                return _disposeCompletion.Task;

            completion = _disposeCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        _ = DisposeCoreAsync(completion);
        return completion.Task;
    }

    private async Task DisposeCoreAsync(TaskCompletionSource completion)
    {
        Window.NavigationStarting -= OnNavigationStarting;
        Window.NewWindowRequested -= OnNewWindowRequested;

        var synchronizationContext = ((PhotinoBlazorDispatcher)WebViewManager.Dispatcher).RendererSynchronizationContext;
        Exception? failure = null;

        // The closed handler runs on the dispatcher thread while the application run
        // context is current. Starting Blazor disposal on its own synchronization context
        // keeps continuations off the run context that becomes invalid when the native
        // loop exits, and keeps JavaScript interop during disposal on our dispatcher so
        // stopped message pumps fail it fast instead of leaving pending calls hanging.

        try
        {
            await synchronizationContext.InvokeAsync(() => WebViewManager.DisposeAsync().AsTask()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        try
        {
            await synchronizationContext.InvokeAsync(() => _services.DisposeAsync().AsTask()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Keep the failure that happened first; the service scope is released either way.
            failure = failure is null
                ? ex
                : new AggregateException($"Disposing the {nameof(PhotinoBlazorWindow)} failed.", failure, ex);
        }

        if (failure is null)
        {
            completion.SetResult();
            return;
        }

        // Logged once here; the application only observes the disposal task.
        _logger.LogError(failure, "Error disposing the {TypeName}.", nameof(PhotinoBlazorWindow));
        completion.SetException(failure);
    }

    private async Task AttachRootComponentsAsync()
    {
        if (_areRootComponentsAttached)
            return;

        try
        {
            RootComponents.Validate();

            foreach (var component in RootComponents)
            {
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

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowRootComponentsNotConfigured()
    {
        throw new InvalidOperationException("At least one root component must be configured before starting the Blazor content.");
    }
}
