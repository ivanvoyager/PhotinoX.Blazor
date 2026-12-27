namespace Photino.Blazor;

/// <summary>
/// Holds the window binding for one Photino Blazor window service scope.
/// </summary>
/// <remarks>
/// Each service scope created for a window resolves its own context, and the window service provider configures it
/// with the binding shared by all scopes of that window.
/// </remarks>
internal sealed class PhotinoBlazorWindowScopeContext
{
    private PhotinoBlazorWindowBinding? _windowBinding;

    /// <summary>
    /// Gets the window binding for the owning Photino Blazor window.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the context has not been configured.</exception>
    internal PhotinoBlazorWindowBinding WindowBinding =>
        _windowBinding ?? throw new InvalidOperationException($"The {typeof(PhotinoBlazorWindowScopeContext).Name} has not been configured.");

    /// <summary>
    /// Associates the context with the window binding.
    /// </summary>
    /// <param name="windowBinding">The window binding shared by the window's service scopes.</param>
    internal void Configure(PhotinoBlazorWindowBinding windowBinding)
    {
        ArgumentNullException.ThrowIfNull(windowBinding);

        _windowBinding = windowBinding;
    }
}
