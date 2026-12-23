using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.JSInterop;

namespace Photino.Blazor;

partial class PhotinoWebViewManager
{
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
