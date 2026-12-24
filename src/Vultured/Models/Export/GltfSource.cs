using System.Numerics;

namespace Vultured;

/// <param name="Id">Two images with equal ids are written once.</param>
/// <param name="Read">The encoded image: PNG, JPEG or anything else the engine decodes.</param>
internal sealed record GltfImage(object Id, string Name, Func<byte[]> Read)
{
    public bool Equals(GltfImage? other) => Id.Equals(other?.Id);
    public override int GetHashCode() => Id.GetHashCode();
}

/// <summary>The maps of a surface, in the order glTF materials take them.</summary>
internal sealed record GltfMaps
{
    public static GltfMaps None { get; } = new();

    public GltfImage? BaseColor { get; init; }
    public GltfImage? Normal { get; init; }
    public GltfImage? MetallicRoughness { get; init; }
    public GltfImage? Occlusion { get; init; }
    public GltfImage? Emissive { get; init; }
    public GltfImage? ClearCoat { get; init; }
    public GltfImage? ClearCoatRoughness { get; init; }
    public GltfImage? ClearCoatNormal { get; init; }
    public GltfImage? SheenColor { get; init; }
    public GltfImage? SheenRoughness { get; init; }
    public GltfImage? Anisotropy { get; init; }
    public GltfImage? Transmission { get; init; }
    public GltfImage? Thickness { get; init; }
    public GltfImage? Iridescence { get; init; }
    public GltfImage? IridescenceThickness { get; init; }
}

/// <summary>What a node is drawn with: the values of its material under its own overrides, and the images behind its maps.</summary>
/// <param name="Name">Empty for the settings of one node, which name no material.</param>
/// <param name="Values">Its image keys are only read where <see cref="GltfSource.Keyed"/> turned them into <paramref name="Maps"/>.</param>
internal sealed record GltfSurface(string Name, SurfaceSettings Values, GltfMaps Maps, TextureSampling Sampling);

/// <param name="Rgba">Color in sRGB and height in alpha.</param>
/// <param name="Tint">Linear color that multiplies the image.</param>
internal readonly record struct GltfGroundLayer(byte[] Rgba, int Size, float Tiling, float Roughness, Vector3 Tint)
{
    /// <summary>The roughness is the layer's times the average of its map, since the exported terrain has one value.</summary>
    public static GltfGroundLayer Of(TerrainLayer layer)
    {
        var roughness = layer.Roughness;
        if (layer.RoughnessMap is { } map)
        {
            var sum = 0L;
            for (var green = 1; green < map.Length; green += 4) sum += map[green];
            roughness *= sum / (map.Length / 4 * 255f);
        }
        return new(layer.Rgba, layer.Size, layer.Tiling, roughness, layer.Tint);
    }
}

internal sealed record GltfGround(Heightfield Field, SplatMap Splat, IReadOnlyList<GltfGroundLayer> Layers);

/// <summary>
/// Where an export finds what a node draws. The base class reads the asset keys of the scene; the running game puts its live
/// meshes and materials first, and the editor adds what it builds from settings.
/// </summary>
internal abstract class GltfSource
{
    private readonly Dictionary<string, ImportedModel> _models = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, ImportedPrimitive>> _parts = new(StringComparer.Ordinal);

    protected abstract ImportedModel ReadModel(string asset);
    /// <summary>A material asset, with what it takes from its parents.</summary>
    protected abstract SurfaceSettings ReadMaterial(string key);
    protected abstract byte[] ReadImage(string key);
    protected virtual TextureSampling SamplingOf(string key) => TextureSampling.Default;
    protected virtual MeshData? BuiltInMesh(string key) => null;

    /// <summary>The terrain the scene draws, or null.</summary>
    public virtual GltfGround? Ground(Scene scene) => null;

    public ImportedModel Model(string asset) => _models.TryGetValue(asset, out var model) ? model : _models[asset] = ReadModel(asset);

