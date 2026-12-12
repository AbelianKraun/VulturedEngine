using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// The CPU half of the decal pass, shared by the desktop renderer and the web player: sorts a frame's decals by
/// <see cref="DecalSettings.SortOrder"/>, keeps those that reach the view, packs them as decal_surface.glsl reads them
/// and bins them into screen tiles. The caller gives each texture its array layer and uploads <see cref="Visible"/> and
/// <see cref="TileWords"/>.
/// </summary>
internal sealed class DecalBatcher
{
    // Must match decal_surface.glsl and mesh.wgsl.
    public const int TilesX = 32;
    public const int TilesY = 18;
    public const int TileCount = TilesX * TilesY;
    public const int MaxVisible = 1024;

    /// <summary>One visible decal, as the shaders read it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct GpuDecal
    {
        public Matrix4x4 WorldToBox;
        public Vector4 Tint;
        public Vector4 Surface; // blend, albedo weight, roughness, metallic
        public Vector4 Fade; // grazing cosines, distance fade range
        public Vector4 Maps; // albedo and normal layers, normal strength, DecalMask
        public uint ReceiveMask, Padding0, Padding1, Padding2;
    }

    private readonly record struct Bounds(int Left, int Top, int Right, int Bottom);
    private readonly record struct Candidate(DecalInstance Decal, int Sequence);

    private readonly List<Candidate> _candidates = [];
    private readonly GpuDecal[] _visible = new GpuDecal[MaxVisible];
    private readonly Bounds[] _bounds = new Bounds[MaxVisible];
    private readonly uint[] _tileCursors = new uint[TileCount];
    private uint[] _tileData = new uint[TileCount * 2];
    private int _count, _words;
    private bool _warnedCapacity;

    /// <summary>The decals <see cref="Prepare"/> kept, in draw order.</summary>
    public ReadOnlySpan<GpuDecal> Visible => _visible.AsSpan(0, _count);

    /// <summary>
    /// Per tile, row by row, the first and one-past-last index into the same array; then the decal indices of every
    /// tile in draw order. Empty when no decal is visible.
    /// </summary>
    public ReadOnlySpan<uint> TileWords => _tileData.AsSpan(0, _count == 0 ? 0 : _words);

    public bool HasCandidates => _candidates.Count > 0;

    /// <summary>Starts a frame with its decals, sorted by sort order and then by their order in <paramref name="decals"/>.</summary>
    public void Begin(ReadOnlySpan<DecalInstance> decals)
    {
        _candidates.Clear();
        _count = 0;
        for (var i = 0; i < decals.Length; i++)
            _candidates.Add(new(decals[i], i));
        _candidates.Sort(static (a, b) =>
        {
            var order = a.Decal.Settings.SortOrder.CompareTo(b.Decal.Settings.SortOrder);
            return order == 0 ? a.Sequence.CompareTo(b.Sequence) : order;
        });
    }

