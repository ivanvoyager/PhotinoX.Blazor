using System.Collections.ObjectModel;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Photino.Blazor;

/// <summary>
/// A collection of Blazor root components for a Photino Blazor window.
/// </summary>
public sealed class RootComponentsCollection : ObservableCollection<RootComponent>, IJSComponentConfiguration
{
    /// <summary>
    /// Initializes a new collection with its own JavaScript component configuration store.
    /// </summary>
    public RootComponentsCollection()
        : this(new JSComponentConfigurationStore())
    {
    }

    /// <summary>
    /// Initializes a new collection that shares the specified JavaScript component configuration store.
    /// </summary>
    /// <param name="jsComponents">The JavaScript component configuration store to share.</param>
    internal RootComponentsCollection(JSComponentConfigurationStore jsComponents)
    {
        ArgumentNullException.ThrowIfNull(jsComponents);
        JSComponents = jsComponents;
    }

    /// <inheritdoc />
    public JSComponentConfigurationStore JSComponents { get; }

    /// <summary>
    /// Adds a root component.
    /// </summary>
    /// <typeparam name="TComponent">The Blazor component type.</typeparam>
    /// <param name="selector">The CSS selector that identifies where the component is rendered in the host page.</param>
    /// <param name="parameters">Optional component parameters.</param>
    public void Add<TComponent>(string selector, IDictionary<string, object?>? parameters = null)
        where TComponent : IComponent
    {
        Add(typeof(TComponent), selector, parameters);
    }

    /// <summary>
    /// Adds a root component.
    /// </summary>
    /// <param name="componentType">The Blazor component type.</param>
    /// <param name="selector">The CSS selector that identifies where the component is rendered in the host page.</param>
    /// <param name="parameters">Optional component parameters.</param>
    public void Add(Type componentType, string selector, IDictionary<string, object?>? parameters = null)
    {
        Add(CreateComponent(componentType, selector, parameters));
    }

    /// <summary>
    /// Creates and validates a root component description without adding it to the collection.
    /// </summary>
    /// <param name="componentType">The Blazor component type.</param>
    /// <param name="selector">The CSS selector that identifies where the component is rendered in the host page.</param>
    /// <param name="parameters">Optional component parameters.</param>
    /// <returns>The validated root component description.</returns>
    internal static RootComponent CreateComponent(Type componentType, string selector, IDictionary<string, object?>? parameters = null)
    {
        ArgumentNullException.ThrowIfNull(componentType);

        var component = new RootComponent
        {
            ComponentType = componentType,
            Selector = selector,
            Parameters = parameters is null ? null : new Dictionary<string, object?>(parameters)
        };

        component.Validate();
        return component;
    }

    /// <summary>
    /// Validates all root components and rejects duplicate selectors before any component is attached.
    /// </summary>
    internal void Validate()
    {
        var selectors = new HashSet<string>(StringComparer.Ordinal);

        foreach (var component in this)
        {
            component.Validate();

            if (!selectors.Add(component.Selector))
                throw new InvalidOperationException($"There is already a root component with selector '{component.Selector}'.");
        }
    }
}