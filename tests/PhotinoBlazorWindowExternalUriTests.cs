using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Photino.Blazor;

namespace PhotinoX.Blazor.Tests;

[TestClass]
public sealed class PhotinoBlazorWindowExternalUriTests
{
    private static readonly IReadOnlySet<string> s_defaultSchemes =
        new HashSet<string>(new PhotinoBlazorOptions().ExternalUriSchemes, StringComparer.OrdinalIgnoreCase);

    private static readonly Uri s_appBaseUri = new("app://localhost/");

    [TestMethod]
    public void ExternalUriSchemes_DefaultsToHttpHttpsAndMailto()
    {
        var schemes = new PhotinoBlazorOptions().ExternalUriSchemes;

        Assert.AreEqual(3, schemes.Count);
        Assert.IsTrue(schemes.Contains(Uri.UriSchemeHttp));
        Assert.IsTrue(schemes.Contains(Uri.UriSchemeHttps));
        Assert.IsTrue(schemes.Contains(Uri.UriSchemeMailto));
    }

    [TestMethod]
    [DataRow("https://example.com/")]
    [DataRow("http://example.com/path?query=1")]
    [DataRow("mailto:someone@example.com")]
    [DataRow("HTTPS://EXAMPLE.COM/")]
    public void IsAllowedExternalUri_AllowsDefaultSchemes(string url)
    {
        Assert.IsTrue(PhotinoBlazorWindow.IsAllowedExternalUri(new Uri(url), s_defaultSchemes));
    }

    [TestMethod]
    [DataRow("file:///C:/Windows/System32/calc.exe")]
    [DataRow("ms-msdt:/id PCWDiagnostic")]
    [DataRow("search-ms:query=test")]
    [DataRow("app://localhost/settings")]
    [DataRow("javascript:alert(1)")]
    public void IsAllowedExternalUri_RejectsOtherSchemes(string url)
    {
        Assert.IsFalse(PhotinoBlazorWindow.IsAllowedExternalUri(new Uri(url), s_defaultSchemes));
    }

    [TestMethod]
    public void IsAllowedExternalUri_RejectsRelativeUri()
    {
        Assert.IsFalse(PhotinoBlazorWindow.IsAllowedExternalUri(new Uri("settings", UriKind.Relative), s_defaultSchemes));
    }

    [TestMethod]
    [DataRow("app://localhost/", true)]
    [DataRow("app://localhost/settings", true)]
    [DataRow("app://localhost.evil/settings", false)]
    [DataRow("https://example.com/", false)]
    public void IsApplicationUri_DetectsUrlsUnderAppBase(string url, bool expected)
    {
        Assert.AreEqual(expected, PhotinoBlazorWindow.IsApplicationUri(new Uri(url), s_appBaseUri));
    }

    [TestMethod]
    public void IsApplicationUri_RejectsRelativeUri()
    {
        Assert.IsFalse(PhotinoBlazorWindow.IsApplicationUri(new Uri("settings", UriKind.Relative), s_appBaseUri));
    }

    [TestMethod]
    public void ExternalUriSchemes_BindsAdditionalSchemesFromConfiguration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PhotinoX:Blazor:ExternalUriSchemes:0"] = "tel"
            })
            .Build();

        var options = new PhotinoBlazorOptions();
        configuration.GetSection("PhotinoX:Blazor").Bind(options);

        Assert.IsTrue(options.ExternalUriSchemes.Contains("tel"));
        Assert.IsTrue(options.ExternalUriSchemes.Contains(Uri.UriSchemeHttps));
    }

    [TestMethod]
    public void ExternalUriSchemes_BindsThroughOptionsFromBuilderConfiguration()
    {
        var builder = PhotinoBlazorApp.CreateBuilder(useDefaults: false);
        builder.Configuration["PhotinoX:Blazor:ExternalUriSchemes:0"] = "tel";

        using var services = builder.Services.BuildServiceProvider();
        var options = services.GetRequiredService<IOptions<PhotinoBlazorOptions>>().Value;

        Assert.IsTrue(options.ExternalUriSchemes.Contains("tel"));
        Assert.IsTrue(options.ExternalUriSchemes.Contains(Uri.UriSchemeHttps));
    }

    [TestMethod]
    public void ExternalUriSchemes_CanBeExtended()
    {
        var options = new PhotinoBlazorOptions();
        options.ExternalUriSchemes.Add("TEL");

        var schemes = new HashSet<string>(options.ExternalUriSchemes, StringComparer.OrdinalIgnoreCase);

        Assert.IsTrue(PhotinoBlazorWindow.IsAllowedExternalUri(new Uri("tel:+491234"), schemes));
    }
}
