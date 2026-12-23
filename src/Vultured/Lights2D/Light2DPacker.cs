using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>One 2D light as the sprite shaders read it: nine vec4, the Light2D struct of lights2d.glsl and mesh.wgsl.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuLight2D
{
    /// <summary>World position and height, and the <see cref="Light2DType"/>.</summary>
    public Vector4 PositionType;
    /// <summary>Colour times intensity, and the <see cref="Light2DBlend"/>.</summary>
    public Vector4 ColorBlend;
    /// <summary>Radius, inner radius, falloff and radius of the source.</summary>
    public Vector4 Reach;
    /// <summary>Direction of a spot light, and the cosines of its outer and inner angles.</summary>
    public Vector4 Cone;
    /// <summary>First row of the shadow map or -1, the distance its depth 1 stands for, the distance of the nearest edge, and the strength.</summary>
    public Vector4 Shadow;
    /// <summary>First corner and number of corners of a freeform light, image layer, and the layer groups it reaches as bits.</summary>
    public Vector4 Outline;
    /// <summary>What takes a point of the world, relative to the light, to the image of a sprite light, from 0 to 1.</summary>
    public Vector4 CookieU, CookieV;
    /// <summary>The part of the image layer: left, top, right and bottom.</summary>
    public Vector4 CookieRect;
}

/// <summary>An edge that blocks a light, relative to it: two vec4, the instance layout of the shadow pass.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ShadowEdge2D
{
    public Vector2 A, B;
    public float Row, Range;
    public Vector2 Unused;
}

/// <summary>
/// Packs the 2D lights a view needs, for the desktop <c>Light2DRenderer</c> and the web player alike. Every light with
/// shadows gets one or more rows of a map that holds, for each direction around it, how far the first thing that blocks it
/// is. Sorting layers that the same lights and casters reach form a group, so a sprite only carries its group.
/// </summary>
internal sealed class Light2DPacker
{
    public const int MaxLights = 256;
    /// <summary>Directions in a row of the shadow map, and its rows.</summary>
    public const int ShadowDirections = 2048, ShadowRows = 256;
    public const int MaxPoints = 4096;
    /// <summary>A light's reach over the groups is a float's worth of whole numbers.</summary>
    private const int MaxGroups = 24;

    private readonly List<int> _seen = [];
    private readonly List<SortingLayerSet> _sets = [];
    private readonly List<SortingLayerSet> _casterSets = [];
    private readonly List<GpuLight2D> _lights = [];
    private readonly List<Vector4> _points = [];
    private readonly List<ShadowEdge2D> _edges = [];
    private readonly Dictionary<(int, bool), int> _split = [];
    private readonly Dictionary<uint, int> _casterRows = [];
    private readonly List<ShadowEdge2D> _kept = [];
    private int[] _groups = [], _divided = [], _codes = [];
    private int _layers;
    private bool _warned;

    public ReadOnlySpan<GpuLight2D> Lights => CollectionsMarshal.AsSpan(_lights);
    /// <summary>The corners of the freeform lights, two to a vector.</summary>
    public ReadOnlySpan<Vector4> Points => CollectionsMarshal.AsSpan(_points);
    public ReadOnlySpan<ShadowEdge2D> Edges => CollectionsMarshal.AsSpan(_edges);
    /// <summary>Rows of the shadow map in use.</summary>
    public int Rows { get; private set; }
    /// <summary>What a sprite of each sorting layer carries: its group, plus 32 times the number of its shadow row, from 1, or nothing.</summary>
    public ReadOnlySpan<int> LayerCodes => _codes.AsSpan(0, _layers);

    public void Clear()
    {
        _lights.Clear();
        _points.Clear();
        _edges.Clear();
        Rows = 0;
        _layers = 0;
    }

