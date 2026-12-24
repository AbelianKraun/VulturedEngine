using System.Numerics;
using System.Text.Json;

namespace Vultured.Editor;

/// <summary>What the nodes of an authored scene draw, read from the project's assets.</summary>
internal sealed class ProjectGltfSource(ProjectAssets assets) : GltfSource
{
    private readonly Dictionary<PathSettings, MeshData?> _paths = [];

    protected override ImportedModel ReadModel(string asset) => assets.Read(asset);
    protected override SurfaceSettings ReadMaterial(string key) => assets.ReadMaterial(key);
    protected override TextureSampling SamplingOf(string key) => assets.ImportSettings(key).Sampling;
    protected override MeshData? BuiltInMesh(string key) => PrimitiveMeshes.PrimitiveMesh(key);

    /// <summary>The source file where it is a PNG or a JPEG, and the pixels the engine draws otherwise.</summary>
    protected override byte[] ReadImage(string key)
    {
        using (var source = assets.Open(key))
        {
            var file = Bytes(source);
            if (GltfImages.IsPng(file) || GltfImages.IsJpeg(file)) return file;
        }
        using var pixels = assets.OpenPixels(key);
        return Bytes(pixels);
    }

    private static byte[] Bytes(Stream stream)
    {
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    public override MeshData? Mesh(Node node, out bool made)
    {
        if (node.Components?.Path is not { Geometry: not PathGeometry.None } path) return base.Mesh(node, out made);
        made = true;
        return _paths.TryGetValue(path, out var mesh) ? mesh : _paths[path] = PathEditing.BuildMesh(path, assets);
    }

    public override GltfSurface? Surface(Node node)
    {
        if (node.Components?.Paint is not { } paint) return base.Surface(node);
        // As in SceneGraphics.ApplyTexturePaint: only a surface or a material asset counts, not a built-in or imported material.
        var values = node.Components.Surface ?? (node.Components.MeshRenderer?.Material is { } key && key.StartsWith(MaterialAssets.Prefix, StringComparison.Ordinal)
            ? assets.ReadMaterial(key[MaterialAssets.Prefix.Length..]) : new());
        var surface = Keyed("", node.Components.MeshRenderer?.Overrides?.Over(values) ?? values, GltfMaps.None, TextureSampling.Default);
        var image = new GltfImage(node, $"{node.Name} paint", () =>
        {
            using var texture = new DynamicTexture(paint.Resolution, paint.Resolution, assets.PaintPixels(paint, values.Albedo));
            foreach (var stroke in paint.Strokes ?? []) TexturePainting.Apply(texture, stroke);
            return GltfImages.Png(texture.Width, texture.Height, texture.Rgba);
        });
        return surface with { Values = surface.Values.AtMeshUvs(), Maps = surface.Maps with { BaseColor = image } };
    }

    public override GltfGround? Ground(Scene scene)
    {
        if (scene.Landscape is not { } settings) return null;
        var field = new LandscapeEditing(assets).Field(settings);
        var splat = new SplatMap(settings.Options.SplatResolution, field.Origin, field.WorldSize);
        splat.AutoPaint(field, LandscapeEditing.LayerRules(settings));
        foreach (var brush in settings.Brushes ?? []) splat.Paint(brush.Layer, brush.Center, brush.Radius, brush.Strength, brush.Falloff);
        var defaults = TerrainLayer.Defaults();
        var layers = settings.Layers?.Select((layer, index) => layer.Texture is { } texture ? assets.ReadLayer(texture, layer.Tiling, layer.Roughness)
            : defaults[index] with { Tiling = layer.Tiling, Roughness = layer.Roughness }) ?? defaults;
        return new(field, splat, [.. layers.Select(layer => new GltfGroundLayer(layer.Rgba, layer.Size, layer.Tiling, layer.Roughness))]);
    }
}

internal static class ModelExport
{
    /// <summary>Exports nodes of a scene, or all of it with its terrain when <paramref name="nodes"/> is null.</summary>
    public static (GltfExport Export, string[] Files) Write(Scene scene, IReadOnlyList<Node>? nodes, ProjectAssets assets, string path, GltfExportSettings settings, bool overwrite)
    {
        path = Path.GetFullPath(path);
        if (!overwrite && File.Exists(path)) throw new IOException($"'{path}' exists already.");
        var name = Path.GetFileNameWithoutExtension(path);
        // The node that a prefab is edited under is not part of it.
        var export = GltfScene.Export(name, nodes ?? [.. scene.Root.Children.Where(node => !node.Transient)], new ProjectGltfSource(assets), settings, nodes is null ? scene : null);
        return (export, export.Save(path));
    }

    /// <summary>The container that the extension of a path names.</summary>
    public static GltfContainer ContainerOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".glb" => GltfContainer.Glb,
        ".gltf" => GltfContainer.Gltf,
        _ => throw new ArgumentException("The file ends in .glb or .gltf."),
    };

