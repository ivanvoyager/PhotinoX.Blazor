using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Photino.Blazor;
using Photino.NET;

using PhotinoBlazorSynchronizationContext = Photino.Blazor.PhotinoSynchronizationContext;

namespace PhotinoX.Blazor.Tests;

[TestClass]
public sealed class PhotinoWebViewManagerTests
{
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SendMessage")]
    private static extern void SendMessage(PhotinoWebViewManager manager, string message);

    [TestMethod]
    public void IsBlazorMessage_RejectsEmptyAndNullAndAcceptsProtocolMessage()
    {
        Assert.IsFalse(PhotinoWebViewManager.IsBlazorMessage(string.Empty));
        Assert.IsFalse(PhotinoWebViewManager.IsBlazorMessage(null));
        Assert.IsTrue(PhotinoWebViewManager.IsBlazorMessage("__bwv:test"));
    }

    [TestMethod]
    public void IsBlazorUnhandledExceptionNotification_RequiresExactPrefix()
    {
        Assert.IsTrue(PhotinoWebViewManager.IsBlazorUnhandledExceptionNotification(
            """__bwv:["NotifyUnhandledException","boom","stack"]"""));
        Assert.IsTrue(PhotinoWebViewManager.IsBlazorUnhandledExceptionNotification(
            "__bwv:[\"NotifyUnhandledException\","));

        Assert.IsFalse(PhotinoWebViewManager.IsBlazorUnhandledExceptionNotification("""__bwv:["RenderBatch",1,"AAAA"]"""));
        Assert.IsFalse(PhotinoWebViewManager.IsBlazorUnhandledExceptionNotification("""__bwv:["NotifyUnhandledException"]"""));
        Assert.IsFalse(PhotinoWebViewManager.IsBlazorUnhandledExceptionNotification("NotifyUnhandledException"));
        Assert.IsFalse(PhotinoWebViewManager.IsBlazorUnhandledExceptionNotification(string.Empty));
        Assert.IsFalse(PhotinoWebViewManager.IsBlazorUnhandledExceptionNotification(null));
    }

    [TestMethod]
    public void TryParseUnhandledExceptionNotificationPayload_ReadsEscapedMessageAndStackTrace()
    {
        var message = """__bwv:["NotifyUnhandledException","boom \"quoted\"\nsecond line","   at Sample.DisposeAsync()"]""";

        var parsed = PhotinoWebViewManager.TryParseUnhandledExceptionNotificationPayload(message, out var notification);

        Assert.IsTrue(parsed);
        Assert.AreEqual("boom \"quoted\"\nsecond line", notification.Message);
        Assert.AreEqual("   at Sample.DisposeAsync()", notification.StackTrace);
    }

    [TestMethod]
    public void TryParseUnhandledExceptionNotificationPayload_AllowsMissingStackTrace()
    {
        var message = """__bwv:["NotifyUnhandledException","boom",null]""";

        var parsed = PhotinoWebViewManager.TryParseUnhandledExceptionNotificationPayload(message, out var notification);

        Assert.IsTrue(parsed);
        Assert.AreEqual("boom", notification.Message);
        Assert.IsNull(notification.StackTrace);
    }

    [TestMethod]
    [DataRow("__bwv:[\"NotifyUnhandledException\",\"boom\"]", DisplayName = "Missing stack trace element")]
    [DataRow("__bwv:[\"NotifyUnhandledException\",", DisplayName = "Truncated payload")]
    [DataRow("__bwv:[\"NotifyUnhandledException\",\"boom\",\"stack\"", DisplayName = "Unterminated array")]
    [DataRow("__bwv:not json", DisplayName = "Not JSON")]
    [DataRow("__bwv:[\"RenderBatch\",1,\"AAAA\"]", DisplayName = "Other IPC message")]
    [DataRow("NotifyUnhandledException", DisplayName = "No IPC prefix")]
    [DataRow("", DisplayName = "Empty message")]
    public void TryParseUnhandledExceptionNotificationPayload_ReturnsFalseForUnreadablePayload(string message)
    {
        Assert.IsFalse(PhotinoWebViewManager.TryParseUnhandledExceptionNotificationPayload(message, out _));
    }

    [TestMethod]
    public async Task SendMessage_AfterMessagePumpsStopped_ThrowsJSDisconnectedException()
    {
        using var fixture = new ManagerFixture();

        await fixture.Manager.DisposeAsync();

        var exception = Assert.ThrowsExactly<JSDisconnectedException>(
            () => SendMessage(fixture.Manager, "__bwv:test"));

        Assert.AreEqual("The Photino WebView message pump has been stopped.", exception.Message);
    }