    /// <summary>The primitive a <c>glb:</c> mesh or material key names, or null when the model has no such part.</summary>
    public ImportedPrimitive? Part(ModelPartKey key)
    {
        if (!_parts.TryGetValue(key.Asset, out var parts))
        {
            _parts[key.Asset] = parts = new(StringComparer.Ordinal);
            ModelHierarchy.CreateHierarchy(Model(key.Asset), key.Asset, (name, primitive) => parts[name] = primitive);
        }
        return parts.GetValueOrDefault((key with { Variant = null }).ToString());
    }

    /// <summary>The geometry a node draws, in its own space.</summary>
    /// <param name="made">The engine makes the mesh from other data, such as a spline.</param>
    public virtual MeshData? Mesh(Node node, out bool made)
    {
        made = node.Components?.Cable is not null;
        if (made) return CableMesh(node);
        return node.Components?.MeshRenderer?.Mesh is not { } key ? null
            : ModelPartKey.TryParse(key, out var part) ? Part(part)?.Data : BuiltInMesh(key);
    }

    /// <summary>The tube of a cable as it hangs now.</summary>
    private static MeshData? CableMesh(Node node)
    {
        if (node.Runtime.Cable?.Draw(0)?.Source is not { } tube || !Matrix4x4.Invert(node.WorldMatrix, out var inverse)) return null;
        var data = new MeshData();
        data.Indices.AddRange(tube.Indices);
        foreach (var vertex in tube.Vertices)
            data.Vertices.Add(vertex with { Position = Vector3.Transform(vertex.Position, inverse), Normal = Vector3.TransformNormal(vertex.Normal, inverse) });
        return data;
    }

    /// <summary>The World canvas of a node, filled with its GUI, or null.</summary>
    protected abstract WorldCanvas? CanvasOf(Node node);

    /// <summary>The RGBA pixels of a texture that a canvas shows, or null when nobody has them.</summary>
    protected abstract byte[]? PixelsOf(Texture texture);

    /// <summary>The picture a World canvas shows now, and the rectangle it is on, which is null for the node's own mesh.</summary>
    public (GltfSurface Surface, MeshData? Quad)? Canvas(Node node)
    {
        if (node.Components?.WorldCanvas is not { } settings || CanvasOf(node) is not { Valid: true } canvas) return null;
        var picture = new GltfImage(canvas, $"{node.Name} canvas", () => GltfImages.Png(settings.PixelWidth, settings.PixelHeight, CanvasPicture.Draw(canvas, PixelsOf)));
        var (emissive, blended) = (settings.Shading == WorldCanvasShading.Emissive, settings.Background.W < 1);
        // As the canvas's own material: one that glows has no colour of its own, and its transparency is in the same picture.
        return (new($"{node.Name} canvas", new()
        {
            BaseColor = emissive ? new(0, 0, 0, 1) : Vector4.One, EmissiveColor = emissive ? new(settings.Brightness) : Vector3.Zero, Roughness = settings.Roughness,
            AlphaMode = blended ? AlphaMode.Blend : AlphaMode.Opaque,
        }, new() { BaseColor = emissive && !blended ? null : picture, Emissive = emissive ? picture : null }, new(Wrap: TextureWrap.Clamp)), canvas.Quad?.Source);
    }

    /// <summary>What a node is drawn with, or null when nothing gives it a material.</summary>
    public virtual GltfSurface? Surface(Node node)
    {
        var renderer = node.Components?.MeshRenderer;
        var surface = node.Components?.Surface is { } own ? Keyed("", own, GltfMaps.None, TextureSampling.Default)
            : Named(renderer?.Material ?? (node.Components is { Cable: not null } or { Path.Geometry: not PathGeometry.None } ? "builtin:Default" : ""));
        return surface is not null && renderer?.Overrides is { } overrides ? Keyed(surface.Name, overrides.Over(surface.Values), surface.Maps, surface.Sampling) : surface;
    }

    protected GltfSurface? Named(string key)
    {
        if (key.StartsWith(MaterialAssets.Prefix, StringComparison.Ordinal)) return Asset(key[MaterialAssets.Prefix.Length..]);
        if (ModelPartKey.TryParse(key, out var part))
            return Part(part) is { } primitive && Model(part.Asset) is var model ? Imported(model, primitive.MaterialFor(model, part.Variant)) : null;
        return key switch
        {
            "builtin:Default" => new("Default", new() { BaseColor = new(0.16f, 0.60f, 0.77f, 1), Roughness = 0.7f }, GltfMaps.None, TextureSampling.Default),
            "builtin:Ground" => new("Ground", new() { BaseColor = new(0.15f, 0.20f, 0.24f, 1), Roughness = 0.7f }, GltfMaps.None, TextureSampling.Default),
            _ => null,
        };
    }

