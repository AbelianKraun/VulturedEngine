using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    // Must match decal_surface.glsl.
    private const int DecalTilesX = 32;
    private const int DecalTilesY = 18;
    private const int DecalTileCount = DecalTilesX * DecalTilesY;
    private const int DecalArraySize = 128;
    private const int DecalArrayLayers = 128;
    private const int MaxVisibleDecals = 1024;
    private const uint DecalDataBinding = 30, DecalTilesBinding = 31, DecalAlbedoBinding = 32, DecalNormalBinding = 33;

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuDecal
    {
        public Matrix4x4 WorldToBox;
        public Vector4 Tint;
        public Vector4 Surface; // blend, albedo weight, roughness, metallic
        public Vector4 Fade; // grazing cosines, distance fade range
        public Vector4 Maps; // albedo and normal layers, normal strength, DecalMask
        public uint ReceiveMask, Padding0, Padding1, Padding2;
    }

    private readonly record struct DecalBounds(int Left, int Top, int Right, int Bottom);
    private readonly record struct DecalCandidate(DecalInstance Decal, int Sequence);

    private readonly List<DecalCandidate> _decalCandidates = [];
    private readonly GpuDecal[] _visibleDecals = new GpuDecal[MaxVisibleDecals];
    private readonly DecalBounds[] _decalBounds = new DecalBounds[MaxVisibleDecals];
    private readonly uint[] _decalTileCursors = new uint[DecalTileCount];
    private uint[] _decalTileData = new uint[DecalTileCount * 2];
    private readonly LayerCache<Texture> _decalAlbedoLayers = new(DecalArrayLayers);
    private readonly LayerCache<Texture> _decalNormalLayers = new(DecalArrayLayers);
    private readonly SampledImageArray _decalAlbedo, _decalNormals;
    private readonly GpuBuffer _emptyDecalBuffer;
    private bool _warnedDecalCapacity, _warnedDecalTextures;

    private SampledImageArray CreateDecalArray(Format format, string name) =>
        new(_gd, DecalArraySize, (uint)BitOperations.Log2(DecalArraySize) + 1, DecalArrayLayers, format, cube: false, name);

    private GpuBuffer CreateDecalBuffer(ulong size, string name) =>
        new(_gd, size, BufferUsageFlags.StorageBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, name);

    private void BindDecalDescriptors(DescriptorSet set)
    {
        WriteStorageBuffer(set, DecalDataBinding, _emptyDecalBuffer);
        WriteStorageBuffer(set, DecalTilesBinding, _emptyDecalBuffer);
        WriteImage(set, DecalAlbedoBinding, _lightImages.Sampler, _decalAlbedo.View);
        WriteImage(set, DecalNormalBinding, _lightImages.Sampler, _decalNormals.View);
    }

    private void BeginDecals(ReadOnlySpan<DecalInstance> decals)
    {
        _decalAlbedoLayers.BeginFrame();
        _decalNormalLayers.BeginFrame();
        _decalCandidates.Clear();
        for (var i = 0; i < decals.Length; i++)
            _decalCandidates.Add(new(decals[i], i));
        _decalCandidates.Sort(static (a, b) =>
        {
            var order = a.Decal.Settings.SortOrder.CompareTo(b.Decal.Settings.SortOrder);
            return order == 0 ? a.Sequence.CompareTo(b.Sequence) : order;
        });
    }

    private int PrepareDecals(ref Frame frame, ref FrameUniforms uniforms, Vector3 camera, uint layers)
    {
        if (_decalCandidates.Count == 0) return 0;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var frustum = new Frustum(uniforms.ViewProjection);
        Array.Clear(_decalTileCursors);
        var count = 0;
        foreach (var (decal, _) in _decalCandidates)
        {
            var settings = decal.Settings;
            if (!settings.Enabled || settings.Blend <= 0 || settings.Tint.W <= 0 || (settings.ReceiveMask & layers) == 0
                || !DecalProjection.ValidSize(settings.Size)) continue;
            var box = DecalProjection.Box(in decal);
            var bounds = new Aabb(new Vector3(-0.5f), new Vector3(0.5f)).Transform(box);
            if (!frustum.Intersects(bounds) || !Matrix4x4.Invert(box, out var inverse)) continue;
            if (settings.FadeEnd > 0 && bounds.DistanceSquared(camera) >= settings.FadeEnd * settings.FadeEnd)
                continue;
            if (count == MaxVisibleDecals)
            {
                if (!_warnedDecalCapacity) Log.Warning($"More than {MaxVisibleDecals} visible decals in one view.");
                _warnedDecalCapacity = true;
                break;
            }
            var tiles = DecalTiles(box * uniforms.ViewProjection);
            var albedo = DecalLayer(decal.Material.Albedo, _decalAlbedoLayers, _decalAlbedo);
            var normal = DecalLayer(decal.Material.Normal, _decalNormalLayers, _decalNormals);
            if (albedo == -2 || normal == -2) continue;

            var angle = DecalProjection.AngleCosines(settings.AngleStart, settings.AngleEnd);
            _visibleDecals[count] = new GpuDecal
            {
                WorldToBox = inverse,
                Tint = settings.Tint,
                Surface = new Vector4(settings.Blend, settings.AlbedoWeight, settings.Roughness, settings.Metallic),
                Fade = new Vector4(angle.X, angle.Y, Math.Clamp(settings.FadeStart, 0, Math.Max(0, settings.FadeEnd - 0.001f)),
                    settings.FadeEnd),
                Maps = new Vector4(albedo, normal, settings.NormalStrength, (float)settings.Mask),
                ReceiveMask = settings.ReceiveMask,
            };
            _decalBounds[count++] = tiles;
            for (var y = tiles.Top; y <= tiles.Bottom; y++)
            for (var x = tiles.Left; x <= tiles.Right; x++)
                _decalTileCursors[y * DecalTilesX + x]++;
        }

        if (count > 0)
        {
            var words = BuildDecalTileLists(count);
            EnsureDecalBuffer(ref frame.Decals, frame.DescriptorSet, DecalDataBinding,
                (ulong)(count * sizeof(GpuDecal)), "Visible decals");
            EnsureDecalBuffer(ref frame.DecalTiles, frame.DescriptorSet, DecalTilesBinding,
                (ulong)(words * sizeof(uint)), "Decal screen tiles");
            frame.Decals!.Write<GpuDecal>(_visibleDecals.AsSpan(0, count));
            frame.DecalTiles!.Write<uint>(_decalTileData.AsSpan(0, words));
            uniforms.DecalView = new Vector4(count, BitConverter.UInt32BitsToSingle(TerrainLayerMask), 0, 0);
        }
        Timings.Lap("Decals (CPU)", start);
        return count;
    }

    private int DecalLayer(Texture? texture, LayerCache<Texture> cache, SampledImageArray array)
    {
        if (texture is null) return -1;
        var layer = cache.Acquire(texture, out var assigned);
        if (layer >= 0)
        {
            if (assigned) array.Upload(texture, layer, DecalArraySize, reconstructNormal: ReferenceEquals(array, _decalNormals));
            return layer;
        }
        if (!_warnedDecalTextures) Log.Warning($"Decals exceeded {DecalArrayLayers} distinct textures of one type in a frame.");
        _warnedDecalTextures = true;
        return -2;
    }

    private static DecalBounds DecalTiles(in Matrix4x4 boxToClip)
    {
        var min = new Vector2(1);
        var max = new Vector2(-1);
        for (var i = 0; i < 8; i++)
        {
            var corner = new Vector4((i & 1) - 0.5f, ((i >> 1) & 1) - 0.5f, (i >> 2) - 0.5f, 1);
            var clip = Vector4.Transform(corner, boxToClip);
            // Near-plane crossings must never drop pixels when projected corners are behind the camera.
            if (clip.W <= 1e-5f || clip.Z < 0) return new(0, 0, DecalTilesX - 1, DecalTilesY - 1);
            var ndc = new Vector2(clip.X, clip.Y) / clip.W;
            min = Vector2.Min(min, ndc);
            max = Vector2.Max(max, ndc);
        }
        return new(Tile(min.X, DecalTilesX), Tile(min.Y, DecalTilesY), Tile(max.X, DecalTilesX), Tile(max.Y, DecalTilesY));

        static int Tile(float ndc, int count) => Math.Clamp((int)((ndc * 0.5f + 0.5f) * count), 0, count - 1);
    }

    private int BuildDecalTileLists(int count)
    {
        var words = (uint)(DecalTileCount * 2);
        foreach (var tileCount in _decalTileCursors) words += tileCount;
        if (_decalTileData.Length < words) Array.Resize(ref _decalTileData, (int)BitOperations.RoundUpToPowerOf2(words));
        var offset = (uint)(DecalTileCount * 2);
        for (var tile = 0; tile < DecalTileCount; tile++)
        {
            var tileCount = _decalTileCursors[tile];
            _decalTileData[tile * 2] = _decalTileCursors[tile] = offset;
            _decalTileData[tile * 2 + 1] = offset += tileCount;
        }
        for (var i = 0; i < count; i++)
        {
            var bounds = _decalBounds[i];
            for (var y = bounds.Top; y <= bounds.Bottom; y++)
            for (var x = bounds.Left; x <= bounds.Right; x++)
                _decalTileData[_decalTileCursors[y * DecalTilesX + x]++] = (uint)i;
        }
        return (int)words;
    }

    private void EnsureDecalBuffer(ref GpuBuffer? buffer, DescriptorSet set, uint binding, ulong size, string name)
    {
        if (buffer is not null && buffer.Size >= size) return;
        buffer?.Dispose();
        buffer = CreateDecalBuffer(BitOperations.RoundUpToPowerOf2(size), name);
        WriteStorageBuffer(set, binding, buffer);
    }
}
