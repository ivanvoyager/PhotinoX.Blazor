using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.JSInterop;

namespace Photino.Blazor;

partial class PhotinoWebViewManager
{
    /// <summary>
    /// Prefix that Blazor WebView puts in front of every serialized IPC message.
    /// </summary>
    private const string IpcMessagePrefix = "__bwv:";

    /// <summary>
    /// Name of the Blazor IPC message that reports an unhandled component exception to the page.
    /// </summary>
    private const string UnhandledExceptionMessageName = "NotifyUnhandledException";

    /// <summary>
    /// Exact prefix of the Blazor IPC message that reports an unhandled component exception to the page.
    /// </summary>
    /// <remarks>
    /// Recognizing the message type by this prefix keeps the outgoing message hot path free of JSON parsing:
    /// the payload is parsed only for an unhandled exception notification, which is a rare event. The trailing
    /// separator is part of the prefix, so the first array element with this name is always the whole name.
    /// </remarks>
    internal const string UnhandledExceptionNotificationPrefix =
        $"{IpcMessagePrefix}[\"{UnhandledExceptionMessageName}\",";

    /// <summary>
    /// The content of a Blazor unhandled exception notification.
    /// </summary>
    /// <param name="Message">The message of the exception reported by Blazor.</param>
    /// <param name="StackTrace">The stack trace of the exception, when Blazor reported one.</param>
    /// <remarks>
    /// Blazor serializes only <see cref="Exception.Message"/> and <see cref="Exception.StackTrace"/>; the
    /// exception type and inner exceptions are not part of the IPC message.
    /// </remarks>
    internal readonly record struct BlazorUnhandledExceptionNotification(string Message, string? StackTrace);

    /// <summary>
    /// Determines whether an incoming WebView message is a Blazor protocol message.
    /// </summary>
    /// <remarks>
    /// Photino delivers every string, including an empty string; an empty string is not a valid Blazor
    /// protocol message and is dropped at the Blazor boundary.
    /// </remarks>
    internal static bool IsBlazorMessage(string? message) => !string.IsNullOrEmpty(message);

    /// <summary>
    /// Determines whether an outgoing IPC message is a Blazor unhandled exception notification.
    /// </summary>
    /// <param name="message">The outgoing Blazor IPC message.</param>
    /// <returns><see langword="true"/> when the message is an unhandled exception notification.</returns>
    /// <remarks>
    /// Recognition is a single prefix comparison and does not parse the payload. Callers must treat a
    /// recognized notification as a notification even when its payload cannot be read.
    /// </remarks>
    internal static bool IsBlazorUnhandledExceptionNotification(string? message)
        => message is not null &&
           message.StartsWith(UnhandledExceptionNotificationPrefix, StringComparison.Ordinal);

    /// <summary>
    /// Tries to read the diagnostics of a Blazor unhandled exception notification.
    /// </summary>
    /// <param name="message">The outgoing Blazor IPC message.</param>
    /// <param name="notification">The parsed notification when the payload is readable.</param>
    /// <returns><see langword="true"/> when the payload was parsed; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// The IPC payload is a JSON array: <c>["NotifyUnhandledException", message, stackTrace]</c>. It is parsed
    /// with <see cref="JsonDocument"/> instead of matched by text because the exception message can contain
    /// quotes and line breaks. A payload that cannot be parsed only means the diagnostics are unavailable;
    /// the message is still an unhandled exception notification.
    /// </remarks>
    internal static bool TryParseUnhandledExceptionNotificationPayload(
        string message,
        out BlazorUnhandledExceptionNotification notification)
    {
        notification = default;

        if (!message.StartsWith(IpcMessagePrefix, StringComparison.Ordinal))
            return false;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(message[IpcMessagePrefix.Length..]);
        }
        catch (JsonException)
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 3)
                return false;

            var messageName = root[0];
            if (messageName.ValueKind != JsonValueKind.String ||
                !string.Equals(messageName.GetString(), UnhandledExceptionMessageName, StringComparison.Ordinal))
            {
                return false;
            }

            var exceptionMessage = root[1];
            if (exceptionMessage.ValueKind != JsonValueKind.String)
                return false;

            var stackTrace = root[2];
            notification = new BlazorUnhandledExceptionNotification(
                exceptionMessage.GetString() ?? string.Empty,
                stackTrace.ValueKind == JsonValueKind.String ? stackTrace.GetString() : null);

            return true;
        }
    }

    /// <summary>
    /// Throws the exception Blazor components expect when the WebView can no longer accept messages.
    /// </summary>
    /// <remarks>
    /// The message pumps stop before the renderer is disposed, so disposal code can still attempt to send IPC.
    /// Throwing <see cref="JSDisconnectedException"/> matches the Blazor WebView contract for a disconnected
    /// transport and lets components handle it in <see cref="IAsyncDisposable.DisposeAsync"/>.
    /// </remarks>
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowWebViewMessagePumpStopped()
    {
        throw new JSDisconnectedException("The Photino WebView message pump has been stopped.");
    }
}
