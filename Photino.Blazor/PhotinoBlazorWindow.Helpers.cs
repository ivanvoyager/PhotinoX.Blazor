using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Photino.Blazor;

partial class PhotinoBlazorWindow
{
    /// <summary>
    /// Starts an asynchronous operation without an ambient <see cref="SynchronizationContext"/>.
    /// </summary>
    /// <remarks>
    /// Used when Blazor window disposal starts on the dispatcher thread, where the application
    /// run context is current. The framework disposal method constructs some of its awaits in the
    /// synchronous part of the call; if they captured the run context, their continuations would
    /// try to post to it after the native message loop has exited and fail with an unhandled
    /// <see cref="InvalidOperationException"/>. Clearing the context only for the synchronous
    /// call keeps the starting thread unchanged and restores the previous context even when the
    /// call throws synchronously. The returned <see cref="ValueTask"/> is awaited by the caller,
    /// outside this suppression.
    /// </remarks>
    /// <param name="action">The operation whose synchronous start should not see the ambient context.</param>
    /// <returns>The task returned by <paramref name="action"/>.</returns>
    internal static ValueTask InvokeWithoutSynchronizationContext(Func<ValueTask> action)
    {
        var synchronizationContext = SynchronizationContext.Current;
        if (synchronizationContext is null)
            return action();

        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            return action();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(synchronizationContext);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowRootComponentsNotConfigured()
    {
        throw new InvalidOperationException("At least one root component must be configured before starting the Blazor content.");
    }
}