    /// <param name="imageLayer">Where the image of a sprite light is among the light images, or -1.</param>
    public void Prepare(Camera camera, in Matrix4x4 viewProjection, Lights2DFrame frame, uint layerMask, Func<Texture, int> imageLayer)
    {
        Clear();
        _seen.Clear();
        for (var index = 0; index < frame.Lights.Count; index++)
        {
            var (light, settings, world, mask, layers, image) = frame.Lights[index];
            if ((mask & layerMask) == 0 || !InView(camera, viewProjection, world, settings, Reach(light, settings, world, image))) continue;
            if (_seen.Count == MaxLights)
            {
                Warn($"More than {MaxLights} 2D lights in view; the rest are left out.");
                break;
            }
            _seen.Add(index);
        }
        if (_seen.Count == 0) return;
        var shadowGroups = GroupLayers(frame, layerMask);

        foreach (var index in _seen)
        {
            var (light, settings, world, _, layers, image) = frame.Lights[index];
            var bits = 0;
            for (var layer = 0; layer < frame.LayerCount; layer++)
                if (layers.Contains(layer)) bits |= 1 << _groups[layer];
            if (bits == 0) continue;
            var packed = Pack(light, settings, world, image, imageLayer);
            packed.Outline.W = bits;
            if (settings is { CastShadows: true, ShadowStrength: > 0, Type: not Light2DType.Global } && shadowGroups > 0)
                AddShadows(frame, layerMask, ref packed, Reach(light, settings, world, image), layers, shadowGroups, settings.ShadowStrength);
            _lights.Add(packed);
        }
    }

    /// <summary>
    /// Numbers the groups of sorting layers that the same lights and shadows reach, and gives each layer its code. Returns
    /// how many different sets of casters the groups see, which is the number of rows a light needs.
    /// </summary>
    private int GroupLayers(Lights2DFrame frame, uint layerMask)
    {
        _sets.Clear();
        _casterSets.Clear();
        foreach (var caster in frame.Casters)
            if ((caster.LayerMask & layerMask) != 0 && _casterSets.Count < 32 && !_casterSets.Contains(caster.Layers)) _casterSets.Add(caster.Layers);
        _sets.AddRange(_casterSets);
        foreach (var index in _seen)
            if (!_sets.Contains(frame.Lights[index].Layers)) _sets.Add(frame.Lights[index].Layers);

        _layers = frame.LayerCount;
        if (_codes.Length < _layers) (_groups, _divided, _codes) = (new int[_layers], new int[_layers], new int[_layers]);
        Array.Clear(_groups);
        var count = 1;
        foreach (var set in _sets)
        {
            _split.Clear();
            var next = 0;
            for (var layer = 0; layer < _layers; layer++)
            {
                var key = (_groups[layer], set.Contains(layer));
                if (!_split.TryGetValue(key, out var group)) _split.Add(key, group = next++);
                _divided[layer] = group;
            }
            if (next > MaxGroups)
            {
                Warn($"The 2D lights and shadow casters tell more than {MaxGroups} groups of sorting layers apart; some layers share their light.");
                break;
            }
            (_groups, _divided, count) = (_divided, _groups, next);
        }

        _casterRows.Clear();
        for (var layer = 0; layer < _layers; layer++)
        {
            var casters = 0u;
            for (var set = 0; set < _casterSets.Count; set++)
                if (_casterSets[set].Contains(layer)) casters |= 1u << set;
            var row = 0;
            if (casters != 0 && !_casterRows.TryGetValue(casters, out row)) _casterRows.Add(casters, row = _casterRows.Count + 1);
            _codes[layer] = _groups[layer] + 32 * row;
        }
        return _casterRows.Count;
    }

    private void AddShadows(Lights2DFrame frame, uint layerMask, ref GpuLight2D light, float range, in SortingLayerSet lit, int shadowGroups, float strength)
    {
        if (Rows + shadowGroups > ShadowRows)
        {
            Warn($"The 2D lights in view need more than {ShadowRows} shadow rows; the rest shine without shadows.");
            return;
        }
        var position = new Vector2(light.PositionType.X, light.PositionType.Y);
        var (low, high) = (position - new Vector2(range), position + new Vector2(range));
        var (first, nearest) = (_edges.Count, float.PositiveInfinity);
        foreach (ref readonly var caster in CollectionsMarshal.AsSpan(frame.Casters))
        {
            if ((caster.LayerMask & layerMask) == 0) continue;
            bool? inside = null;
            foreach (var piece in caster.Pieces)
            {
                if (piece.Min.X > high.X || piece.Min.Y > high.Y || piece.Max.X < low.X || piece.Max.Y < low.Y) continue;
                // A light shines out of what it is in, and then onto the near side of the rest.
                var front = caster.SelfShadow || (inside ??= caster.Caster.Contains(position)) == true;
                var start = _edges.Count;
                foreach (ref readonly var edge in piece.Edges.AsSpan())
                {
                    var (a, b) = (edge.A - position, edge.B - position);
                    var turn = a.X * b.Y - a.Y * b.X;
                    // Seen from the solid's left the edge turns counterclockwise around the light: its far side.
                    if (turn > 0 == front || MathF.Abs(turn) < 1e-7f) continue;
                    var distance = SpriteOutline.DistanceToSegment(default, a, b);
                    if (distance >= range) continue;
                    nearest = MathF.Min(nearest, distance);
                    _edges.Add(new() { A = a, B = b, Range = range });
                }
                if (!front && caster.Caster.HasGaps) KeepFarthest(start);
                PlaceInRows(start, caster.Layers, lit);
            }
        }
        if (_edges.Count == first) return;
        light.Shadow = new(Rows, range, nearest, strength);
        Rows += shadowGroups;
    }