    /// <summary>
    /// Keeps the decals that are enabled, visible to <paramref name="viewProjection"/>, within their fade distance of
    /// <paramref name="camera"/> and received by <paramref name="layers"/>, and returns how many. <paramref name="layer"/>
    /// gives a texture its array layer (the flag asks for a normal map): -1 for none, -2 to skip the decal because the
    /// array is full. <paramref name="yUp"/> is the NDC convention: true where +Y is the top of the screen (WebGPU), false
    /// where it is the bottom (Vulkan with a flipped projection).
    /// </summary>
    public int Prepare(in Matrix4x4 viewProjection, Vector3 camera, uint layers, bool yUp, Func<Texture?, bool, int> layer)
    {
        _count = 0;
        if (_candidates.Count == 0) return 0;
        var frustum = new Frustum(viewProjection);
        Array.Clear(_tileCursors);
        foreach (var (decal, _) in _candidates)
        {
            var settings = decal.Settings;
            if (!settings.Enabled || settings.Blend <= 0 || settings.Tint.W <= 0 || (settings.ReceiveMask & layers) == 0
                || !DecalProjection.ValidSize(settings.Size)) continue;
            var box = DecalProjection.Box(in decal);
            var bounds = new Aabb(new Vector3(-0.5f), new Vector3(0.5f)).Transform(box);
            if (!frustum.Intersects(bounds) || !Matrix4x4.Invert(box, out var inverse)) continue;
            if (settings.FadeEnd > 0 && bounds.DistanceSquared(camera) >= settings.FadeEnd * settings.FadeEnd)
                continue;
            if (_count == MaxVisible)
            {
                if (!_warnedCapacity) Log.Warning($"More than {MaxVisible} visible decals in one view.");
                _warnedCapacity = true;
                break;
            }
            var tiles = Tiles(box * viewProjection, yUp);
            var albedo = layer(decal.Material.Albedo, false);
            var normal = layer(decal.Material.Normal, true);
            if (albedo == -2 || normal == -2) continue;

            var angle = DecalProjection.AngleCosines(settings.AngleStart, settings.AngleEnd);
            _visible[_count] = new GpuDecal
            {
                WorldToBox = inverse,
                Tint = settings.Tint,
                Surface = new Vector4(settings.Blend, settings.AlbedoWeight, settings.Roughness, settings.Metallic),
                Fade = new Vector4(angle.X, angle.Y, Math.Clamp(settings.FadeStart, 0, Math.Max(0, settings.FadeEnd - 0.001f)),
                    settings.FadeEnd),
                Maps = new Vector4(albedo, normal, settings.NormalStrength, (float)settings.Mask),
                ReceiveMask = settings.ReceiveMask,
            };
            _bounds[_count++] = tiles;
            for (var y = tiles.Top; y <= tiles.Bottom; y++)
            for (var x = tiles.Left; x <= tiles.Right; x++)
                _tileCursors[y * TilesX + x]++;
        }
        if (_count > 0) _words = BuildTileLists();
        return _count;
    }

    // The screen tiles, counted from the top-left, that the box covers.
    private static Bounds Tiles(in Matrix4x4 boxToClip, bool yUp)
    {
        var min = new Vector2(1);
        var max = new Vector2(-1);
        for (var i = 0; i < 8; i++)
        {
            var corner = new Vector4((i & 1) - 0.5f, ((i >> 1) & 1) - 0.5f, (i >> 2) - 0.5f, 1);
            var clip = Vector4.Transform(corner, boxToClip);
            // Near-plane crossings must never drop pixels when projected corners are behind the camera.
            if (clip.W <= 1e-5f || clip.Z < 0) return new(0, 0, TilesX - 1, TilesY - 1);
            var ndc = new Vector2(clip.X, yUp ? -clip.Y : clip.Y) / clip.W;
            min = Vector2.Min(min, ndc);
            max = Vector2.Max(max, ndc);
        }
        return new(Tile(min.X, TilesX), Tile(min.Y, TilesY), Tile(max.X, TilesX), Tile(max.Y, TilesY));

        static int Tile(float ndc, int count) => Math.Clamp((int)((ndc * 0.5f + 0.5f) * count), 0, count - 1);
    }

    private int BuildTileLists()
    {
        var words = (uint)(TileCount * 2);
        foreach (var tileCount in _tileCursors) words += tileCount;
        if (_tileData.Length < words) Array.Resize(ref _tileData, (int)BitOperations.RoundUpToPowerOf2(words));
        var offset = (uint)(TileCount * 2);
        for (var tile = 0; tile < TileCount; tile++)
        {
            var tileCount = _tileCursors[tile];
            _tileData[tile * 2] = _tileCursors[tile] = offset;
            _tileData[tile * 2 + 1] = offset += tileCount;
        }
        for (var i = 0; i < _count; i++)
        {
            var bounds = _bounds[i];
            for (var y = bounds.Top; y <= bounds.Bottom; y++)
            for (var x = bounds.Left; x <= bounds.Right; x++)
                _tileData[_tileCursors[y * TilesX + x]++] = (uint)i;
        }
        return (int)words;
    }
}
