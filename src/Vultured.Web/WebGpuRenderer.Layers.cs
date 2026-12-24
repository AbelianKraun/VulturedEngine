using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using Vultured.Player;

namespace Vultured.Web;

/// <summary>
/// Dynamic layers in the browser: each surface gets a texture array (one layer per layer texture), an array of its tiled
/// layer textures and a buffer with its values and UVs. Every frame only the rectangles scripts changed go to WebGPU, in
/// one call per surface. A <see cref="DynamicTexture"/> drawn elsewhere goes through <see cref="TextureId"/>.
/// </summary>
internal sealed partial class WebGpuRenderer
{
    /// <summary>Side of the tiled layer textures, resampled so they share one array.</summary>
    private const int PatternSize = 256;
    private readonly Dictionary<DynamicLayerSurface, GpuLayers> _layerSurfaces = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<DynamicLayerSurface> _usedSurfaces = new(ReferenceEqualityComparer.Instance);
    private static readonly List<int> _rects = [];
    private static byte[] _upload = new byte[4096];
    private static int _uploadLength;

    private sealed class GpuLayers(int id, int generation, MeshData? unwrapped)
    {
        public int Id { get; } = id;
        public int Generation { get; } = generation;
        /// <summary>The unwrapped copy of the node's mesh, 0 when the layers use the mesh's own UVs.</summary>
        public int Mesh { get; } = unwrapped is null ? 0 : Upload(unwrapped);
        private readonly MorphState? _morph = MorphGeometry.Create(unwrapped?.Vertices.Count ?? 0, unwrapped?.MorphTargets ?? []) is { } morphs ? new(morphs) : null;

        /// <summary>The copy to draw, in the shape that the morph targets of the node's mesh give it now.</summary>
        public int Draw(MeshRenderer? renderer) =>
            _morph is not null && renderer?.RefreshMorphs() is { } morph ? MorphedMesh(_morph.Follow(morph), 0, unwrapped!) : Mesh;
    }

    /// <summary>The WebGPU resources of a Dynamic layers surface, rebuilt when it was, with its changed rectangles sent.</summary>
    private GpuLayers PrepareLayers(DynamicLayerSurface surface)
    {
        _usedSurfaces.Add(surface);
        if (_layerSurfaces.TryGetValue(surface, out var gpu) && gpu.Generation != surface.Generation)
        {
            Release(gpu);
            _layerSurfaces.Remove(surface);
            gpu = null;
        }
        if (gpu is null)
        {
            var texels = surface.Texels;
            var parameters = surface.ShaderParameters();
            var data = new byte[parameters.Length * 16 + Math.Max(1, texels.Uvs.Length) * 8];
            MemoryMarshal.AsBytes(parameters.AsSpan()).CopyTo(data);
            MemoryMarshal.AsBytes(texels.Uvs.AsSpan()).CopyTo(data.AsSpan(parameters.Length * 16));
            var id = AddLayerSurface(surface.Resolution, Math.Max(1, surface.Layers.Count), PatternSize, data);
            for (var i = 0; i < surface.Layers.Count; i++)
            {
                if (surface.Layers[i].Settings.Texture is { } key && PatternTexels(key) is { } pattern) LayerPattern(id, i, pattern);
                var texture = surface.Layers[i].Texture;
                texture.Dirty.Clear();
                texture.Dirty.Add(new TexelRect(0, 0, texture.Width, texture.Height));
            }
            _layerSurfaces[surface] = gpu = new GpuLayers(id, surface.Generation, texels.Remapped);
        }
        _rects.Clear();
        _uploadLength = 0;
        var changed = false;
        for (var i = 0; i < surface.Layers.Count; i++) changed |= Pack(surface.Layers[i].Texture, i, append: true);
        if (changed) WriteLayers(gpu.Id, [.. _rects], _upload.AsSpan(0, _uploadLength).ToArray());
        return gpu;
    }

    /// <summary>Appends the changed rectangles of <paramref name="texture"/> as (layer, x, y, width, height) and their rows.</summary>
    private static bool Pack(DynamicTexture texture, int layer, bool append = false)
    {
        if (!append)
        {
            _rects.Clear();
            _uploadLength = 0;
        }
        var dirty = texture.Dirty;
        if (dirty.IsEmpty) return false;
        var pixels = texture.Rgba;
        foreach (var rect in dirty.Rects)
        {
            _rects.AddRange([layer, rect.X, rect.Y, rect.Width, rect.Height]);
            var row = rect.Width * 4;
            var needed = _uploadLength + row * rect.Height;
            if (needed > _upload.Length) Array.Resize(ref _upload, Math.Max(needed, _upload.Length * 2));
            for (var y = 0; y < rect.Height; y++)
            {
                pixels.Slice(((rect.Y + y) * texture.Width + rect.X) * 4, row).CopyTo(_upload.AsSpan(_uploadLength));
                _uploadLength += row;
            }
        }
        dirty.Clear();
        return true;
    }

    /// <summary>A tiled layer texture resampled to <see cref="PatternSize"/> squared, or null with a warning when it is missing.</summary>
    private byte[]? PatternTexels(string key)
    {
        using var stream = assets.OpenTexture(key, BuildAssetKind.Color);
        if (stream is null)
        {
            Log.Warning($"A dynamic layer draws without its texture '{key}': it is not in the game package.");
            return null;
        }
        var data = CookedTexture.ReadData(stream);
        var level = 0;
        while (level + 1 < data.Levels.Length && CookedTexture.Dimension(data.Width, level + 1) >= PatternSize
            && CookedTexture.Dimension(data.Height, level + 1) >= PatternSize) level++;
        return WebSceneRendering.ResizeRgba(data.DecodeLevel(level), CookedTexture.Dimension(data.Width, level),
            CookedTexture.Dimension(data.Height, level), PatternSize);
    }

    /// <summary>Frees the surfaces no draw used since the last call: removed nodes and components.</summary>
    private void ReleaseUnusedRuntime()
    {
        foreach (var surface in _layerSurfaces.Keys.Where(surface => !_usedSurfaces.Contains(surface)).ToArray())
        {
            Release(_layerSurfaces[surface]);
            _layerSurfaces.Remove(surface);
        }
        _usedSurfaces.Clear();
    }

    private static void Release(GpuLayers gpu)
    {
        ReleaseLayerSurface(gpu.Id);
        if (gpu.Mesh != 0) ReleaseMesh(gpu.Mesh);
    }

    private void ReleaseRuntime()
    {
        foreach (var gpu in _layerSurfaces.Values) Release(gpu);
        ForgetRuntime();
    }

    /// <summary>The device was replaced: every surface is built again whole.</summary>
    private void ForgetRuntime() => _layerSurfaces.Clear();
    [JSImport("addLayerSurface", "vulturedWeb")]
    private static partial int AddLayerSurface(int size, int layers, int patternSize, byte[] data);
    [JSImport("layerPattern", "vulturedWeb")]
    private static partial void LayerPattern(int surface, int layer, byte[] rgba);
    [JSImport("writeLayers", "vulturedWeb")]
    private static partial void WriteLayers(int surface, int[] rects, byte[] rgba);
    [JSImport("releaseLayerSurface", "vulturedWeb")]
    private static partial void ReleaseLayerSurface(int surface);
}
