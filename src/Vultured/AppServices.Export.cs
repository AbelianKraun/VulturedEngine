using System.Numerics;
#if VULTURED_BROWSER
using Vultured.Player;
#endif

namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>
    /// Exports a node and everything below it as glTF, as they are now: moved, edited and spawned nodes, script meshes, the
    /// values of materials and overrides, painted textures, skeletons, clips, cameras and lights. Write the result with
    /// <see cref="GltfExport.Save"/>, or send its bytes somewhere; <see cref="GltfExport.Report"/> lists what glTF could not
    /// hold. It runs on this thread, so export a large scene behind a loading screen.
    /// </summary>
    /// <exception cref="ArgumentException">The node is hidden, or an option is out of range.</exception>
    public GltfExport ExportGltf(Node node, GltfExportSettings? settings = null) => ExportGltf([node], settings);

    /// <summary>Exports several nodes, each with everything below it, into one model.</summary>
    /// <inheritdoc cref="ExportGltf(Node, GltfExportSettings)"/>
    public GltfExport ExportGltf(IReadOnlyList<Node> nodes, GltfExportSettings? settings = null) => ExportGltf(nodes, settings, null);

    internal GltfExport ExportGltf(IReadOnlyList<Node> nodes, GltfExportSettings? settings, Func<IReadOnlyDictionary<Node, int>, Vector3, AnimationClip>? clip)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        if (nodes.Count == 0) throw new ArgumentException("There is no node to export.", nameof(nodes));
        return GltfScene.Export(nodes[0].Name, nodes, new LiveGltfSource(this), settings, clip: clip);
    }

    /// <summary>Exports the whole scene. On desktop its terrain comes along as a mesh, with its layers in one texture.</summary>
    /// <inheritdoc cref="ExportGltf(Node, GltfExportSettings)"/>
    public GltfExport ExportSceneGltf(GltfExportSettings? settings = null) =>
        GltfScene.Export("Scene", [.. _scene.Root.Children], new LiveGltfSource(this), settings, _scene);

    /// <summary>The running scene: its live meshes and materials first, and its asset keys where a node has none.</summary>
    private sealed class LiveGltfSource(AppServices app) : GltfSource
    {
        protected override ImportedModel ReadModel(string asset) => app.ModelReader(asset);
        protected override SurfaceSettings ReadMaterial(string key) =>
            (app.Assets.LoadImported(key) as MaterialAsset)?.Surface ?? throw new InvalidDataException($"'{key}' is not a material.");

        public override MeshData? Mesh(Node node, out bool made)
        {
            var fromKey = base.Mesh(node, out made);
            if (node.Components?.Cable is not null) return fromKey;
            made = node.Components?.Path is { Geometry: not PathGeometry.None };
            return node.MeshRenderer?.Mesh?.Source ?? fromKey;
        }

        protected override WorldCanvas? CanvasOf(Node node) => app.GetWorldCanvas(node);

#if VULTURED_BROWSER
        protected override byte[]? PixelsOf(Texture texture) => texture is DynamicTexture painted ? painted.Rgba.ToArray() : texture.Pixels;

        protected override byte[] ReadImage(string key) => Bytes(app._openTexture(key, BuildAssetKind.Color) ?? app._openTexture(key, BuildAssetKind.Linear)
            ?? app._openTexture(key, BuildAssetKind.Normal) ?? throw new FileNotFoundException("it is not in the game package."));

        public override GltfSurface? Surface(Node node)
        {
            if (node.Components?.Surface is not null || node.MeshRenderer?.Material is not { } material) return base.Surface(node);
            var file = material.Key is { } key ? Named(key) : null;
            var surface = Keyed(file?.Name ?? "", material.Surface, file?.Maps ?? GltfMaps.None, material.AlbedoTexture?.Sampling ?? file?.Sampling ?? TextureSampling.Default);
            surface = surface with
            {
                Maps = surface.Maps with
                {
                    BaseColor = Live(material.AlbedoTexture) ?? surface.Maps.BaseColor, Normal = Live(material.NormalTexture) ?? surface.Maps.Normal,
                    MetallicRoughness = Live(material.MetallicRoughnessTexture) ?? surface.Maps.MetallicRoughness,
                    Occlusion = Live(material.OcclusionTexture) ?? surface.Maps.Occlusion, Emissive = Live(material.EmissiveTexture) ?? surface.Maps.Emissive,
                },
            };
            return Over(surface, node);
        }

        private static byte[] ReadPixels(Texture texture)
        {
            if (texture is DynamicTexture painted) return GltfImages.Png(painted.Width, painted.Height, painted.Rgba);
            if (texture.Pixels is { } pixels) return GltfImages.Png(texture.Width, texture.Height, pixels);
            return Bytes(texture.Open?.Invoke() ?? throw new InvalidOperationException("the browser keeps no pixels of it."));
        }
#else
        protected override byte[]? PixelsOf(Texture texture)
        {
            if (texture is DynamicTexture painted) return painted.Rgba.ToArray();
            try { return texture.ReadPixels(); }
            catch (Exception error) when (error is NotSupportedException or InvalidOperationException) { return null; }
        }

        protected override byte[] ReadImage(string key)
        {
            // The file as it was imported is better than its compressed copy; a package may hold only the copy.
            try
            {
                var file = Bytes(app.OpenAsset(key));
                if (GltfImages.IsPng(file) || GltfImages.IsJpeg(file)) return file;
            }
            catch (IOException) { }
            return Bytes(app.OpenTextureStream?.Invoke(key, true, false)?.Invoke() ?? app.OpenAsset(key));
        }

        public override GltfSurface? Surface(Node node)
        {
            if (node.MeshRenderer?.Material is not { } material) return base.Surface(node);
            var named = node.Components?.MeshRenderer?.Material is { } key ? Path.GetFileName(key) : "";
            if (ModelPartKey.TryParse(node.Components?.MeshRenderer?.Material, out var part) && Part(part) is { } primitive
                && Model(part.Asset) is var model && primitive.MaterialFor(model, part.Variant) is >= 0 and var index) named = model.Materials[index].Name;
            else if (named.IndexOf('.') is > 0 and var dot) named = named[..dot];
            if (named.StartsWith("builtin:", StringComparison.Ordinal)) named = named["builtin:".Length..];
            var values = new SurfaceSettings
            {
                BaseColor = material.BaseColor, Metallic = material.Metallic, Roughness = material.Roughness, AlphaMode = material.AlphaMode, AlphaCutoff = material.AlphaCutoff,
                NormalStrength = material.NormalStrength, OcclusionStrength = material.OcclusionStrength, EmissiveColor = material.EmissiveColor,
                UvTiling = material.Uv.Tiling, UvOffset = material.Uv.Offset, UvRotation = material.Uv.Rotation, UvScroll = material.Uv.Scroll,
                SeparateNormalUv = material.NormalUv is not null, NormalUvTiling = material.NormalUv?.Tiling ?? Vector2.One, NormalUvOffset = material.NormalUv?.Offset ?? default,
                NormalUvRotation = material.NormalUv?.Rotation ?? 0, NormalUvScroll = material.NormalUv?.Scroll ?? default,
                Projection = material.Projection, Layers = material.Layers, VertexColors = material.VertexColors, ShadingModel = material.ShadingModel, OutlineWidth = material.OutlineWidth,
                Shader = material.Root is CustomMaterial custom ? Path.GetFileName(custom.ShaderPath) : null,
            };
            var (maps, given, layers) = (material.Maps, material.Root.GivenMaps, material.LayerMaps);
            return Over(new(named, values, new()
            {
                BaseColor = Live(material.Albedo), Normal = Live(material.NormalMap),
                MetallicRoughness = Live(maps.Replaces(MaterialProperties.MetallicRoughnessMap) ? maps.MetallicRoughness : given.MetallicRoughness),
                Occlusion = Live(maps.Replaces(MaterialProperties.OcclusionMap) ? maps.Occlusion : given.Occlusion),
                Emissive = Live(maps.Replaces(MaterialProperties.EmissiveMap) ? maps.Emissive : given.Emissive),
                ClearCoat = Live(layers?.ClearCoat), ClearCoatRoughness = Live(layers?.ClearCoatRoughness), ClearCoatNormal = Live(layers?.ClearCoatNormal),
                SheenColor = Live(layers?.SheenColor), SheenRoughness = Live(layers?.SheenRoughness), Anisotropy = Live(layers?.Anisotropy),
                Transmission = Live(layers?.Transmission), Thickness = Live(layers?.Thickness), Iridescence = Live(layers?.Iridescence),
                IridescenceThickness = Live(layers?.IridescenceThickness),
            }, material.Albedo.Key is null && material.NormalMap is { } relief ? relief.Sampling : material.Albedo.Sampling), node);
        }

        private byte[] ReadPixels(Texture texture)
        {
            // A script can give any texture a key, but only one read from a file still shows the file.
            if (texture.GetType() == typeof(Texture) && texture.Key is { } key && ProjectImage(key) is { } file) return file;
            var pixels = texture.ReadPixels();
            return GltfImages.Png(texture.Width, texture.Height, pixels);
        }

        private byte[]? ProjectImage(string key)
        {
            try { return ReadImage(key); }
            catch (Exception error) when (error is IOException or ArgumentException or InvalidDataException or NotSupportedException) { return null; }
        }

        public override GltfGround? Ground(Scene scene) => app._application?.Renderer.Terrain is not { } terrain ? null
            : new(terrain.Heightfield, terrain.Splat, [.. terrain.Layers.Select(GltfGroundLayer.Of)]);
#endif

        /// <summary>The surface under the node's own overrides, with the textures a script gave them.</summary>
        private GltfSurface Over(GltfSurface surface, Node node)
        {
            if (node.MeshRenderer?.Overrides is not { } overrides) return surface;
            surface = Keyed(surface.Name, overrides.Over(surface.Values with { Albedo = null, NormalMap = null, MetallicRoughnessMap = null, OcclusionMap = null, EmissiveMap = null }),
                surface.Maps, surface.Sampling);
            return surface with
            {
                Maps = surface.Maps with
                {
                    BaseColor = Live(overrides.AlbedoTexture) ?? surface.Maps.BaseColor, Normal = Live(overrides.NormalTexture) ?? surface.Maps.Normal,
                    MetallicRoughness = Live(overrides.MetallicRoughnessTexture) ?? surface.Maps.MetallicRoughness,
                    Occlusion = Live(overrides.OcclusionTexture) ?? surface.Maps.Occlusion, Emissive = Live(overrides.EmissiveTexture) ?? surface.Maps.Emissive,
                },
            };
        }

        /// <summary>The image of a texture. The white texel that stands for no map stays out of the file.</summary>
        private GltfImage? Live(Texture? texture) => texture is null || IsWhite(texture) ? null
            : new(texture, texture.Key is { Length: > 0 } key ? Path.GetFileNameWithoutExtension(key) : "Texture", () => ReadPixels(texture));

        private static byte[] Bytes(Stream stream)
        {
            using (stream)
            using (var bytes = new MemoryStream())
            {
                stream.CopyTo(bytes);
                return bytes.ToArray();
            }
        }

        private readonly Dictionary<Texture, bool> _white = new(ReferenceEqualityComparer.Instance);

        private bool IsWhite(Texture texture)
        {
            if (texture is not { Width: 1, Height: 1 } || texture is DynamicTexture) return false;
            if (_white.TryGetValue(texture, out var white)) return white;
#if VULTURED_BROWSER
            return _white[texture] = texture.Pixels is { } pixels && pixels.AsSpan().IndexOfAnyExcept((byte)255) < 0;
#else
            return _white[texture] = !texture.IsDisposed && texture.ReadPixels().AsSpan().IndexOfAnyExcept((byte)255) < 0;
#endif
        }
    }
}