    [TestMethod]
    public async Task SendMessage_UnhandledExceptionNotificationAfterMessagePumpsStopped_LogsWithoutThrowing()
    {
        var log = new CapturingLoggerProvider();
        using var fixture = new ManagerFixture(log.CreateLogger("PhotinoX.Blazor.Tests"));
        var notification = """__bwv:["NotifyUnhandledException","component failure","   at Sample.DisposeAsync()"]""";

        await fixture.Manager.DisposeAsync();

        SendMessage(fixture.Manager, notification);

        var entries = log.Entries;
        Assert.AreEqual(1, entries.Count);
        Assert.AreEqual(LogLevel.Error, entries[0].Level);
        StringAssert.Contains(entries[0].Message, "component failure");
        StringAssert.Contains(entries[0].Message, "at Sample.DisposeAsync()");
    }

    [TestMethod]
    public async Task SendMessage_UnreadableUnhandledExceptionNotificationAfterMessagePumpsStopped_LogsPayloadWithoutThrowing()
    {
        var log = new CapturingLoggerProvider();
        using var fixture = new ManagerFixture(log.CreateLogger("PhotinoX.Blazor.Tests"));
        var notification = "__bwv:[\"NotifyUnhandledException\",\"component failure";

        await fixture.Manager.DisposeAsync();

        SendMessage(fixture.Manager, notification);

        var entries = log.Entries;
        Assert.AreEqual(1, entries.Count);
        Assert.AreEqual(LogLevel.Error, entries[0].Level);
        StringAssert.Contains(entries[0].Message, "component failure");
    }

    [TestMethod]
    public async Task RunMessagePump_DoesNotCaptureAmbientExecutionContext()
    {
        var asyncLocal = new AsyncLocal<string?>();
        asyncLocal.Value = "ambient";
        string? observedValue = "not-run";

        await PhotinoWebViewManager.RunMessagePump(() =>
        {
            observedValue = asyncLocal.Value;
            return Task.CompletedTask;
        }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsNull(observedValue);
        Assert.AreEqual("ambient", asyncLocal.Value);
    }

    [TestMethod]
    public void OwnsUri_ReturnsUrlWithoutQueryAndFragment()
    {
        using var fixture = new ManagerFixture();

        Assert.IsTrue(
            fixture.Manager.OwnsUri(new Uri("app://localhost/index.html?cache=1#section"), out var url));
        Assert.AreEqual("app://localhost/index.html", url);

        Assert.IsFalse(
            fixture.Manager.OwnsUri(new Uri("https://example.com/index.html?cache=1#section"), out var externalUrl));
        Assert.AreEqual("https://example.com/index.html", externalUrl);
    }

    [TestMethod]
    public void HandleWebRequestCore_IgnoresUrlsOutsideApplicationOrigin()
    {
        using var fixture = new ManagerFixture();

        var content = fixture.Manager.HandleWebRequestCore("https://example.com/index.html", out var contentType);

        Assert.IsNull(content);
        Assert.IsNull(contentType);
    }

    [TestMethod]
    public void HandleWebRequestCore_ReturnsNewStreamPerRequestWithinApplicationOrigin()
    {
        using var fixture = new ManagerFixture();

        var first = fixture.Manager.HandleWebRequestCore("app://localhost/", out var firstContentType);
        var second = fixture.Manager.HandleWebRequestCore("app://localhost/", out var secondContentType);

        try
        {
            Assert.IsNotNull(first);
            Assert.IsNotNull(second);
            Assert.AreNotSame(first, second);
            Assert.AreEqual(firstContentType, secondContentType);
        }
        finally
        {
            first?.Dispose();
            second?.Dispose();
        }
    }

    private sealed class ManagerFixture : IDisposable
    {
        private readonly ServiceProvider _rootServices;
        private readonly PhotinoWindowServiceProvider _services;

        public ManagerFixture(ILogger? logger = null)
        {
            _rootServices = new ServiceCollection().BuildServiceProvider();
            var options = Options.Create(new PhotinoBlazorOptions());
            _services = new PhotinoWindowServiceProvider(
                _rootServices,
                new PhotinoWindowResourceHandler(),
                options.Value.AppBaseUri);

            var synchronizationContext = new PhotinoBlazorSynchronizationContext(new PhotinoUiDispatcher(new PhotinoDispatcher()));
            var dispatcher = new PhotinoBlazorDispatcher(synchronizationContext);

            Manager = new PhotinoWebViewManager(
                new PhotinoWindow(),
                _services,
                dispatcher,
                new NullFileProvider(),
                new RootComponentsCollection().JSComponents,
                options,
                logger ?? NullLogger<PhotinoBlazorWindow>.Instance);
        }

        public PhotinoWebViewManager Manager { get; }

        public void Dispose()
        {
            _services.Dispose();
            _rootServices.Dispose();
        }
    }
}