    /// <summary>What an export holds, in one line.</summary>
    public static string Summary(GltfExportReport report) => string.Join(", ", new (int Count, string One, string Many)[]
    {
        (report.Nodes, "node", "nodes"), (report.Meshes, "mesh", "meshes"), (report.Triangles, "triangle", "triangles"), (report.Materials, "material", "materials"),
        (report.Textures, "texture", "textures"), (report.Skins, "skeleton", "skeletons"), (report.Animations, "clip", "clips"), (report.Cameras, "camera", "cameras"), (report.Lights, "light", "lights"),
    }.Where(item => item.Count > 0).Select(item => FormattableString.Invariant($"{item.Count:N0} {(item.Count == 1 ? item.One : item.Many)}"))) + $", {Size(report.Bytes)}";

    private static string Size(long bytes) => bytes < 1_000_000 ? FormattableString.Invariant($"{bytes / 1000.0:0.#} KB") : FormattableString.Invariant($"{bytes / 1_000_000.0:0.#} MB");
}

internal sealed partial class EditorTools
{
    private Operation[] ModelExportTools() =>
    [
        Sync("model_export", "Export nodes, a prefab or a whole scene as a .glb or .gltf file, and report what glTF could not hold.", false, args =>
        {
            var scene = project.Load(args.Text("scene")).Scene;
            var nodes = args.Strings("nodeIds") is { Length: > 0 } ids ? ids.Select(id => SceneEditing.Find(scene, Guid.Parse(id))).ToArray() : null;
            var path = Path.Combine(project.PathOnDisk, args.Text("path"));
            var defaults = new GltfExportSettings();
            var (export, files) = ModelExport.Write(scene, nodes, Assets, path, new()
            {
                Container = ModelExport.ContainerOf(path), EmbedTextures = args.Flag("embedTextures"), TextureFormat = Choice(args, "textureFormat", defaults.TextureFormat),
                JpegQuality = args.Index("jpegQuality") ?? defaults.JpegQuality, MaxTextureSize = args.Index("maxTextureSize") ?? defaults.MaxTextureSize,
                Scale = args.Number("scale") ?? defaults.Scale, Axes = Choice(args, "axes", defaults.Axes), AtOrigin = args.Flag("atOrigin") ?? defaults.AtOrigin,
                IncludeHidden = args.Flag("includeHidden") ?? defaults.IncludeHidden, Skins = args.Flag("skins") ?? defaults.Skins,
                Animations = args.Flag("animations") ?? defaults.Animations, Cameras = args.Flag("cameras") ?? defaults.Cameras, Lights = args.Flag("lights") ?? defaults.Lights,
                ApplyModifiers = args.Flag("applyModifiers") ?? defaults.ApplyModifiers, TerrainResolution = args.Index("terrainResolution") ?? defaults.TerrainResolution,
                TerrainTextureSize = args.Index("terrainTextureSize") ?? defaults.TerrainTextureSize,
            }, args.Flag("overwrite") ?? false);
            return new { files, export.Report };
        },
        [
            Scene(), new Parameter("nodeIds", "array", "The nodes to export with everything below them. Omit for the whole scene with its terrain, or the whole prefab.", false, ElementType: "string"),
            Value("path", "File to write, ending in .glb or .gltf: a full path, or one relative to the project folder."), Flag("overwrite", "Replace a file that exists.", false),
            Flag("embedTextures", "Keep the images inside the file. By default a .glb does and a .gltf has them beside it.", false),
            Value("textureFormat", "Keep (the format of the source), Png or Jpeg. An image with transparency is always a PNG.", false),
            new Parameter("jpegQuality", "integer", "1 to 100. Defaults to 90.", false), new Parameter("maxTextureSize", "integer", "Shrinks images whose longer side is larger. 0, the default, keeps the size.", false),
            Number("scale", "Units of the file per metre, such as 100 for centimetres. Defaults to 1."),
            Value("axes", "YUp (the glTF convention and the default), YUpFrontPlusZ (turned half around) or ZUp.", false), Flag("atOrigin", "Move the first node to the origin.", false),
            Flag("includeHidden", "Export hidden nodes too.", false), Flag("skins", "Export skeletons. On by default.", false), Flag("animations", "Export clips. On by default.", false),
            Flag("cameras", "Export cameras. On by default.", false), Flag("lights", "Export lights. On by default.", false),
            Flag("applyModifiers", "Export meshes the engine makes: splines, cables and, with a whole scene, the terrain. On by default.", false),
            new Parameter("terrainResolution", "integer", "Cells along a side of the terrain mesh. Defaults to 256.", false),
            new Parameter("terrainTextureSize", "integer", "Pixels along a side of the baked terrain texture. 0 gives it one color. Defaults to 1024.", false),
        ]),
    ];
}
