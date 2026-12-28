using Microsoft.AspNetCore.Components;

namespace Photino.Blazor;

internal sealed class PhotinoBlazorDispatcher : Dispatcher
{
    private readonly PhotinoBlazorSynchronizationContext _context;

    public PhotinoBlazorDispatcher(PhotinoBlazorSynchronizationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _context = context;
        _context.UnhandledException += (_, e) => OnUnhandledException(e);
    }

    /// <summary>
    /// Gets the Blazor synchronization context managed by this dispatcher.
    /// </summary>
    internal PhotinoBlazorSynchronizationContext RendererSynchronizationContext => _context;

    public override bool CheckAccess() => SynchronizationContext.Current == _context;

    public override Task InvokeAsync(Action workItem)
    {
        if (CheckAccess())
        {
            workItem();
            return Task.CompletedTask;
        }

        return _context.InvokeAsync(workItem);
    }

    public override Task InvokeAsync(Func<Task> workItem)
    {
        if (CheckAccess())
        {
            return workItem();
        }

        return _context.InvokeAsync(workItem);
    }

    public override Task<TResult> InvokeAsync<TResult>(Func<TResult> workItem)
    {
        if (CheckAccess())
        {
            return Task.FromResult(workItem());
        }

        return _context.InvokeAsync(workItem);
    }

    public override Task<TResult> InvokeAsync<TResult>(Func<Task<TResult>> workItem)
    {
        if (CheckAccess())
        {
            return workItem();
        }

        return _context.InvokeAsync(workItem);
    }
}