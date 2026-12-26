using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Photino.Blazor;
using Photino.NET;

using PhotinoBlazorSynchronizationContext = Photino.Blazor.PhotinoSynchronizationContext;

namespace PhotinoX.Blazor.Tests;

[TestClass]
public sealed class PhotinoBlazorWindowResourceTests
{
    [TestMethod]
    public async Task HttpClient_ExistingAppResource_ReturnsOkWithContent()
    {
        using var fixture = new WindowFixture();
        using var client = CreateClient(fixture);

        using var response = await client.GetAsync("app://localhost/existing.json");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual("{\"ok\":true}", await response.Content.ReadAsStringAsync());
        Assert.AreEqual(0, fixture.InnerHandler.SendCount);
    }

    [TestMethod]
    public async Task HttpClient_ExistingHostPage_ReturnsOk()
    {
        using var fixture = new WindowFixture();
        using var client = CreateClient(fixture);

        using var response = await client.GetAsync("app://localhost/index.html");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("text/html", response.Content.Headers.ContentType?.MediaType);
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "Host page");
        Assert.AreEqual(0, fixture.InnerHandler.SendCount);
    }

    [TestMethod]
    public async Task HttpClient_MissingAppFile_ReturnsNotFound()
    {
        using var fixture = new WindowFixture();
        using var client = CreateClient(fixture);

        using var response = await client.GetAsync("app://localhost/missing.json");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        Assert.AreEqual("text/plain", response.Content.Headers.ContentType?.MediaType);
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "missing.json");
        Assert.AreEqual(0, fixture.InnerHandler.SendCount);
    }

    [TestMethod]
    public async Task HttpClient_HeadAppResource_ReturnsHeadersWithoutBody()
    {
        using var fixture = new WindowFixture();
        using var client = CreateClient(fixture);

        using var response = await client.SendAsync(
            new HttpRequestMessage(HttpMethod.Head, "app://localhost/existing.json"));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual(string.Empty, await response.Content.ReadAsStringAsync());
        Assert.AreEqual(0, fixture.InnerHandler.SendCount);
    }

    [TestMethod]
    public async Task HttpClient_MissingSpaRoute_ReturnsNotFoundWithoutHostPageFallback()
    {
        using var fixture = new WindowFixture();
        using var client = CreateClient(fixture);

        using var response = await client.GetAsync("app://localhost/missing-spa-route");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Host page", body);
        Assert.AreEqual(0, fixture.InnerHandler.SendCount);
    }

    [TestMethod]
    public async Task HttpClient_NonGetOrHeadAppRequest_ReturnsMethodNotAllowed()
    {
        using var fixture = new WindowFixture();
        using var client = CreateClient(fixture);

        using var response = await client.PostAsync("app://localhost/existing.json", new StringContent("{}"));

        Assert.AreEqual(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.IsTrue(response.Content.Headers.TryGetValues("Allow", out var allowValues));
        CollectionAssert.AreEquivalent(new[] { "GET", "HEAD" }, allowValues.ToList());
        Assert.AreEqual(0, fixture.InnerHandler.SendCount);
    }

    [TestMethod]
    public async Task HttpClient_ExternalHttpRequest_FallsBackToInnerHandler()
    {
        using var fixture = new WindowFixture();
        using var client = CreateClient(fixture);

        using var response = await client.GetAsync("https://example.com/data.json");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual(1, fixture.InnerHandler.SendCount);
    }

    [TestMethod]
    public async Task HttpClient_UnresolvedNonHttpRequest_ReturnsNotFound()
    {
        using var fixture = new WindowFixture();
        using var client = CreateClient(fixture);

        using var response = await client.GetAsync("ftp://example.com/file.json");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        Assert.AreEqual(0, fixture.InnerHandler.SendCount);
    }

    [TestMethod]
    public async Task HttpClient_DirectWindowHandler_UsesResourceSemantics()
    {
        using var fixture = new WindowFixture();
        using var client = new HttpClient(new PhotinoHttpHandler(fixture.BlazorWindow, fixture.InnerHandler));

        using var response = await client.GetAsync("app://localhost/missing.json");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        Assert.AreEqual(0, fixture.InnerHandler.SendCount);
    }

    [TestMethod]
    public async Task HttpClient_RelativeRequestUri_IsPassedToInnerHandler()
    {
        using var fixture = new WindowFixture();
        using var invoker = new HttpMessageInvoker(new PhotinoHttpHandler(fixture.ResourceHandler, fixture.InnerHandler));

        using var response = await invoker.SendAsync(
            new HttpRequestMessage(HttpMethod.Get, new Uri("relative/path", UriKind.Relative)),
            CancellationToken.None);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual(1, fixture.InnerHandler.SendCount);
    }

    [TestMethod]
    public async Task HttpClient_AfterWindowDisposed_ReturnsNotFound()
    {
        using var fixture = new WindowFixture();
        using var client = CreateClient(fixture);

        await fixture.BlazorWindow.DisposeAsyncCore();

        using var response = await client.GetAsync("app://localhost/existing.json");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        Assert.AreEqual(0, fixture.InnerHandler.SendCount);
    }

    [TestMethod]
    public async Task HttpClient_ExternalHttpRequestAfterWindowDisposed_StillUsesInnerHandler()
    {
        using var fixture = new WindowFixture();
        using var client = CreateClient(fixture);

        await fixture.BlazorWindow.DisposeAsyncCore();

        using var response = await client.GetAsync("https://example.com/data.json");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual(1, fixture.InnerHandler.SendCount);
    }

    [TestMethod]
    public async Task WebViewResourceRequest_AfterWindowDisposed_ReturnsNull()
    {
        using var fixture = new WindowFixture();

        await fixture.BlazorWindow.DisposeAsyncCore();

        var stream = fixture.BlazorWindow.HandleWebRequest("app://localhost/existing.json", out var contentType);

        Assert.IsNull(stream);
        Assert.IsNull(contentType);
    }

    [TestMethod]
    public void WebViewResourceRequest_ExtensionlessRoute_UsesHostPageFallback()
    {
        using var fixture = new WindowFixture();

        using var stream = fixture.BlazorWindow.HandleWebRequest("app://localhost/missing-spa-route", out var contentType);

        Assert.IsNotNull(stream);
        Assert.AreEqual("text/html", contentType);
        using var reader = new StreamReader(stream);
        StringAssert.Contains(reader.ReadToEnd(), "Host page");
    }

    private static HttpClient CreateClient(WindowFixture fixture) =>
        new(new PhotinoHttpHandler(fixture.ResourceHandler, fixture.InnerHandler));

    private sealed class WindowFixture : IDisposable
    {
        private readonly ServiceProvider _rootServices;
        private readonly PhysicalFileProvider _fileProvider;
        private readonly string _tempDirectory;

        public WindowFixture()
        {
            _tempDirectory = Path.Combine(Path.GetTempPath(), "PhotinoBlazorResourceTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDirectory);
            File.WriteAllText(Path.Combine(_tempDirectory, "index.html"), "<!DOCTYPE html><html><body><app>Host page</app></body></html>");
            File.WriteAllText(Path.Combine(_tempDirectory, "existing.json"), "{\"ok\":true}");

            _fileProvider = new PhysicalFileProvider(_tempDirectory);
            _rootServices = new ServiceCollection().BuildServiceProvider();
            Window = new PhotinoWindow();

            var options = Options.Create(new PhotinoBlazorOptions());
            ResourceHandler = new PhotinoWindowResourceHandler();
            var services = new PhotinoWindowServiceProvider(_rootServices, ResourceHandler, options.Value.AppBaseUri);
            var synchronizationContext = new PhotinoBlazorSynchronizationContext(new PhotinoUiDispatcher(new PhotinoDispatcher()));
            var dispatcher = new PhotinoBlazorDispatcher(synchronizationContext);
            var logger = NullLogger<PhotinoBlazorWindow>.Instance;
            WebViewManager = new PhotinoWebViewManager(
                Window,
                services,
                dispatcher,
                _fileProvider,
                RootComponents.JSComponents,
                options,
                logger);

            BlazorWindow = new PhotinoBlazorWindow(Window, WebViewManager, RootComponents, services, options.Value, logger);
            ResourceHandler.Handler = BlazorWindow;
        }

        public PhotinoWindow Window { get; }

        public PhotinoWebViewManager WebViewManager { get; }

        public RootComponentsCollection RootComponents { get; } = new();

        public PhotinoBlazorWindow BlazorWindow { get; }

        public PhotinoWindowResourceHandler ResourceHandler { get; }

        public TrackingHttpMessageHandler InnerHandler { get; } = new();

        public void Dispose()
        {
            BlazorWindow.DisposeAsyncCore().GetAwaiter().GetResult();
            _rootServices.Dispose();
            _fileProvider.Dispose();

            try
            {
                Directory.Delete(_tempDirectory, recursive: true);
            }
            catch
            {
            }
        }
    }

    private sealed class TrackingHttpMessageHandler : HttpMessageHandler
    {
        public int SendCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            SendCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("inner")
            });
        }
    }
}
