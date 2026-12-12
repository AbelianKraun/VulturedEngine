using System.Numerics;

namespace Vultured;

/// <summary>
/// A shared surface material in the browser player. Every node that draws it sees a change on the next frame, as with
/// the desktop material. The maps keep the keys of the material asset; a script <see cref="Texture"/> set as
/// <see cref="AlbedoTexture"/> or <see cref="NormalTexture"/> replaces that map.
/// </summary>
public class Material
{
    internal Material(SurfaceSettings surface) => Surface = surface;

    /// <summary>The settings the renderer draws, including the map keys of the asset.</summary>
    internal SurfaceSettings Surface { get; private set; }

    /// <summary>A runtime albedo that replaces the asset's map, set by <c>App.CreateMaterial</c> or <c>App.SetMaterialAlbedo</c>.</summary>
    internal Texture? AlbedoTexture { get; set; }

    /// <summary>A runtime normal map that replaces the asset's, set by <c>App.CreateMaterial</c>.</summary>
    internal Texture? NormalTexture { get; init; }

    /// <summary>The height map given to <c>App.CreateMaterial</c>; the browser has no parallax, so nothing draws it.</summary>
    internal Texture? HeightTexture { get; init; }

    public Vector4 BaseColor { get => Surface.BaseColor; set => Surface = Surface with { BaseColor = value }; }
    public float Metallic { get => Surface.Metallic; set => Surface = Surface with { Metallic = Math.Clamp(value, 0, 1) }; }
    public float Roughness { get => Surface.Roughness; set => Surface = Surface with { Roughness = Math.Clamp(value, 0, 1) }; }
    public AlphaMode AlphaMode { get => Surface.AlphaMode; set => Surface = Surface with { AlphaMode = value }; }
    public float AlphaCutoff { get => Surface.AlphaCutoff; set => Surface = Surface with { AlphaCutoff = value }; }
    public float NormalStrength { get => Surface.NormalStrength; set => Surface = Surface with { NormalStrength = value }; }
    public Vector3 EmissiveColor { get => Surface.EmissiveColor; set => Surface = Surface with { EmissiveColor = value }; }
    public float OcclusionStrength { get => Surface.OcclusionStrength; set => Surface = Surface with { OcclusionStrength = value }; }
}

/// <summary>The project's material assets and the materials scripts register, by name.</summary>
public sealed class MaterialAssets
{
    internal const string Prefix = "material:";
    private readonly Dictionary<string, Material> _registered = new(StringComparer.Ordinal);
    private readonly Func<string, Material?> _resolve;

    internal MaterialAssets(Func<string, Material?> resolve) => _resolve = resolve;

    /// <summary>Looks up a name registered by a script or a project-relative .material.json path.</summary>
    public Material? Get(string name) => _registered.GetValueOrDefault(name) ?? _resolve(name);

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
        if (name is not null && Get(name) is null) throw new KeyNotFoundException($"Material asset '{name}' was not found.");
        var components = node.Components ?? new();
        var renderer = components.MeshRenderer ?? new MeshRendererSettings();
        node.Components = components with
        {
            MeshRenderer = renderer with { Material = name is null ? null : Prefix + name },
            Surface = null,
        };
    }

    /// <summary>The material a renderer key names: a registered one or a material asset.</summary>
    internal Material? Resolve(string key) => key.StartsWith(Prefix, StringComparison.Ordinal) ? Get(key[Prefix.Length..]) : null;
}
