using System.Net;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebView;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Photino.NET;

namespace Photino.Blazor;

/// <summary>
/// Connects the Blazor <see cref="WebViewManager"/> pipeline to a specific Photino window.
/// </summary>
/// <remarks>
/// Owns the outgoing and incoming WebView message pumps, serves application resources, and
/// dispatches Blazor messages between the window's WebView and the renderer.
/// </remarks>
internal sealed partial class PhotinoWebViewManager : WebViewManager
{
    private readonly record struct IncomingWebMessage(string Message, Uri Uri);

    private readonly PhotinoWindow _window;
    private readonly Channel<string> _outgoingMessages;
    private readonly Channel<IncomingWebMessage> _incomingMessages;
    private readonly Task _outgoingMessagesTask;
    private readonly Task _incomingMessagesTask;
    private readonly CancellationTokenSource _cts = new();
    private readonly CancellationToken _cancellationToken;
    private int _messagePumpsStopped;

    private static readonly TimeSpan s_rendererDisposeTimeout = TimeSpan.FromSeconds(5);

    internal const string BlazorAppScheme = "app";

    internal static readonly Uri AppBaseUri = new ($"{BlazorAppScheme}://localhost/");

    internal PhotinoWebViewManager(
        PhotinoWindow window,
        IServiceProvider provider,
        Dispatcher dispatcher,
        IFileProvider fileProvider,
        JSComponentConfigurationStore jsComponents,
        IOptions<PhotinoBlazorOptions> options)
        : base(provider, dispatcher, options.Value.AppBaseUri, fileProvider, jsComponents, options.Value.HostPage)
    {
        ArgumentNullException.ThrowIfNull(window);

        _window = window;
        AppOriginUri = options.Value.AppBaseUri;

        _outgoingMessages = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });

        _incomingMessages = Channel.CreateUnbounded<IncomingWebMessage>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });

        _window.WebMessageReceived += WebMessageReceived;
        _window.Closed += WindowClosed;

        _cancellationToken = _cts.Token;

        _outgoingMessagesTask = RunMessagePump(() => ProcessOutgoingMessagesAsync(_cancellationToken), _cancellationToken);
        _incomingMessagesTask = RunMessagePump(ProcessIncomingMessagesAsync, _cancellationToken);
    }

    /// <summary>
    /// Gets the application base URI whose requests are handled by this window.
    /// </summary>
    internal Uri AppOriginUri { get; }

    /// <summary>
    /// Gets a value indicating whether the WebView message pumps have been stopped.
    /// </summary>
    private bool AreMessagePumpsStopped => Volatile.Read(ref _messagePumpsStopped) != 0;

    /// <summary>
    /// Handles a web resource request whose URL belongs to the Blazor application origin.
    /// </summary>
    /// <param name="url">The requested URL.</param>
    /// <param name="contentType">The response content type, if a resource was found.</param>
    /// <returns>
    /// A new response stream, or <see langword="null"/> when the URL is outside the application origin
    /// or cannot be handled.
    /// </returns>
    internal Stream? HandleWebRequestCore(string url, out string? contentType)
    {
        // It would be better if we were told whether this is a navigation request, but
        // since we're not, guess.
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            contentType = null;
            return null;
        }

        var localPath = uri.LocalPath;
        var hasFileExtension = localPath.LastIndexOf('.') > localPath.LastIndexOf('/');

        var response = HandleResourceRequestCore(uri, allowFallbackOnHostPage: !hasFileExtension);
        if (response is { } result)
        {
            contentType = result.ContentType;
            return result.Content;
        }

        contentType = null;
        return null;
    }

    /// <summary>
    /// Determines whether the specified URI belongs to the Blazor application origin.
    /// </summary>
    /// <param name="requestUri">The absolute request URI.</param>
    /// <param name="url">The request URL without query and fragment.</param>
    /// <returns><see langword="true"/> if the URI belongs to the application origin; otherwise, <see langword="false"/>.</returns>
    internal bool OwnsUri(Uri requestUri, out string url)
    {
        ArgumentNullException.ThrowIfNull(requestUri);

        // Remove query and fragment before comparing the URL with the application origin.
        // For example:
        //   app://localhost/_content/Blazorise/button.js?v=1.0.7.0
        //   app://localhost/index.html#/settings
        url = requestUri.GetLeftPart(UriPartial.Path);
        return url.StartsWith(AppOriginUri.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Handles a code-initiated resource request whose URI belongs to the Blazor application origin.
    /// </summary>
    /// <param name="requestUri">The absolute request URI.</param>
    /// <param name="allowFallbackOnHostPage">
    /// <see langword="true"/> to fall back to the host page for extensionless routes; otherwise, <see langword="false"/>.
    /// </param>
    /// <returns>The resource response, or <see langword="null"/> when the request is outside the application origin.</returns>
    private PhotinoResourceRequestResult? HandleResourceRequestCore(Uri requestUri, bool allowFallbackOnHostPage)
    {
        ArgumentNullException.ThrowIfNull(requestUri);

        return OwnsUri(requestUri, out var url)
            ? HandleOwnedResourceRequestCore(url, allowFallbackOnHostPage)
            : null;
    }

    /// <summary>
    /// Handles a resource request for a URL already verified as belonging to the application origin.
    /// </summary>
    /// <param name="url">The application resource URL without query and fragment.</param>
    /// <param name="allowFallbackOnHostPage">
    /// <see langword="true"/> to fall back to the host page for extensionless routes; otherwise, <see langword="false"/>.
    /// </param>
    /// <returns>The resource response, or <see langword="null"/> when the resource cannot be handled.</returns>
    internal PhotinoResourceRequestResult? HandleOwnedResourceRequestCore(string url, bool allowFallbackOnHostPage)
    {
        ArgumentNullException.ThrowIfNull(url);

        if (!TryGetResponseContent(url, allowFallbackOnHostPage, out var statusCode, out _,
            out var content, out var headers))
        {
            return null;
        }

        headers.TryGetValue("Content-Type", out var contentType);
        return new PhotinoResourceRequestResult((HttpStatusCode)statusCode, contentType, content);
    }

    /// <inheritdoc />
    protected override void NavigateCore(Uri absoluteUri)
    {
        _window.Load(absoluteUri);
    }

    /// <inheritdoc />
    protected override void SendMessage(string message)
    {
        if (AreMessagePumpsStopped || _window.IsClosed)
        {
#if DEBUG
            // Useful for testing renderer NotifyUnhandledException shutdown behavior.
            // if (IsBlazorUnhandledExceptionNotification(message)) return;
#endif
            ThrowWebViewMessagePumpStopped();
        }

        if (!_outgoingMessages.Writer.TryWrite(message))
            ThrowWebViewMessagePumpStopped();
    }

    private void WebMessageReceived(object? sender, WebMessageReceivedEventArgs e)
    {
        if (AreMessagePumpsStopped)
            return;

        if (!_incomingMessages.Writer.TryWrite(new IncomingWebMessage(e.Message, e.Uri)) && !AreMessagePumpsStopped)
            Log("Failed to enqueue incoming WebView message because the message pump is closed.");
    }

    private void WindowClosed(object? sender, EventArgs e)
    {
        StopAcceptingMessages();
    }

    /// <summary>
    /// Starts a WebView message pump task without capturing the ambient execution context.
    /// </summary>
    /// <param name="action">The pump operation.</param>
    /// <param name="cancellationToken">The pump cancellation token.</param>
    /// <returns>A task representing the pump.</returns>
    internal static Task RunMessagePump(Func<Task> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (ExecutionContext.IsFlowSuppressed())
            return Task.Run(action, cancellationToken);

        using (ExecutionContext.SuppressFlow())
            return Task.Run(action, cancellationToken);
    }

    private async Task ProcessOutgoingMessagesAsync(CancellationToken cancellationToken)
    {
        var reader = _outgoingMessages.Reader;

        try
        {
            while (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                while (reader.TryRead(out var message))
                {
                    if (AreMessagePumpsStopped)
                        return;

                    try
                    {
                        await _window.SendWebMessageAsync(message, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (InvalidOperationException) when (AreMessagePumpsStopped || _window.IsClosed)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        Log($"Error sending message to WebView: {ex}");
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ProcessIncomingMessagesAsync()
    {
        var reader = _incomingMessages.Reader;

        // Stop through channel completion in StopAcceptingMessages() instead of a cancellation
        // token: WaitToReadAsync observes an already-canceled token before the completed channel
        // when shutdown starts between iterations, which turned normal window closing into a
        // spurious shutdown failure.
        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (reader.TryRead(out var message))
            {
                if (AreMessagePumpsStopped)
                    return;

                try
                {
                    // The native layer provides the top-level WebView URI for the message.
                    // This is used as the message source for Blazor WebView dispatching.
                    MessageReceived(message.Uri, message.Message);
                }
                catch (Exception ex)
                {
                    Log($"Error processing message from WebView: {ex}");
                }
            }
        }
    }

    private void StopAcceptingMessages()
    {
        if (Interlocked.Exchange(ref _messagePumpsStopped, 1) != 0)
            return;

        _window.WebMessageReceived -= WebMessageReceived;
        _window.Closed -= WindowClosed;

        // Stop accepting new messages and wake the message pumps.
        _outgoingMessages.Writer.TryComplete();
        _incomingMessages.Writer.TryComplete();

        // Cancel after completion to keep pump shutdown orderly.
        try
        {
            _cts.Cancel();
        }
        catch
        {
            // ignored
        }
    }

    /// <inheritdoc />
    protected override async ValueTask DisposeAsyncCore()
    {
        ExceptionDispatchInfo? disposeException = null;

        StopAcceptingMessages();

        try
        {
            await DisposeBaseAsyncWithTimeout().ConfigureAwait(false);
        }
        catch (Exception ex) when (IsExpectedWebViewShutdownException(ex))
        {
            // Expected during shutdown after the WebView transport has been closed.
        }
        catch (Exception ex)
        {
            disposeException = ExceptionDispatchInfo.Capture(ex);
        }

        try
        {
            await Task.WhenAll(_outgoingMessagesTask, _incomingMessagesTask).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log($"Error stopping message pumps: {ex}");
        }
        finally
        {
            _cts.Dispose();
        }

        disposeException?.Throw();
    }

    private async Task DisposeBaseAsyncWithTimeout()
    {
        var disposeTask = base.DisposeAsyncCore().AsTask();

        using var timeoutCts = new CancellationTokenSource();
        var timeoutTask = Task.Delay(s_rendererDisposeTimeout, timeoutCts.Token);

        if (await Task.WhenAny(disposeTask, timeoutTask).ConfigureAwait(false) == disposeTask)
        {
            await timeoutCts.CancelAsync().ConfigureAwait(false);
            await disposeTask.ConfigureAwait(false);
            return;
        }

        Log($"Timed out while disposing Blazor renderer after {s_rendererDisposeTimeout}.");

        _ = disposeTask.ContinueWith(
            task =>
            {
                if (task.Exception is { } exception &&
                    !IsExpectedWebViewShutdownException(exception))
                {
                    Log($"Blazor renderer disposal failed after timeout: {exception}");
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
    }

    internal void Log(string message)
    {
        _window.Log(message);
    }

#if DEBUG
    private static bool IsBlazorUnhandledExceptionNotification(string message)
    {
        //Microsoft.AspNetCore.Components.WebView.IpcCommon.Serialize(string messageType, object[] args)
        return message.StartsWith("__bwv:[\"NotifyUnhandledException\",", StringComparison.Ordinal);
    }
#endif

    /// <summary>
    /// Determines whether an exception raised while disposing the WebView renderer is caused by the
    /// WebView transport already being shut down.
    /// </summary>
    /// <param name="exception">The exception observed during renderer disposal.</param>
    /// <returns>
    /// <see langword="true"/> if the exception is an expected consequence of the stopped message pumps or
    /// cancelled shutdown work; otherwise, <see langword="false"/>.
    /// </returns>
    private bool IsExpectedWebViewShutdownException(Exception exception)
    {
        // Components may still issue IPC while the renderer is disposed, after the message pumps have stopped;
        // that produces JSDisconnectedException, which is expected shutdown behavior rather than a real failure.
        if (exception is JSDisconnectedException)
            return true;

        if (exception is OperationCanceledException canceledException)
            return canceledException.CancellationToken == _cancellationToken;

        if (exception is AggregateException aggregateException)
        {
            if (aggregateException.InnerExceptions.Count == 0)
                return false;

            foreach (var innerException in aggregateException.InnerExceptions)
            {
                if (!IsExpectedWebViewShutdownException(innerException))
                    return false;
            }

            return true;
        }

        return false;
    }
}
