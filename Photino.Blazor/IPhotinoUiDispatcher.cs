namespace Photino.Blazor;

/// <summary>
/// Abstracts the application UI dispatcher used by the Blazor synchronization context.
/// </summary>
internal interface IPhotinoUiDispatcher
{
    /// <summary>
    /// Determines whether the current thread has access to the UI dispatcher.
    /// </summary>
    /// <returns><see langword="true"/> if the current thread can execute UI work directly; otherwise, <see langword="false"/>.</returns>
    bool CheckAccess();

    /// <summary>
    /// Attempts to execute a callback on the UI dispatcher thread.
    /// </summary>
    /// <param name="callback">The callback to execute.</param>
    /// <returns><see langword="true"/> if the callback was executed; otherwise, <see langword="false"/>.</returns>
    bool TryInvoke(Action callback);

    /// <summary>
    /// Attempts to execute a state-based callback on the UI dispatcher thread.
    /// </summary>
    /// <typeparam name="TState">The callback state type.</typeparam>
    /// <param name="callback">The callback to execute.</param>
    /// <param name="state">The state passed to the callback.</param>
    /// <returns><see langword="true"/> if the callback was executed; otherwise, <see langword="false"/>.</returns>
    bool TryInvoke<TState>(Action<TState> callback, TState state);
}