    /// <summary>
    /// Of the far sides of one sprite, added since <paramref name="start"/>, leaves only the last one in each direction, so an
    /// arm of the sprite does not shade the rest of it.
    /// </summary>
    private void KeepFarthest(int start)
    {
        var sides = CollectionsMarshal.AsSpan(_edges)[start..];
        if (sides.Length is < 2 or > 256) return;
        Span<float> turns = stackalloc float[sides.Length * 2];
        for (var index = 0; index < sides.Length; index++)
            (turns[index * 2], turns[index * 2 + 1]) = (MathF.Atan2(sides[index].A.Y, sides[index].A.X), MathF.Atan2(sides[index].B.Y, sides[index].B.X));
        turns.Sort();

        _kept.Clear();
        var range = sides[0].Range;
        var last = -1;
        for (var step = 0; step < turns.Length; step++)
        {
            var (from, to) = (turns[step], step + 1 < turns.Length ? turns[step + 1] : turns[0] + MathF.Tau);
            if (to - from < 1e-5f) continue;
            var (sin, cos) = MathF.SinCos((from + to) / 2);
            var (farthest, distance) = (-1, 0f);
            for (var index = 0; index < sides.Length; index++)
                if (Reach(sides[index], new(cos, sin)) is { } reach && reach > distance) (farthest, distance) = (index, reach);
            if (farthest >= 0)
            {
                var end = Cut(sides[farthest], to);
                if (farthest == last) _kept[^1] = _kept[^1] with { B = end };
                else _kept.Add(new() { A = Cut(sides[farthest], from), B = end, Range = range });
            }
            last = farthest;
        }
        _edges.RemoveRange(start, sides.Length);
        _edges.AddRange(_kept);

        // How far along a direction the side is, or null beside it.
        static float? Reach(in ShadowEdge2D side, Vector2 direction)
        {
            if (Cross(side.A, direction) < 0 || Cross(direction, side.B) < 0) return null;
            var along = side.B - side.A;
            var distance = Cross(side.A, along) / Cross(direction, along);
            return distance > 0 && float.IsFinite(distance) ? distance : null;
        }

        static Vector2 Cut(in ShadowEdge2D side, float angle)
        {
            var (sin, cos) = MathF.SinCos(angle);
            var direction = new Vector2(cos, sin);
            var along = side.B - side.A;
            var t = Cross(direction, side.A) / -Cross(direction, along);
            return side.A + along * (float.IsFinite(t) ? Math.Clamp(t, 0, 1) : 0);
        }

        static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    }

    /// <summary>Puts the edges added since <paramref name="start"/> in the row of every group of layers their shadow falls on.</summary>
    private void PlaceInRows(int start, in SortingLayerSet casts, in SortingLayerSet lit)
    {
        var count = _edges.Count - start;
        if (count == 0) return;
        var rows = 0ul;
        for (var layer = 0; layer < _layers; layer++)
            if (casts.Contains(layer) && lit.Contains(layer) && _codes[layer] >= 32) rows |= 1ul << _codes[layer] / 32 - 1;
        if (rows == 0)
        {
            _edges.RemoveRange(start, count);
            return;
        }
        for (var firstRow = true; rows != 0; firstRow = false)
        {
            var row = Rows + BitOperations.TrailingZeroCount(rows);
            rows &= rows - 1;
            if (!firstRow)
                for (var index = 0; index < count; index++) _edges.Add(_edges[start + index]);
            var placed = CollectionsMarshal.AsSpan(_edges)[(firstRow ? start : _edges.Count - count)..];
            foreach (ref var edge in placed) edge.Row = row;
        }
    }

