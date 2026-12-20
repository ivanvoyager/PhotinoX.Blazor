using Microsoft.AspNetCore.Components;
using Photino.Blazor;

namespace PhotinoX.Blazor.Tests;

[TestClass]
public sealed class RootComponentsCollectionTests
{
    [TestMethod]
    public void CreateComponent_ValidatesTypeAndSelector()
    {
        Assert.ThrowsExactly<ArgumentNullException>(
            () => RootComponentsCollection.CreateComponent(null!, "#app"));

        var typeException = Assert.ThrowsExactly<InvalidOperationException>(
            () => RootComponentsCollection.CreateComponent(typeof(string), "#app"));
        Assert.AreEqual("The component type must implement IComponent.", typeException.Message);

        var selectorException = Assert.ThrowsExactly<InvalidOperationException>(
            () => RootComponentsCollection.CreateComponent(typeof(TestComponent), string.Empty));
        Assert.AreEqual("RootComponent requires Selector.", selectorException.Message);
    }

    [TestMethod]
    public void Validate_RejectsDuplicateSelectors()
    {
        var components = new RootComponentsCollection
        {
            new RootComponent
            {
                ComponentType = typeof(TestComponent),
                Selector = "#app"
            },
            new RootComponent
            {
                ComponentType = typeof(TestComponent),
                Selector = "#app"
            }
        };

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => components.Validate());

        Assert.AreEqual("There is already a root component with selector '#app'.", exception.Message);
    }

    [TestMethod]
    public void Validate_AcceptsDistinctSelectors()
    {
        var components = new RootComponentsCollection
        {
            new RootComponent
            {
                ComponentType = typeof(TestComponent),
                Selector = "#app"
            },
            new RootComponent
            {
                ComponentType = typeof(TestComponent),
                Selector = "#sidebar"
            }
        };

        components.Validate();
    }

    private sealed class TestComponent : ComponentBase;
}
