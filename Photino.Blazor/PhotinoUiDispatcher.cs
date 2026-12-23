using Photino.NET;

namespace Photino.Blazor;

/// <summary>
/// Adapts the Photino application dispatcher to <see cref="IPhotinoUiDispatcher"/>.
/// </summary>
internal sealed class PhotinoUiDispatcher : IPhotinoUiDispatcher
{
    private readonly PhotinoDispatcher _dispatcher;

    /// <summary>
    /// Initializes a new adapter for the specified Photino dispatcher.
    /// </summary>
    /// <param name="dispatcher">The underlying Photino application dispatcher.</param>
    public PhotinoUiDispatcher(PhotinoDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        _dispatcher = dispatcher;
    }

    /// <inheritdoc />
    public bool CheckAccess() => _dispatcher.CheckAccess();

    /// <inheritdoc />
    public bool TryInvoke(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return _dispatcher.TryInvoke(callback);
    }

    /// <inheritdoc />
    public bool TryInvoke<TState>(Action<TState> callback, TState state)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return _dispatcher.TryInvoke(callback, state);
    }
}
