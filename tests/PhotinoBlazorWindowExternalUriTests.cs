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
        Assert.IsTrue(new Uri(url).IsAllowedExternalUri(s_defaultSchemes));
    }

    [TestMethod]
    [DataRow("file:///C:/Windows/System32/calc.exe")]
    [DataRow("ms-msdt:/id PCWDiagnostic")]
    [DataRow("search-ms:query=test")]
    [DataRow("app://localhost/settings")]
    [DataRow("javascript:alert(1)")]
    public void IsAllowedExternalUri_RejectsOtherSchemes(string url)
    {
        Assert.IsFalse(new Uri(url).IsAllowedExternalUri(s_defaultSchemes));
    }

    [TestMethod]
    public void IsAllowedExternalUri_RejectsRelativeUri()
    {
        Assert.IsFalse(new Uri("settings", UriKind.Relative).IsAllowedExternalUri(s_defaultSchemes));
    }

    [TestMethod]
    [DataRow("app://localhost/", true)]
    [DataRow("app://localhost/settings", true)]
    [DataRow("app://localhost.evil/settings", false)]
    [DataRow("https://example.com/", false)]
    public void IsApplicationUri_DetectsUrlsUnderAppBase(string url, bool expected)
    {
        Assert.AreEqual(expected, new Uri(url).IsApplicationUri(s_appBaseUri));
    }

    [TestMethod]
    public void IsApplicationUri_RejectsRelativeUri()
    {
        Assert.IsFalse(new Uri("settings", UriKind.Relative).IsApplicationUri(s_appBaseUri));
    }

    [TestMethod]
    [DataRow("app://localhost/index.html#a", "app://localhost/index.html#b", true)]
    [DataRow("APP://LOCALHOST/index.html", "app://localhost/index.html", true)]
    [DataRow("app://localhost/index.html?view=1", "app://localhost/index.html?view=2", false)]
    [DataRow("app://localhost/index.html", "app://localhost/other", false)]
    [DataRow("app://localhost.evil/index.html", "app://localhost/index.html", false)]
    public void MatchesIgnoringFragment_ComparesResourceWithoutFragment(string left, string right, bool expected)
    {
        Assert.AreEqual(expected, new Uri(left).MatchesIgnoringFragment(new Uri(right)));
    }

    [TestMethod]
    public void MatchesIgnoringFragment_RejectsRelativeUri()
    {
        Assert.IsFalse(new Uri("index.html", UriKind.Relative).MatchesIgnoringFragment(s_appBaseUri));
        Assert.IsFalse(s_appBaseUri.MatchesIgnoringFragment(new Uri("index.html", UriKind.Relative)));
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

        Assert.IsTrue(new Uri("tel:+491234").IsAllowedExternalUri(schemes));
    }
}
