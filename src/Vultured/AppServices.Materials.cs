namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>
    /// A material that follows <paramref name="parent"/> in everything it does not set itself: change the parent and every
    /// instance changes with it. Setting a property overrides it, <see cref="Material.Revert"/> goes back, and an
    /// instance can be the parent of another. Take a material asset from <see cref="Materials"/>. Released on exit.
    /// </summary>
    public Material CreateMaterialInstance(Material parent)
    {
#if VULTURED_BROWSER
        return new Material(parent);
#else
        return Own(new Material(parent));
#endif
    }

    /// <summary>
    /// Changes one of a material's textures for every node that uses it. On an instance this overrides the parent's
    /// texture; <see cref="Material.Revert"/> takes it back. The caller keeps the texture alive while it is drawn.
    /// </summary>
    public void SetMaterialTexture(Material material, MaterialMap map, Texture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        if (!Enum.IsDefined(map)) throw new ArgumentOutOfRangeException(nameof(map));
        if (map == MaterialMap.Albedo) SetMaterialAlbedo(material, texture);
        else material.SetMap((MaterialProperties)map, texture);
    }

    /// <summary>The values <paramref name="node"/> draws in place of its material's, or null when it has none.</summary>
    public MaterialOverrides? GetMaterialOverrides(Node node) => node.MeshRenderer?.Overrides;

    /// <summary>
    /// Replaces the overrides of <paramref name="node"/>, leaving its material and the other nodes that use it alone.
    /// Cheap enough for every frame. To change one value, start from the current ones:
    /// <c>App.SetMaterialOverrides(node, (App.GetMaterialOverrides(node) ?? new()) with { Roughness = 0.2f })</c>.
    /// </summary>
    /// <exception cref="ArgumentException">The node has no Mesh Renderer component.</exception>
    public void SetMaterialOverrides(Node node, MaterialOverrides? overrides)
    {
        var renderer = node.MeshRenderer ?? throw new ArgumentException(node.Runtime.Sprite is not null
            ? $"Node '{node.Name}' draws a sprite, which has no material. Set the Tint and Emission of App.GetSprite(node)."
            : $"Node '{node.Name}' has no Mesh Renderer component.", nameof(node));
        renderer.Overrides = overrides;
    }

    /// <summary>
    /// Sets a parameter of the custom shader <paramref name="node"/> draws with, for this node only: it goes into the
    /// node's overrides, and the other nodes with the material keep its value. Cheap enough for every frame. Change
    /// <see cref="Material.Parameters"/> to change it for all of them.
    /// </summary>
    /// <exception cref="ArgumentException">The node has no Mesh Renderer component, or <paramref name="name"/> is empty.</exception>
    public void SetShaderParameter(Node node, string name, ShaderValue value)
    {
        node.MeshRenderer?.SharedParameters?.Check(name, value);
        var overrides = GetMaterialOverrides(node) ?? new();
        if (overrides.ShaderParameters is { } set && set.TryGetValue(name, out var current) && current == value) return;
        SetMaterialOverrides(node, overrides with { ShaderParameters = (overrides.ShaderParameters ?? new()).With(name, value) });
    }

    /// <summary>Makes <paramref name="node"/> draw its material's value of a shader parameter again.</summary>
    public void ResetShaderParameter(Node node, string name)
    {
        if (GetMaterialOverrides(node) is { ShaderParameters: { } values } overrides && values.ContainsKey(name))
            SetMaterialOverrides(node, overrides with { ShaderParameters = values.Without(name) });
    }

    /// <summary>
    /// The value of a shader parameter <paramref name="node"/> draws: its own, its material's or the shader's default.
    /// Null when its material has no custom shader or the shader does not declare <paramref name="name"/>.
    /// </summary>
    public ShaderValue? GetShaderParameter(Node node, string name)
    {
        if (node.MeshRenderer?.SharedParameters is not { } parameters || parameters.Layout.Find(name) is not { Parameter: var parameter }) return null;
        return node.MeshRenderer.Overrides?.ShaderParameters is { } own && own.TryGetValue(name, out var value) && value.Fits(parameter.Type)
            ? value : parameters.Get(name);
    }

    /// <summary>Makes <paramref name="node"/> draw its material's own values again.</summary>
    public void ClearMaterialOverrides(Node node)
    {
        if (node.MeshRenderer is { Overrides: not null } renderer) renderer.Overrides = null;
    }

    /// <summary>
    /// The values <paramref name="node"/> draws once its material's parents and its own overrides are applied; null when
    /// it has no Mesh Renderer or no material.
    /// </summary>
    public MaterialValues? GetMaterialValues(Node node) => node.MeshRenderer?.Values;

    /// <summary>
    /// The nodes that draw the parts of <paramref name="node"/>'s mesh, in the order of the model's material slots: the
    /// node itself, or the child an imported model has for each part when its mesh has several. Each takes its own overrides.
    /// </summary>
    public IReadOnlyList<Node> GetMaterialSlots(Node node)
    {
        if (node.MeshRenderer is not null) return [node];
        var slots = new List<Node>();
        foreach (var child in node.Children)
            if (child.MeshRenderer is not null && child.Name.EndsWith($" part {slots.Count}", StringComparison.Ordinal)) slots.Add(child);
        return slots;
    }
}
