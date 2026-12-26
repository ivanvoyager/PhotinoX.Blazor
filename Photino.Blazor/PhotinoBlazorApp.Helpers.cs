using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Photino.Blazor;

partial class PhotinoBlazorApp
{
    /// <summary>
    /// Rejects starting the message loop when it is already running.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the application is already running.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ThrowIfAlreadyRunning()
    {
        if (IsRunning)
            ThrowApplicationAlreadyRunning();
    }

    /// <summary>
    /// Rejects disposal while the application message loop is running.
    /// </summary>
    /// <remarks>
    /// The underlying Photino application cannot be disposed while it is running. Rejecting before disposal
    /// starts keeps the application state unchanged, so the application can still be disposed after the run
    /// loop exits.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Thrown when the application is running.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ThrowIfDisposingWhileRunning()
    {
        if (IsRunning)
            ThrowApplicationCannotDisposeWhileRunning();
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static PhotinoBlazorWindow ThrowMainWindowNotInitialized()
    {
        throw new InvalidOperationException("The main Blazor window has not been initialized.");
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowApplicationAlreadyRunning()
    {
        throw new InvalidOperationException($"The {typeof(PhotinoBlazorApp).Name} is already running.");
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowApplicationCannotDisposeWhileRunning()
    {
        throw new InvalidOperationException($"The {typeof(PhotinoBlazorApp).Name} cannot be disposed while it is running.");
    }
}
