namespace Vultured;

/// <summary>Named materials shared by behaviours and nodes in a running scene.</summary>
public sealed class MaterialAssets
{
    internal const string Prefix = "material:";
    private readonly Dictionary<string, Material> _registered = new(StringComparer.Ordinal);
    private readonly Func<string, Material?>? _resolve;

    internal MaterialAssets(Func<string, Material?>? resolve = null) => _resolve = resolve;

    /// <summary>Looks up a name registered by a script or a project-relative .material.json path.</summary>
    public Material? Get(string name) => _registered.GetValueOrDefault(name) ?? _resolve?.Invoke(name);

    /// <summary>Registers a material under a name. The caller retains ownership.</summary>
    public void Register(string name, Material material)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(material);
        _registered.Add(name, material);
    }

    /// <summary>Removes a registered name. Existing nodes retain the material until reassigned.</summary>
    public bool Remove(string name) => _registered.Remove(name);

    /// <summary>Assigns a shared material to a node. Pass null to clear the assignment.</summary>
    public void Assign(Node node, string? name)
    {
        var material = name is null ? null : Get(name) ?? throw new KeyNotFoundException($"Material asset '{name}' was not found.");
        var renderer = node.MeshRenderer ?? node.AddMeshRenderer();
        renderer.Settings = renderer.Settings with { Material = name is null ? null : Prefix + name };
        renderer.Material = material;
        if (node.Components?.Surface is not null) node.Components = node.Components with { Surface = null };
    }
}
