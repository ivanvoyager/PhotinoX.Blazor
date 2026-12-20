using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using PhotinoX.App;

namespace Photino.Blazor;

/// <summary>
/// Provides service registration helpers for Photino Blazor applications.
/// </summary>
internal static class ServiceCollectionExtensions
{
    /// <summary>
    /// Adds the services required to run a Photino Blazor application.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <returns>The service collection.</returns>
    internal static IServiceCollection AddBlazorDesktop(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services
            .AddOptions<PhotinoBlazorOptions>()
            .BindConfiguration("PhotinoX:Blazor")
            .Validate(options => options.AppBaseUri is { IsAbsoluteUri: true }, $"{nameof(PhotinoBlazorOptions.AppBaseUri)} must be an absolute URI.")
            .Validate(options => options.AppBaseUri is not { IsAbsoluteUri: true } || options.AppBaseUri.IsCustomScheme(),
                $"{nameof(PhotinoBlazorOptions.AppBaseUri)} must use a custom scheme; http, https and file cannot be registered as WebView scheme handlers.")
            .Validate(options => options.AppBaseUri is not { IsAbsoluteUri: true } || options.AppBaseUri.IsBaseUri(),
                $"{nameof(PhotinoBlazorOptions.AppBaseUri)} must end with '/' and must not contain a query or fragment.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.HostPage), $"{nameof(PhotinoBlazorOptions.HostPage)} must not be empty.")
            .ValidateOnStart();

        services
            .AddSingleton<IFileProvider>(serviceProvider =>
            {
                var environment = serviceProvider.GetRequiredService<PhotinoEnvironment>();
                return new PhysicalFileProvider(environment.WebRootPath);
            })
            .AddBlazorWebView();

        return services;
    }
}