    private GltfSurface Asset(string key)
    {
        var name = Path.GetFileName(key);
        return Keyed(name[..(name.IndexOf('.') is > 0 and var dot ? dot : name.Length)], ReadMaterial(key), GltfMaps.None, TextureSampling.Default);
    }

    /// <summary>The surface whose image keys replace <paramref name="maps"/>.</summary>
    protected GltfSurface Keyed(string name, SurfaceSettings values, GltfMaps maps, TextureSampling sampling)
    {
        if ((values.Albedo ?? values.NormalMap ?? values.MetallicRoughnessMap ?? values.OcclusionMap ?? values.EmissiveMap) is { } first) sampling = SamplingOf(first);
        return new(name, values, maps with
        {
            BaseColor = Image(values.Albedo) ?? maps.BaseColor, Normal = Image(values.NormalMap) ?? maps.Normal,
            MetallicRoughness = Image(values.MetallicRoughnessMap) ?? maps.MetallicRoughness, Occlusion = Image(values.OcclusionMap) ?? maps.Occlusion,
            Emissive = Image(values.EmissiveMap) ?? maps.Emissive, ClearCoatNormal = Image(values.ClearCoatNormalMap) ?? maps.ClearCoatNormal,
        }, sampling);
    }

    protected GltfImage? Image(string? key) => key is null or "" ? null : new(key, Path.GetFileNameWithoutExtension(key), () => ReadImage(key));

    /// <summary>A material of a model file, or the engine's default one for -1.</summary>
    public GltfSurface Imported(ImportedModel model, int index)
    {
        if (index < 0) return new("Default", new(), GltfMaps.None, TextureSampling.Default);
        var material = model.Materials[index];
        if (material.Asset is { } asset) return Asset(asset);
        var layers = material.LayerMaps ?? new(-1, -1, -1, -1, -1, -1, -1, -1, -1, -1);
        return new(material.Name, new()
        {
            BaseColor = material.BaseColor, Metallic = material.Metallic ?? 0, Roughness = material.Roughness ?? 0.6f,
            NormalStrength = material.NormalStrength ?? 1, OcclusionStrength = material.OcclusionStrength ?? 1,
            EmissiveColor = material.EmissiveColor ?? Vector3.Zero, AlphaMode = material.AlphaMode, AlphaCutoff = material.AlphaCutoff,
            UvTiling = material.Uv.Tiling, UvOffset = material.Uv.Offset, UvRotation = material.Uv.Rotation,
            SeparateNormalUv = material.NormalUv is not null, NormalUvTiling = material.NormalUv?.Tiling ?? Vector2.One,
            NormalUvOffset = material.NormalUv?.Offset ?? default, NormalUvRotation = material.NormalUv?.Rotation ?? 0, Layers = material.Layers,
        }, new()
        {
            BaseColor = Map(material.BaseColorImage), Normal = Map(material.NormalImage), MetallicRoughness = Map(material.MetallicRoughnessImage),
            Occlusion = Map(material.OcclusionImage), Emissive = Map(material.EmissiveImage), ClearCoat = Map(layers.ClearCoat),
            ClearCoatRoughness = Map(layers.ClearCoatRoughness), ClearCoatNormal = Map(layers.ClearCoatNormal), SheenColor = Map(layers.SheenColor),
            SheenRoughness = Map(layers.SheenRoughness), Anisotropy = Map(layers.Anisotropy), Transmission = Map(layers.Transmission),
            Thickness = Map(layers.Thickness), Iridescence = Map(layers.Iridescence), IridescenceThickness = Map(layers.IridescenceThickness),
        }, material.Sampling ?? TextureSampling.Default);

        GltfImage? Map(int image) => image < 0 ? null : new(model.Images[image], model.Images[image].Name, () => model.Images[image].Content);
    }
}
