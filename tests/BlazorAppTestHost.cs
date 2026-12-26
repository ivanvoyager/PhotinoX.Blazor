using Photino.Blazor;

namespace PhotinoX.Blazor.Tests;

internal sealed class BlazorAppTestHost : IAsyncDisposable
{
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

        return new BlazorAppTestHost(builder.Build());
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await App.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            App.Application.ResetCurrent();
        }
    }
}
