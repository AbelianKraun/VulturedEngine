using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

internal enum ShadowLightKind { Point, Spot, Area }

/// <summary>
/// Decides each frame which point, spot and area lights have shadow maps, at what size, and where those maps sit in the
/// atlas. A light keeps its slot and tiles while it stays selected at the same size, so its cached depth stays valid.
/// It runs without a GPU; the renderer draws what it plans.
/// </summary>
internal sealed class LocalShadowPlanner
{
    public const int SlotCount = LocalShadowMath.PointCapacity + LocalShadowMath.ConeCapacity;
    public const int TileCount = LocalShadowMath.PointCapacity * LocalShadowMath.Faces + LocalShadowMath.ConeCapacity;

    /// <summary>Layout of LocalShadow in common.glsl (std140).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuShadow
    {
        /// <summary>First tile, 1 for a point light's six faces, then A and B of depth = A + B / distance.</summary>
        public Vector4 Projection;
        /// <summary>Texels along a tile, bias, normal bias, half-width of the map at one metre.</summary>
        public Vector4 Filter;
        /// <summary>Half-width of the light source (xyz) and the distance from the eye where the shadow ends.</summary>
        public Vector4 SourceX;
        /// <summary>Half-height of the light source (xyz). w = 1 marks a sphere whose radius is SourceX.x.</summary>
        public Vector4 SourceY;
    }

    internal sealed class Slot(int firstTile, int tileCount)
    {
        public readonly int FirstTile = firstTile;
        public readonly int TileCount = tileCount;
        public readonly ShadowTile[] Tiles = new ShadowTile[tileCount];
        public readonly Matrix4x4[] Views = new Matrix4x4[tileCount];
        public readonly ShadowCache Cache = new();
        public ShadowLightKind Kind;
        /// <summary>Index among the lights of its kind, or -1 for a free slot.</summary>
        public int LightIndex = -1;
        public bool Active;
        public bool Dirty;
        public bool DrawTerrain;
        public Vector3 Position;
        public float Range;
        /// <summary>Light channels whose renderers are drawn into the map.</summary>
        public uint ShadowChannels;
        /// <summary>Texels along each tile, or 0 when the slot holds none.</summary>
        public int Resolution;
        public GpuShadow Gpu;
        internal PointShadowResolution Tier;
        internal int WantedResolution;

        internal bool Is(ShadowLightKind kind, int index) => LightIndex == index && Kind == kind;
    }

    private readonly ShadowAtlas _atlas = new();
    private readonly List<ShadowCandidate> _candidates = [];
    private readonly List<Slot> _ranked = [];

    public Slot[] Slots { get; } = [.. Enumerable.Range(0, SlotCount).Select(i => i < LocalShadowMath.PointCapacity
        ? new Slot(i * LocalShadowMath.Faces, LocalShadowMath.Faces)
        : new Slot(LocalShadowMath.PointCapacity * (LocalShadowMath.Faces - 1) + i, 1))];

    /// <summary>Point lights with a shadow map this frame.</summary>
    public int Points { get; private set; }
    /// <summary>Spot and area lights with a shadow map this frame.</summary>
    public int Cones { get; private set; }
    /// <summary>Layers the image needs to hold every tile in use.</summary>
    public int LayersUsed { get; private set; }

    /// <summary>The slot of a light counted from 1, or 0 when it has no shadow map: <see cref="GpuLight.AxisB"/>.W.</summary>
    public int SlotNumber(ShadowLightKind kind, int index)
    {
        for (var i = 0; i < Slots.Length; i++)
            if (Slots[i].Active && Slots[i].Is(kind, index)) return i + 1;
        return 0;
    }

    public void Plan(ReadOnlySpan<PointLight> points, ReadOnlySpan<SpotLight> spots, ReadOnlySpan<RectLight> rects,
        Vector3 camera, SceneRendering settings)
    {
        foreach (var slot in Slots) slot.Active = slot.Dirty = false;
        _ranked.Clear();

        // Lights past the renderer's limit are not shaded, so they get no map.
        points = points[..Math.Min(points.Length, ClusteredLights.MaxLights)];
        spots = spots[..Math.Min(spots.Length, ClusteredLights.MaxLights - points.Length)];
        rects = rects[..Math.Min(rects.Length, ClusteredLights.MaxLights - points.Length - spots.Length)];

        _candidates.Clear();
        foreach (ref readonly var light in points)
            _candidates.Add(new(light.Position, light.Range, light.Color, light.Shadow.Casts));
        Span<int> selected = stackalloc int[LocalShadowMath.ConeCapacity];
        Points = LocalShadowMath.Select(CollectionsMarshal.AsSpan(_candidates), camera, settings.PointShadowDistance,
            selected[..Math.Clamp(settings.PointShadowBudget, 0, LocalShadowMath.PointCapacity)]);
        foreach (var index in Claim(selected[..Points], points.Length))
            SetPoint(Find(ShadowLightKind.Point, index), in points[index], settings.PointShadowDistance);

        _candidates.Clear();
        foreach (ref readonly var light in spots)
            _candidates.Add(new(light.Position, light.Range, light.Color, light.Shadow.Casts));
        foreach (ref readonly var light in rects)
        {
            var area = 4 * Vector3.Cross(light.Right, light.Up).Length();
            _candidates.Add(new(light.Position, light.Range, light.Color * light.Intensity * area, light.Shadow.Casts && area > 0));
        }
        Cones = LocalShadowMath.Select(CollectionsMarshal.AsSpan(_candidates), camera, settings.SpotShadowDistance,
            selected[..Math.Clamp(settings.SpotShadowBudget, 0, LocalShadowMath.ConeCapacity)]);
        foreach (var index in Claim(selected[..Cones], spots.Length, cones: true))
        {
            if (index < spots.Length)
                SetSpot(Find(ShadowLightKind.Spot, index), in spots[index], camera, settings.SpotShadowDistance);
            else
                SetArea(Find(ShadowLightKind.Area, index - spots.Length), in rects[index - spots.Length], camera, settings.SpotShadowDistance);
        }
        Pack(settings.Tier);
    }

