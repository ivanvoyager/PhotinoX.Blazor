using System.Net;
using Photino.Blazor;

namespace PhotinoX.Blazor.Tests;

[TestClass]
public sealed class PhotinoHttpHandlerTests
{
    [TestMethod]
    public void NonDisposingHttpMessageHandler_DoesNotDisposeWrappedHandler()
    {
        var innerHandler = new TrackingHttpMessageHandler();

        using (var wrapper = new NonDisposingHttpMessageHandler(innerHandler))
        {
        }

        Assert.IsFalse(innerHandler.IsDisposed);
    }

    [TestMethod]
    public void PhotinoHttpHandler_DisposingClientDoesNotDisposeSharedInnerHandler()
    {
        var sharedHandler = new TrackingHttpMessageHandler();

        using (var client = new HttpClient(
            new PhotinoHttpHandler(
                new PhotinoBlazorWindowBinding(new Uri("app://localhost/")),
                new NonDisposingHttpMessageHandler(sharedHandler))))
        {
        }

        Assert.IsFalse(sharedHandler.IsDisposed);
    }

    [TestMethod]
    public async Task SendAsync_UnboundWindowBinding_AppResourceReturnsNotFound()
    {
        var innerHandler = new TrackingHttpMessageHandler();
        using var client = new HttpClient(new PhotinoHttpHandler(new PhotinoBlazorWindowBinding(new Uri("app://localhost/")), innerHandler));

        using var response = await client.GetAsync("app://localhost/test.js");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        Assert.AreEqual(0, innerHandler.SendCount);
    }

    [TestMethod]
    public async Task SendAsync_UnboundWindowBinding_ExternalHttpRequestUsesInnerHandler()
    {
        var innerHandler = new TrackingHttpMessageHandler();
        using var client = new HttpClient(new PhotinoHttpHandler(new PhotinoBlazorWindowBinding(new Uri("app://localhost/")), innerHandler));

        using var response = await client.GetAsync("https://example.com/data.json");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual(1, innerHandler.SendCount);
    }

    [TestMethod]
    public async Task SendAsync_UnboundWindowBinding_NonHttpSchemeReturnsNotFound()
    {
        var innerHandler = new TrackingHttpMessageHandler();
        using var client = new HttpClient(new PhotinoHttpHandler(new PhotinoBlazorWindowBinding(new Uri("app://localhost/")), innerHandler));

        using var response = await client.GetAsync("ftp://example.com/file.json");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        Assert.AreEqual(0, innerHandler.SendCount);
    }

    private sealed class TrackingHttpMessageHandler : HttpMessageHandler
    {
        public bool IsDisposed { get; private set; }

        public int SendCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            SendCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }
}
