using System.Numerics;
using Vultured.Player;

namespace Vultured;

/// <summary>
/// A shared surface material in the browser player. Every node that draws it sees a change on the next frame, as with
/// the desktop material. The maps keep the keys of the material asset; a script <see cref="Texture"/> set as
/// <see cref="AlbedoTexture"/> or <see cref="NormalTexture"/> replaces that map. <see cref="Albedo"/>,
/// <see cref="NormalMap"/> and <see cref="HeightMap"/> return the map as a <see cref="Texture"/>, as on desktop.
/// </summary>
public class Material
{
    private readonly Func<string, BuildAssetKind, Stream?>? _openTexture;
    private Texture? _albedoMap;
    private Texture? _normalMap;
    private Texture? _heightMap;
    private Texture? _white;

    /// <param name="openTexture">Opens an image of the game package, for the getters of the asset's maps.</param>
    internal Material(SurfaceSettings surface, Func<string, BuildAssetKind, Stream?>? openTexture = null)
    {
        Surface = surface;
        _openTexture = openTexture;
    }

    /// <summary>
    /// The built-in or glTF material key this shared material was resolved from, whose glTF images the player draws with
    /// it; null for a material asset or a material a script made.
    /// </summary>
    internal string? Key { get; init; }

    /// <summary>The settings the renderer draws, including the map keys of the asset.</summary>
    internal SurfaceSettings Surface { get; private set; }

    /// <summary>A runtime albedo that replaces the asset's map, set by <c>App.CreateMaterial</c> or <c>App.SetMaterialAlbedo</c>.</summary>
    internal Texture? AlbedoTexture { get; set; }

    /// <summary>A runtime normal map that replaces the asset's, set by <c>App.CreateMaterial</c>.</summary>
    internal Texture? NormalTexture { get; init; }

    /// <summary>The height map given to <c>App.CreateMaterial</c>; the browser has no parallax, so nothing draws it.</summary>
    internal Texture? HeightTexture { get; init; }

    /// <summary>
    /// The albedo the material draws: the script's texture, else the asset's image, else a white texture, as on desktop.
    /// The material owns the textures it creates for the asset's images; each getter returns the same object every time.
    /// </summary>
    public Texture Albedo => AlbedoTexture ?? Map(Surface.Albedo, BuildAssetKind.Color, ref _albedoMap)
        ?? (_white ??= Texture.SolidColor(GraphicsDevice.Browser, Vector4.One));
    /// <summary>The normal map the material draws, from the script or the asset; null without one.</summary>
    public Texture? NormalMap => NormalTexture ?? Map(Surface.NormalMap, BuildAssetKind.Normal, ref _normalMap);
    /// <summary>The height map of the script or the asset; null without one. The browser has no parallax, so nothing draws it.</summary>
    public Texture? HeightMap => HeightTexture ?? Map(Surface.HeightMap, BuildAssetKind.Linear, ref _heightMap);

    public Vector4 BaseColor { get => Surface.BaseColor; set => Surface = Surface with { BaseColor = value }; }
    public float Metallic { get => Surface.Metallic; set => Surface = Surface with { Metallic = Math.Clamp(value, 0, 1) }; }
    public float Roughness { get => Surface.Roughness; set => Surface = Surface with { Roughness = Math.Clamp(value, 0, 1) }; }
    public AlphaMode AlphaMode { get => Surface.AlphaMode; set => Surface = Surface with { AlphaMode = value }; }
    public float AlphaCutoff { get => Surface.AlphaCutoff; set => Surface = Surface with { AlphaCutoff = value }; }
    public float NormalStrength { get => Surface.NormalStrength; set => Surface = Surface with { NormalStrength = value }; }
    public Vector3 EmissiveColor { get => Surface.EmissiveColor; set => Surface = Surface with { EmissiveColor = value }; }
    public float OcclusionStrength { get => Surface.OcclusionStrength; set => Surface = Surface with { OcclusionStrength = value }; }

    /// <summary>The package image <paramref name="key"/>, read once for its size; null when the key is unset or not in the package.</summary>
    private Texture? Map(string? key, BuildAssetKind kind, ref Texture? cache)
    {
        if (cache is not null || key is null || _openTexture?.Invoke(key, kind) is not { } stream) return cache;
        using (stream) return cache = Texture.FromPackage(key, kind, stream);
    }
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
