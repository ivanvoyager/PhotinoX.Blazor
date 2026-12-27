using Microsoft.AspNetCore.Components;
using Photino.Blazor;

namespace PhotinoX.Blazor.Tests;

[TestClass]
public sealed class PhotinoBlazorWindowBindingTests
{
    private static readonly Uri AppBaseUri = new("app://localhost/");

    [TestMethod]
    public void Constructor_SetsAppBaseUri()
    {
        var binding = new PhotinoBlazorWindowBinding(AppBaseUri);

        Assert.AreEqual(AppBaseUri, binding.AppBaseUri);
    }

    [TestMethod]
    public void Constructor_WhenAppBaseUriIsNull_ThrowsArgumentNullException()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => new PhotinoBlazorWindowBinding(null!));
    }

    [TestMethod]
    public void Window_BeforeBind_IsNullAndNotBound()
    {
        var binding = new PhotinoBlazorWindowBinding(AppBaseUri);

        Assert.IsFalse(binding.IsBound);
        Assert.IsNull(binding.Window);
    }

    [TestMethod]
    public async Task Bind_SetsWindowAndIsBound()
    {
        await using var host = BlazorAppTestHost.Create(builder => builder.RootComponents.Add<TestComponent>("#app"));
        var window = host.App.MainBlazorWindow;
        var binding = new PhotinoBlazorWindowBinding(AppBaseUri);

        binding.Bind(window);

        Assert.IsTrue(binding.IsBound);
        Assert.AreSame(window, binding.Window);
    }

    [TestMethod]
    public async Task Bind_WhenAlreadyBound_ThrowsInvalidOperationException()
    {
        await using var host = BlazorAppTestHost.Create(builder => builder.RootComponents.Add<TestComponent>("#app"));
        var window = host.App.MainBlazorWindow;
        var binding = new PhotinoBlazorWindowBinding(AppBaseUri);
        binding.Bind(window);

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => binding.Bind(window));

        Assert.AreEqual($"The {nameof(PhotinoBlazorWindow)} binding is already set.", exception.Message);
        Assert.IsTrue(binding.IsBound);
        Assert.AreSame(window, binding.Window);
    }

    [TestMethod]
    public void Bind_WhenNull_ThrowsArgumentNullException()
    {
        var binding = new PhotinoBlazorWindowBinding(AppBaseUri);

        Assert.ThrowsExactly<ArgumentNullException>(() => binding.Bind(null!));
        Assert.IsFalse(binding.IsBound);
        Assert.IsNull(binding.Window);
    }

    private sealed class TestComponent : ComponentBase;
}
