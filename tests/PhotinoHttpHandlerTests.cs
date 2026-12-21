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
                new PhotinoWindowResourceHandler(),
                new NonDisposingHttpMessageHandler(sharedHandler))))
        {
        }

        Assert.IsFalse(sharedHandler.IsDisposed);
    }

    [TestMethod]
    public async Task SendAsync_ResourceRequestUsesResourceHandlerAndDisposesStreamWithResponse()
    {
        var stream = new TrackingStream();
        var resourceHandler = new FixedResourceHandler("app://localhost/test.js", stream);
        var innerHandler = new TrackingHttpMessageHandler();
        using var client = new HttpClient(new PhotinoHttpHandler(resourceHandler, innerHandler));

        using (var response = await client.GetAsync("app://localhost/test.js"))
        {
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.IsFalse(stream.IsDisposed);
        }

        Assert.IsTrue(stream.IsDisposed);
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

    private sealed class TrackingStream : MemoryStream
    {
        public bool IsDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class FixedResourceHandler(string url, Stream stream) : IPhotinoWebResourceHandler
    {
        public Stream? HandleWebRequest(string requestUrl, out string? contentType)
        {
            if (string.Equals(url, requestUrl, StringComparison.Ordinal))
            {
                contentType = "application/javascript";
                return stream;
            }

            contentType = null;
            return null;
        }
    }
}
