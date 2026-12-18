using System;
using Microsoft.Extensions.FileProviders;
using MudBlazor.Services;
using Photino.Blazor.EmbeddedMudBlazorSample.Components;
using Photino.NET;

namespace Photino.Blazor.EmbeddedMudBlazorSample;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var appBuilder = PhotinoBlazorApp.CreateBuilder(args);

        appBuilder.UseFileProvider(_ => new ManifestEmbeddedFileProvider(typeof(Program).Assembly, "wwwroot"));
        appBuilder.Services.AddMudServices();
        appBuilder.RootComponents.Add<App>("app");

        var resourceNamespace = typeof(Program).Namespace!;

        appBuilder.ConfigureMainWindow(window =>
        {
            window
                .SetLogVerbosity(0)
                .SetIconFile("favicon.ico", resourceNamespace)
                .SetTitle("Photino.Blazor Embedded MudBlazor Sample");
        });

        using var app = appBuilder.Build();

        AppDomain.CurrentDomain.UnhandledException += (_, error) =>
        {
            app.MainWindow.ShowMessage(
                "Fatal exception",
                error.ExceptionObject?.ToString() ?? "Unknown fatal exception.");
        };

        app.Run();
    }

}