    /// <summary>Forgets every light and its depth, as when the scene or the image goes away.</summary>
    public void Clear()
    {
        foreach (var slot in Slots)
        {
            slot.LightIndex = -1;
            slot.Active = slot.Dirty = false;
            slot.Resolution = 0;
            slot.Cache.Clear();
        }
        _atlas.Clear();
        Points = Cones = LayersUsed = 0;
    }

    /// <summary>Marks every map to be drawn again, after the image was replaced.</summary>
    public void Invalidate()
    {
        foreach (var slot in Slots) slot.Cache.Clear();
    }

    /// <summary>
    /// Gives every selected light a slot: lights that had one keep it, before any newcomer takes a slot over. Cone
    /// candidates count spots first and areas after <paramref name="split"/>.
    /// </summary>
    private ReadOnlySpan<int> Claim(ReadOnlySpan<int> selected, int split, bool cones = false)
    {
        var slots = cones ? Slots.AsSpan(LocalShadowMath.PointCapacity) : Slots.AsSpan(0, LocalShadowMath.PointCapacity);
        foreach (var candidate in selected)
        {
            var (kind, index) = Identify(candidate);
            foreach (var slot in slots)
                if (slot.Is(kind, index)) slot.Active = true;
        }
        foreach (var candidate in selected)
        {
            var (kind, index) = Identify(candidate);
            Slot? target = null;
            foreach (var slot in slots)
            {
                if (slot.Is(kind, index)) { target = slot; break; }
                if (!slot.Active && (target is null || slot.LightIndex < 0 && target.LightIndex >= 0)) target = slot;
            }
            if (!target!.Is(kind, index))
            {
                (target.Kind, target.LightIndex, target.WantedResolution) = (kind, index, 0);
                target.Cache.Clear();
            }
            target.Active = true;
            _ranked.Add(target);
        }
        return selected;

        (ShadowLightKind, int) Identify(int candidate) => !cones ? (ShadowLightKind.Point, candidate)
            : candidate < split ? (ShadowLightKind.Spot, candidate) : (ShadowLightKind.Area, candidate - split);
    }

    private Slot Find(ShadowLightKind kind, int index) => Slots[SlotNumber(kind, index) - 1];

    private static void SetPoint(Slot slot, in PointLight light, float shadowDistance)
    {
        var near = LocalShadowMath.NearPlane(light.Shadow.NearPlane, light.Range);
        for (var face = 0; face < LocalShadowMath.Faces; face++)
            slot.Views[face] = LocalShadowMath.FaceMatrix(light.Position, near, light.Range, face);
        Describe(slot, light.Position, light.Range, near, light.Range, 1, light.Shadow, shadowDistance);
        SetSphere(slot, light.Shadow.Softness);
        slot.ShadowChannels = light.ShadowChannels;
        slot.WantedResolution = LocalShadowMath.PointResolution(light.Shadow.Resolution);
    }

