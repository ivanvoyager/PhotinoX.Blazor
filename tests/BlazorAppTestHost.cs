using System.Reflection;
using Photino.Blazor;
using PhotinoX.App;

namespace PhotinoX.Blazor.Tests;

internal sealed class BlazorAppTestHost : IAsyncDisposable
{
    private static readonly MethodInfo s_resetCurrent =
        typeof(PhotinoApp).GetMethod("ResetCurrent", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("PhotinoApp.ResetCurrent was not found.");

    private BlazorAppTestHost(PhotinoBlazorApp app)
    {
        App = app;
    }

    public PhotinoBlazorApp App { get; }

    public static BlazorAppTestHost Create(Action<PhotinoBlazorAppBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);
        configure(builder);

        try
        {
            return new BlazorAppTestHost(builder.Build());
        }
        catch
        {
            ResetCurrent();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await App.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            ResetCurrent();
        }
    }

    internal static void ResetCurrent()
    {
        var current = PhotinoApp.Current;
        if (current is not null)
            s_resetCurrent.Invoke(current, null);
    }
}