    private GpuLight2D Pack(Light2D light, Light2DSettings settings, in Matrix4x4 world, Texture? image, Func<Texture, int> imageLayer)
    {
        var direction = new Vector2(world.M11, world.M12);
        direction = direction.LengthSquared() > 1e-12f ? Vector2.Normalize(direction) : Vector2.UnitX;
        var outer = Math.Clamp(settings.OuterAngle, 0, MathF.PI);
        var inner = Math.Clamp(settings.InnerAngle, 0, outer);
        var packed = new GpuLight2D
        {
            PositionType = new(world.M41, world.M42, MathF.Max(0, settings.Height), (float)settings.Type),
            ColorBlend = new(settings.Color * settings.Intensity, (float)settings.Blend),
            Reach = new(MathF.Max(1e-4f, settings.Radius), Math.Clamp(settings.InnerRadius, 0, settings.Radius), Math.Clamp(settings.Falloff, 0.1f, 16), MathF.Max(0, settings.ShadowSoftness)),
            // The inner cosine stays above the outer one, which the shader divides by.
            Cone = new(direction, MathF.Cos(outer), MathF.Max(MathF.Cos(inner), MathF.Cos(outer) + 1e-4f)),
            Shadow = new(-1, 1, 0, 0),
            Outline = new(0, 0, -1, 0),
        };
        if (settings.Type == Light2DType.Freeform)
        {
            var count = Math.Min(settings.Points.Length, Light2DSettings.MaxPoints);
            if (_points.Count + count > MaxPoints) count = 0;
            (packed.Outline.X, packed.Outline.Y) = (_points.Count, count);
            // Each edge with its ends, so the shader reads one vector per edge.
            for (var index = 0; index < count; index++)
            {
                var (a, b) = (Vector2.Transform(settings.Points[index], world), Vector2.Transform(settings.Points[(index + 1) % count], world));
                _points.Add(new(a, b.X, b.Y));
            }
        }
        if (image is not null)
        {
            var (min, size, uv) = light.Frame(image);
            packed.Outline.Z = imageLayer(image);
            if (Matrix3x2.Invert(new(world.M11, world.M12, world.M21, world.M22, 0, 0), out var toLocal))
            {
                packed.CookieU = new(toLocal.M11 / size.X, toLocal.M21 / size.X, -min.X / size.X, 0);
                packed.CookieV = new(-toLocal.M12 / size.Y, -toLocal.M22 / size.Y, 1 + min.Y / size.Y, 0);
            }
            else packed.CookieU = new(0, 0, -1, 0);
            packed.CookieRect = uv;
        }
        return packed;
    }

    /// <summary>The distance from the node beyond which the light is nowhere.</summary>
    private static float Reach(Light2D light, Light2DSettings settings, in Matrix4x4 world, Texture? image)
    {
        var origin = new Vector2(world.M41, world.M42);
        var reach = 0f;
        switch (settings.Type)
        {
            case Light2DType.Global: return float.PositiveInfinity;
            case Light2DType.Freeform:
                foreach (var point in settings.Points) reach = MathF.Max(reach, Vector2.Distance(origin, Vector2.Transform(point, world)));
                return reach + MathF.Max(1e-4f, settings.Radius);
            case Light2DType.Sprite when image is not null:
                var (min, size, _) = light.Frame(image);
                for (var corner = 0; corner < 4; corner++)
                    reach = MathF.Max(reach, Vector2.Distance(origin, Vector2.Transform(min + size * new Vector2(corner & 1, corner >> 1), world)));
                return MathF.Max(1e-4f, reach);
            default: return MathF.Max(1e-4f, settings.Radius);
        }
    }

    /// <summary>
    /// Whether an orthographic view along Z can see any of the light, wherever along Z the light and the sprites are. Another
    /// view keeps every light.
    /// </summary>
    private static bool InView(Camera camera, in Matrix4x4 viewProjection, in Matrix4x4 world, Light2DSettings settings, float reach)
    {
        if (settings.Type == Light2DType.Global || camera.Projection != ProjectionMode.Orthographic || MathF.Abs(camera.Forward.Z) < 0.9999f) return true;
        var clip = Vector4.Transform(new Vector4(world.M41, world.M42, 0, 1), viewProjection);
        var scale = new Vector2(new Vector2(viewProjection.M11, viewProjection.M21).Length(), new Vector2(viewProjection.M12, viewProjection.M22).Length());
        return MathF.Abs(clip.X) <= 1 + reach * scale.X && MathF.Abs(clip.Y) <= 1 + reach * scale.Y;
    }

    private void Warn(string message)
    {
        if (_warned) return;
        _warned = true;
        Log.Warning(message);
    }
}