    private static void SetSpot(Slot slot, in SpotLight light, Vector3 camera, float shadowDistance)
    {
        var direction = light.Direction.LengthSquared() > 1e-12f ? Vector3.Normalize(light.Direction) : -Vector3.UnitY;
        var near = LocalShadowMath.NearPlane(light.Shadow.NearPlane, light.Range);
        var tangent = LocalShadowMath.SpotTangent(light.OuterAngle);
        var up = MathF.Abs(direction.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
        slot.Views[0] = LocalShadowMath.MapMatrix(light.Position, direction, up, tangent, near, light.Range);
        Describe(slot, light.Position, light.Range, near, light.Range, tangent, light.Shadow, shadowDistance);
        SetSphere(slot, light.Shadow.Softness);
        slot.ShadowChannels = light.ShadowChannels;
        SetConeResolution(slot, light.Shadow.Resolution, Vector3.Distance(light.Position, camera), light.Range);
    }

    private static void SetArea(Slot slot, in RectLight light, Vector3 camera, float shadowDistance)
    {
        // The range counts from the nearest point of the rectangle, so the map reaches a half-diagonal further.
        var range = light.Range + (light.Right + light.Up).Length();
        var near = LocalShadowMath.NearPlane(light.Shadow.NearPlane, range);
        slot.Views[0] = LocalShadowMath.MapMatrix(light.Position, Vector3.Normalize(Vector3.Cross(light.Right, light.Up)),
            Vector3.Normalize(light.Up), LocalShadowMath.AreaTangent, near, range);
        Describe(slot, light.Position, range, near, range, LocalShadowMath.AreaTangent, light.Shadow, shadowDistance);
        var softness = Softness(light.Shadow.Softness);
        slot.Gpu.SourceX = new Vector4(light.Right * softness, slot.Gpu.SourceX.W);
        slot.Gpu.SourceY = new Vector4(light.Up * softness, 0);
        slot.ShadowChannels = light.ShadowChannels;
        SetConeResolution(slot, light.Shadow.Resolution, Vector3.Distance(light.Position, camera), light.Range);
    }

    private static void Describe(Slot slot, Vector3 position, float range, float near, float far, float tangent,
        in LightShadow shadow, float shadowDistance)
    {
        (slot.Position, slot.Range) = (position, range);
        var bias = Factor(shadow.Bias);
        slot.Gpu = new GpuShadow
        {
            Projection = new Vector4(slot.FirstTile, slot.TileCount > 1 ? 1 : 0, far / (far - near), -near * far / (far - near)),
            Filter = new Vector4(0, bias, bias * Factor(shadow.NormalBias), tangent),
            SourceX = new Vector4(0, 0, 0, shadowDistance),
        };

        static float Factor(float value) => float.IsFinite(value) ? Math.Clamp(value, 0f, 16f) : 1f;
    }

    private static float Softness(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, 10) : 0;

    private static void SetSphere(Slot slot, float radius)
    {
        slot.Gpu.SourceX.X = Softness(radius);
        slot.Gpu.SourceY = new Vector4(0, 0, 0, 1);
    }

    private static void SetConeResolution(Slot slot, PointShadowResolution tier, float distance, float range)
    {
        if (slot.Tier != tier) slot.WantedResolution = 0;
        slot.Tier = tier;
        slot.WantedResolution = LocalShadowMath.ConeResolution(tier, distance, range, slot.WantedResolution);
    }

    /// <summary>Shrinks the weakest of the largest maps until all fit, then gives every slot whose size changed new tiles.</summary>
    private void Pack(QualityTier tier)
    {
        Span<int> sizes = stackalloc int[SlotCount];
        var texels = 0L;
        for (var i = 0; i < _ranked.Count; i++)
        {
            sizes[i] = tier.LocalShadowSize(_ranked[i].WantedResolution);
            texels += Area(i, sizes);
        }
        while (texels > ShadowAtlas.Capacity)
        {
            // Point lights rank first in the list, so among equal sizes the weakest spot or area light shrinks first.
            var victim = 0;
            for (var i = 1; i < _ranked.Count; i++)
                if (sizes[i] >= sizes[victim]) victim = i;
            texels -= Area(victim, sizes);
            sizes[victim] /= 2;
            texels += Area(victim, sizes);
        }

        foreach (var slot in Slots)
        {
            var ranked = _ranked.IndexOf(slot);
            if (slot.Resolution != 0 && (ranked < 0 || slot.Resolution != sizes[ranked])) Release(slot);
        }
        if (!PlaceMissing(sizes))
        {
            // Free squares are too scattered. An empty atlas takes every size that passed the check above.
            foreach (var slot in Slots) Release(slot);
            _atlas.Clear();
            if (!PlaceMissing(sizes)) throw new InvalidOperationException("The shadow maps do not fit the atlas.");
        }

        LayersUsed = 0;
        foreach (var slot in _ranked)
        {
            slot.Gpu.Filter.X = slot.Resolution;
            foreach (var tile in slot.Tiles) LayersUsed = Math.Max(LayersUsed, tile.Layer + 1);
        }
    }

    private long Area(int ranked, ReadOnlySpan<int> sizes) => (long)sizes[ranked] * sizes[ranked] * _ranked[ranked].TileCount;

    private bool PlaceMissing(ReadOnlySpan<int> sizes)
    {
        for (var size = LocalShadowMath.MaxConeResolution; size >= ShadowAtlas.MinTile; size /= 2)
        for (var i = 0; i < _ranked.Count; i++)
        {
            var slot = _ranked[i];
            if (sizes[i] != size || slot.Resolution != 0) continue;
            for (var tile = 0; tile < slot.TileCount; tile++)
            {
                if (_atlas.Allocate(size) is not { } placed)
                {
                    while (--tile >= 0) _atlas.Free(slot.Tiles[tile]);
                    return false;
                }
                slot.Tiles[tile] = placed;
            }
            slot.Resolution = size;
            slot.Cache.Clear();
        }
        return true;
    }

    private void Release(Slot slot)
    {
        if (slot.Resolution == 0) return;
        foreach (var tile in slot.Tiles) _atlas.Free(tile);
        slot.Resolution = 0;
        slot.Cache.Clear();
    }
}
