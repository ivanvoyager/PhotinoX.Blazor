using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Photino.Blazor;

/// <summary>
/// Holds the application base URI and the owning <see cref="PhotinoBlazorWindow"/> shared by the window's service scopes.
/// </summary>
/// <remarks>
/// The window service provider and its scoped <c>HttpClient</c> need the application base URI before the owning window
/// and its WebView manager exist, so the binding is constructed with the base URI and the window is attached after
/// construction. The window binding is write-once and is set on the thread that creates the window before the window
/// is published.
/// </remarks>
internal sealed class PhotinoBlazorWindowBinding
{
    /// <summary>
    /// Initializes a new window binding for the specified application base URI.
    /// </summary>
    /// <param name="appBaseUri">The application base URI shared by the window's service scopes.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="appBaseUri"/> is <see langword="null"/>.</exception>
    public PhotinoBlazorWindowBinding(Uri appBaseUri)
    {
        ArgumentNullException.ThrowIfNull(appBaseUri);
        AppBaseUri = appBaseUri;
    }

    /// <summary>
    /// Gets the application base URI shared by the window's service scopes.
    /// </summary>
    public Uri AppBaseUri { get; }

    /// <summary>
    /// Gets a value indicating whether the owning window has been bound.
    /// </summary>
    public bool IsBound => Window is not null;

    /// <summary>
    /// Gets the bound window, or <see langword="null"/> until <see cref="Bind"/> is called.
    /// </summary>
    public PhotinoBlazorWindow? Window { get; private set; }

    /// <summary>
    /// Binds the owning window. The binding is write-once.
    /// </summary>
    /// <param name="window">The owning Photino Blazor window.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="window"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the binding is already set.</exception>
    public void Bind(PhotinoBlazorWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        ThrowIfAlreadyBound();

        Window = window;
    }

    /// <summary>
    /// Rejects binding the owning window more than once.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the binding is already set.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ThrowIfAlreadyBound()
    {
        if (IsBound)
            ThrowBindingAlreadySet();
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowBindingAlreadySet()
    {
        throw new InvalidOperationException($"The {typeof(PhotinoBlazorWindow).Name} binding is already set.");
    }
}
