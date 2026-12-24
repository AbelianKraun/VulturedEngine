using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vultured;

/// <summary>What the marks need of whoever runs the scene.</summary>
internal sealed class GroundMarkHost
{
    public Func<ITerrainGround?>? Terrain { get; init; }
    public SurfaceTypes? Surfaces { get; init; }
    /// <summary>The first thing below a point within a distance.</summary>
    public Func<Vector3, float, SurfaceHit?>? Probe { get; init; }
    /// <summary>Whether something above a point keeps the snow off it.</summary>
    public Func<Vector3, bool>? Covered { get; init; }
}

/// <summary>What the marks hold and what the last frame did, for overlays and tests.</summary>
/// <param name="Tiles">Tiles kept.</param>
/// <param name="Visible">Tiles in range of the camera.</param>
/// <param name="Written">Tiles the picture took over in the last frame.</param>
/// <param name="Samples">Samples pressed since the scene started.</param>
/// <param name="Milliseconds">Time the marks took on the CPU in the last frame: pressing, filling in and packing for the picture.</param>
public readonly record struct GroundMarkStats(int Tiles, int Visible, int Written, long Samples, float Milliseconds);

/// <summary>
/// The marks in the soft ground of a scene, <see cref="Scene.GroundMarks"/>: snow, mud and sand give way under characters,
/// wheels, bodies and what a script stamps, and fill in again with time and under falling snow. How soft the ground is comes
/// from <see cref="SurfaceType.Marks"/> of the terrain layers and of meshes with <see cref="MeshRendererSettings.GroundMarks"/>,
/// and from the snow of the weather. Of scenes loaded together the active one holds the marks of all.
/// </summary>
public sealed class SceneGroundMarks
{
    private const float LatticeStep = 0.25f;
    private const int RefreshesPerFrame = 12;
    // What a mark may fill in before the picture follows, in metres.
    private const float VisibleChange = 0.0005f;

    private readonly Scene _scene;
    private GroundMarkSettings _settings = new();
    private readonly Dictionary<(int X, int Z), GroundMarkTile> _tiles = [];
    private readonly List<GroundMarkTile> _order = [];
    private readonly List<GroundKind> _kinds = [];
    private int _next, _revision;
    private double _time;
    private long _samples;
    private long _ticks;
    private float _lastMilliseconds;
    private int _written;
    private Vector3 _camera;
    private GroundMarkMap? _map;
    private (LandscapeLayer[]? Layers, int Version, SurfaceMarks?[] Marks) _layers = (null, -1, []);

    internal SceneGroundMarks(Scene scene) => _scene = scene;

    internal GroundMarkHost? Host { get; set; }

    // The scene that holds the marks for all loaded ones.
    private SceneGroundMarks Lead => _scene.LoadedWith is [var active, ..] ? active.GroundMarks : this;

    /// <summary>How marks are made and drawn. Saved with the scene. A new <see cref="GroundMarkSettings.TexelSize"/> clears them.</summary>
    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public GroundMarkSettings Settings
    {
        get => _settings;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            if (value.TexelSize != _settings.TexelSize) Smooth();
            // Marks in the snow follow its new settings.
            if (_kinds.FindIndex(static kind => kind.Weather) is >= 0 and var snow) _kinds[snow] = new(value.Snow, true);
            _settings = value;
            if (_map is { } map && map.Tiles != MapTiles) _map = null;
        }
    }

    /// <summary>Turns the marks on or off without changing the rest of <see cref="Settings"/>. Marks stay while they are off.</summary>
    public bool Enabled
    {
        get => _settings.Enabled;
        set => _settings = _settings with { Enabled = value };
    }

    public GroundMarkStats Stats
    {
        get
        {
            var lead = Lead;
            var reach = lead.MapTiles / 2f;
            var (x, z) = (lead._camera.X / lead.TileWidth, lead._camera.Z / lead.TileWidth);
            var visible = lead._order.Count(tile => MathF.Abs(tile.X + 0.5f - x) <= reach && MathF.Abs(tile.Z + 0.5f - z) <= reach);
            return new(lead._order.Count, visible, lead._written, lead._samples, lead._lastMilliseconds);
        }
    }

    internal float TileWidth => _settings.TexelSize * GroundMarkTile.Size;
    private int MapTiles => (int)MathF.Ceiling(2 * _settings.Range / TileWidth) + 1;
    /// <summary>The settings that hold for all loaded scenes.</summary>
    internal GroundMarkSettings ActiveSettings => Lead._settings;
    internal bool Active => Lead._settings.Enabled;
    internal bool TakesCharacters => Lead._settings is { Enabled: true, Characters: true };
    /// <summary>More metres than any ground gives way: bodies higher up touch nothing soft.</summary>
    internal float DeepestSoftness => SurfaceMarks.MaxDepth + Lead._settings.Snow.Depth;
    internal bool HasMarks => _order.Count > 0;

    /// <summary>Presses a mark into the ground.</summary>
    /// <returns>False when marks are off or the ground there takes none.</returns>
    /// <exception cref="ArgumentException">The position or size of the stamp is not usable.</exception>
    public bool Stamp(GroundStamp stamp)
    {
        if (!(stamp.Size.X > 0) || !(stamp.Size.Y > 0) || !float.IsFinite(stamp.Size.X + stamp.Size.Y) || !float.IsFinite(stamp.Position.LengthSquared() + stamp.Angle))
            throw new ArgumentException("A ground stamp needs a finite position and a positive size.");
        if (stamp.Size.X > 64 || stamp.Size.Y > 64) throw new ArgumentException("A ground stamp is up to 64 m wide and long.");
        if (!(stamp.Pressure is >= 0 and <= 1)) throw new ArgumentException("The pressure of a ground stamp goes from 0 to 1.");
        if (stamp.Depth is { } depth && !(depth is >= 0 and <= 2 * SurfaceMarks.MaxDepth)) throw new ArgumentException("The depth of a ground stamp is out of range.");
        stamp.Marks?.Validate();
        return Press(new StampShape(new(stamp.Position.X, stamp.Position.Z), stamp.Size, stamp.Angle, stamp.Shape, stamp.Pressure),
            stamp.Position, stamp.Marks, probe: true, stamp.Depth);
    }

    /// <summary>Presses a track from one point to another, such as that of a wheel, a sledge or a dragged stick.</summary>
    /// <param name="width">In metres.</param>
    /// <param name="tread">Metres between the lugs of a tyre; 0 for a smooth track.</param>
    /// <param name="pressure">How deep it goes as a share of how soft the ground is, 0 to 1.</param>
    /// <returns>False when marks are off or the ground there takes none.</returns>
    public bool Track(Vector3 from, Vector3 to, float width, float tread = 0, float pressure = 1)
    {
        if (!(width is > 0 and <= 64) || !float.IsFinite(from.LengthSquared() + to.LengthSquared())) throw new ArgumentException("A track needs finite ends and a positive width.");
        if (!(tread >= 0) || !(pressure is >= 0 and <= 1)) throw new ArgumentException("The tread cannot be negative, and the pressure goes from 0 to 1.");
        if (Vector3.Distance(from, to) > 256) throw new ArgumentException("A track is up to 256 m long.");
        // In pieces, so that a long diagonal does not visit the whole square around it.
        var pieces = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(from, to) / 4));
        var pressed = false;
        for (var piece = 0; piece < pieces; piece++)
        {
            Vector3 a = Vector3.Lerp(from, to, piece / (float)pieces), b = Vector3.Lerp(from, to, (piece + 1f) / pieces);
            pressed |= Track(a, b, width, tread, Vector3.Distance(from, a), pressure, null, probe: true);
        }
        return pressed;
    }

    internal bool Track(Vector3 from, Vector3 to, float width, float tread, float travelled, float pressure, SurfaceMarks? marks, bool probe)
    {
        var shape = new TrackShape(new(from.X, from.Z), new(to.X, to.Z), width, tread, travelled, pressure, Lead._settings.TexelSize);
        // The middle can lie over a hole, or past an edge, with ground at one end.
        return Press(shape, (from + to) / 2, marks, probe) || Press(shape, from, marks, probe) || Press(shape, to, marks, probe);
    }

    /// <summary>Smooths the ground within <paramref name="radius"/> metres of a point.</summary>
    public void Clear(Vector3 center, float radius)
    {
        if (!(radius > 0) || !float.IsFinite(center.LengthSquared())) return;
        var point = new Vector2(center.X, center.Z);
        Clear(point - new Vector2(radius), point + new Vector2(radius), at => Vector2.DistanceSquared(at, point) <= radius * radius);
    }

    /// <summary>Smooths the ground where the terrain itself moved, which leaves no footprint behind.</summary>
    internal void ClearMoved(Heightfield field, HeightChange change)
    {
        var min = field.Origin + new Vector2(change.Rect.X, change.Rect.Y) * field.CellSize;
        Clear(min, min + new Vector2(change.Rect.Width - 1, change.Rect.Height - 1) * field.CellSize, at => MathF.Abs(change.Rise(field, at.X, at.Y)) > 0.02f);
    }

    private void Clear(Vector2 low, Vector2 high, Func<Vector2, bool> gone)
    {
        var lead = Lead;
        var texel = lead._settings.TexelSize;
        for (var index = lead._order.Count - 1; index >= 0; index--)
        {
            var tile = lead._order[index];
            var min = new Vector2(tile.X, tile.Z) * lead.TileWidth;
            if (min.X > high.X || min.Y > high.Y || min.X + lead.TileWidth < low.X || min.Y + lead.TileWidth < low.Y) continue;
            bool changed = false, left = false;
            for (var i = 0; i < GroundMarkTile.Samples; i++)
            {
                if (tile.Depth[i] == 0) continue;
                var at = min + new Vector2(i % GroundMarkTile.Size + 0.5f, i / GroundMarkTile.Size + 0.5f) * texel;
                if (!gone(at)) left = true;
                else
                {
                    tile.Depth[i] = 0;
                    changed = true;
                }
            }
            if (changed) tile.Revision = ++lead._revision;
            if (!left) lead.RemoveAt(index);
        }
    }

    /// <summary>Smooths the whole ground, also that of scenes loaded with this one.</summary>
    public void Clear() => Lead.Smooth();

    private void Smooth()
    {
        _tiles.Clear();
        _order.Clear();
        _kinds.Clear();
        _next = 0;
    }

    internal void Reset()
    {
        Smooth();
        _settings = new();
        (_time, _samples, _map) = (0, 0, null);
        _layers = (null, -1, []);
    }

    /// <summary>Metres the ground is pressed in at a point; negative on a raised rim and 0 where nothing marked it.</summary>
    public float DepthAt(Vector3 position) => Read(position)?.Depth ?? 0;

    /// <summary>The mark at a point, or null on untouched ground.</summary>
    public GroundMark? Read(Vector3 position)
    {
        var lead = Lead;
        float x = position.X / lead._settings.TexelSize, z = position.Z / lead._settings.TexelSize;
        if (!float.IsFinite(x + z)) return null;
        int column = (int)MathF.Floor(x), row = (int)MathF.Floor(z);
        if (!lead._tiles.TryGetValue((column >> 6, row >> 6), out var tile)) return null;
        lead.Fill(tile);
        var i = (row & 63) * GroundMarkTile.Size + (column & 63);
        return tile.Depth[i] == 0 ? null : new(tile.Depth[i], (float)(lead._time - tile.Time[i]), lead._kinds[tile.Kind[i]].Marks);
    }

    /// <summary>Metres the ground at a point gives way at most: the softness of its surface and the snow on it. 0 on hard ground.</summary>
    public float SoftnessAt(Vector3 position)
    {
        var lead = Lead;
        return lead.Ground(position, null, probe: true) is { } ground ? lead.Soft(new(position.X, position.Z), position.Y, ground, out _) : 0;
    }

    /// <summary>What takes the marks at a place.</summary>
    /// <param name="Terrain">Set where the layers of a terrain say how soft it is.</param>
    /// <param name="Marks">Else the softness of the surface, null for hard ground that snow can still cover.</param>
    /// <param name="SnowCover">How much snow of the weather lies on it.</param>
    private readonly record struct SoftGround(ITerrainGround? Terrain, SurfaceMarks? Marks, float SnowCover);

    private SoftGround? Ground(Vector3 position, SurfaceMarks? marks, bool probe)
    {
        if (marks is not null) return new(null, marks, 0);
        if (probe && Host?.Probe?.Invoke(position + Vector3.UnitY * 0.5f, 1.5f) is { } hit) return Ground(hit);
        return OnTerrain(position) is { } terrain ? new(terrain, null, SnowAt(position)) : null;
    }

    // A body without a node may be the terrain's or something a script made.
    private ITerrainGround? OnTerrain(Vector3 point) => Host?.Terrain?.Invoke() is { } terrain && terrain.Heightfield.HasGround(point.X, point.Z)
        && MathF.Abs(terrain.Heightfield.GetHeight(point.X, point.Z) - point.Y) < 0.5f ? terrain : null;

    /// <summary>The ground of a hit another system made, or null where it takes no marks.</summary>
    private SoftGround? Ground(in SurfaceHit hit)
    {
        if (hit.Moves || hit.Is2D) return null;
        // The browser names the root for the terrain.
        if (hit.Node is { } node && node != _scene.Root)
            return node.Components?.MeshRenderer?.GroundMarks == true ? new(null, hit.Surface?.Marks, SnowAt(hit.Point)) : null;
        return OnTerrain(hit.Point) is { } terrain ? new(terrain, null, SnowAt(hit.Point)) : null;
    }

    private float SnowAt(Vector3 position) => _scene.Weather?.At(position).SnowCover is > 0.005f and var cover && Host?.Covered?.Invoke(position) != true ? cover : 0;

    /// <summary>How soft each layer of the terrain is, null for hard ones.</summary>
    internal ReadOnlySpan<SurfaceMarks?> LayerMarks
    {
        get
        {
            var layers = _scene.Landscape?.Layers;
            var types = Host?.Surfaces;
            if (types is null || layers is null) return [];
            if (!ReferenceEquals(layers, _layers.Layers) || types.Version != _layers.Version)
                _layers = (layers, types.Version, [.. layers.Select(layer => types.Get(layer.Surface)?.Marks)]);
            return _layers.Marks;
        }
    }

    private float DeepestLayer
    {
        get
        {
            var deepest = 0f;
            foreach (var marks in LayerMarks) deepest = MathF.Max(deepest, marks?.Depth ?? 0);
            return deepest;
        }
    }

    private float Soft(Vector2 point, float height, in SoftGround ground, out byte kind)
    {
        float soft = 0, most = 0;
        GroundKind strongest = default;
        var up = 1f;
        if (ground.Terrain is { } terrain)
        {
            var marks = LayerMarks;
            if (marks.Length > 0)
            {
                var weights = terrain.Splat.Sample(point.X, point.Y);
                for (var layer = 0; layer < marks.Length && layer < SplatMap.MaxLayers; layer++)
                {
                    if (marks[layer] is not { } own || weights[layer] * own.Depth is not (> 0 and var depth)) continue;
                    soft += depth;
                    if (depth > most) (most, strongest) = (depth, new(own, false));
                }
            }
            if (ground.SnowCover > 0) up = terrain.Heightfield.GetNormal(point.X, point.Y).Y;
        }
        else if (ground.Marks is { } own) (soft, most, strongest) = (own.Depth, own.Depth, new(own, false));
        if (ground.SnowCover > 0)
        {
            // The same slopes that hold snow in the picture, see groundSnow in ground_marks.glsl.
            var t = Math.Clamp((up - 0.48f) / 0.39f, 0, 1);
            var snow = _settings.Snow.Depth * ground.SnowCover * t * t * (3 - 2 * t);
            soft += snow;
            if (snow > most) strongest = new(_settings.Snow, true);
        }
        kind = strongest.Marks is null ? (byte)0 : KindOf(strongest);
        return soft;
    }

    private byte KindOf(GroundKind kind)
    {
        for (var index = 0; index < _kinds.Count; index++)
            if (_kinds[index].Weather == kind.Weather && (ReferenceEquals(_kinds[index].Marks, kind.Marks) || _kinds[index].Marks == kind.Marks)) return (byte)index;
        if (_kinds.Count == byte.MaxValue + 1) return 0;
        _kinds.Add(kind);
        return (byte)(_kinds.Count - 1);
    }

    /// <summary>Presses a shape into the ground another system found.</summary>
    internal bool Press<TShape>(in TShape shape, in SurfaceHit hit, float? depth = null) where TShape : struct, IGroundShape
    {
        var lead = Lead;
        return lead._settings.Enabled && lead.Ground(hit) is { } ground && lead.Press(shape, hit.Point, ground, depth);
    }

    private bool Press<TShape>(in TShape shape, Vector3 position, SurfaceMarks? marks, bool probe, float? depth = null) where TShape : struct, IGroundShape
    {
        var lead = Lead;
        return lead._settings.Enabled && lead.Ground(position, marks, probe) is { } ground && lead.Press(shape, position, ground, depth);
    }

    [SkipLocalsInit]
    private bool Press<TShape>(in TShape shape, Vector3 position, SoftGround ground, float? depth) where TShape : struct, IGroundShape
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var texel = _settings.TexelSize;
        var (min, max) = shape.Bounds;
        var middle = (min + max) / 2;
        var centre = Soft(middle, position.Y, ground, out var centreKind);
        // Rims reach out as far as the ground is deep.
        var rimWidth = MathF.Min(0.05f + 0.6f * MathF.Max(centre, _settings.Snow.Depth * ground.SnowCover), MathF.Max(0.06f, 0.6f * MathF.Min(max.X - min.X, max.Y - min.Y)));
        min -= new Vector2(rimWidth);
        max += new Vector2(rimWidth);

        // The softness changes slowly: sampled on a coarse lattice and blended in between.
        int left = (int)MathF.Floor(min.X / LatticeStep), top = (int)MathF.Floor(min.Y / LatticeStep);
        int columns = (int)MathF.Floor(max.X / LatticeStep) - left + 2, rows = (int)MathF.Floor(max.Y / LatticeStep) - top + 2;
        var count = columns * rows;
        Span<float> softs = count <= 256 ? stackalloc float[256] : new float[count];
        Span<byte> kinds = count <= 256 ? stackalloc byte[256] : new byte[count];
        var deepest = 0f;
        for (var row = 0; row < rows; row++)
        for (var column = 0; column < columns; column++)
        {
            var i = row * columns + column;
            if (ground.Terrain is null) (softs[i], kinds[i]) = (centre, centreKind);
            else softs[i] = Soft(new Vector2(left + column, top + row) * LatticeStep, position.Y, ground, out kinds[i]);
            deepest = MathF.Max(deepest, softs[i]);
        }
        if (deepest < 0.001f)
        {
            _ticks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
            return false;
        }

        int firstX = (int)MathF.Floor(min.X / texel), firstZ = (int)MathF.Floor(min.Y / texel), lastX = (int)MathF.Floor(max.X / texel), lastZ = (int)MathF.Floor(max.Y / texel);
        var any = false;
        // The marks stop at the edge of a hole.
        var holes = ground.Terrain is { Heightfield: { Holes.Count: > 0 } field } ? field : null;
        for (var tileZ = firstZ >> 6; tileZ <= lastZ >> 6; tileZ++)
        for (var tileX = firstX >> 6; tileX <= lastX >> 6; tileX++)
        {
            if (_tiles.TryGetValue((tileX, tileZ), out var tile)) Fill(tile);
            var changed = false;
            int originX = tileX * GroundMarkTile.Size, originZ = tileZ * GroundMarkTile.Size;
            for (var z = Math.Max(firstZ, originZ); z <= Math.Min(lastZ, originZ + 63); z++)
            for (var x = Math.Max(firstX, originX); x <= Math.Min(lastX, originX + 63); x++)
            {
                var point = new Vector2(x + 0.5f, z + 0.5f) * texel;
                if (holes?.HasGround(point.X, point.Y) == false) continue;
                Vector2 cell = point / LatticeStep - new Vector2(left, top);
                int column = Math.Clamp((int)cell.X, 0, columns - 2), row = Math.Clamp((int)cell.Y, 0, rows - 2);
                float u = cell.X - column, v = cell.Y - row;
                var at = row * columns + column;
                var soft = float.Lerp(float.Lerp(softs[at], softs[at + 1], u), float.Lerp(softs[at + columns], softs[at + columns + 1], u), v);
                if (soft < 0.001f) continue;
                var kind = kinds[at + (u >= 0.5f ? 1 : 0) + (v >= 0.5f ? columns : 0)];
                var share = shape.Press(point, soft, out var edge);
                var pressed = share * MathF.Min(soft, depth ?? soft);
                var i = (z - originZ) * GroundMarkTile.Size + x - originX;
                if (pressed > 0.0005f)
                {
                    tile ??= Add(tileX, tileZ);
                    if (pressed < tile.Depth[i] * 0.9f) continue;
                    tile.Depth[i] = MathF.Max(tile.Depth[i], pressed);
                }
                else if (edge > 0 && edge < rimWidth && _kinds[kind].Marks.Rim > 0)
                {
                    // Up quickly beside the mark, then out to nothing.
                    var t = edge / rimWidth;
                    var rim = MathF.Min(soft, depth ?? soft) * _kinds[kind].Marks.Rim * 6.75f * t * (1 - t) * (1 - t);
                    if (rim < 0.0005f) continue;
                    tile ??= Add(tileX, tileZ);
                    if (tile.Depth[i] > 0 || -tile.Depth[i] >= rim) continue;
                    tile.Depth[i] = -rim;
                }
                else continue;
                tile.Time[i] = (float)_time;
                tile.Kind[i] = kind;
                changed = true;
                _samples++;
            }
            if (!changed) continue;
            tile!.Height = position.Y;
            tile.Revision = ++_revision;
            any = true;
        }
        if (_order.Count > _settings.MaxTiles) Evict();
        _ticks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
        return any;
    }

    private GroundMarkTile Add(int x, int z)
    {
        var tile = new GroundMarkTile(x, z) { Filled = _time, Revision = ++_revision };
        _tiles.Add((x, z), tile);
        _order.Add(tile);
        return tile;
    }

    private void RemoveAt(int index)
    {
        var tile = _order[index];
        _tiles.Remove((tile.X, tile.Z));
        _order[index] = _order[^1];
        _order.RemoveAt(_order.Count - 1);
    }

    private void Evict()
    {
        while (_order.Count > _settings.MaxTiles)
        {
            var farthest = 0;
            var distance = -1f;
            for (var index = 0; index < _order.Count; index++)
            {
                float dx = (_order[index].X + 0.5f) * TileWidth - _camera.X, dz = (_order[index].Z + 0.5f) * TileWidth - _camera.Z;
                if (dx * dx + dz * dz > distance) (farthest, distance) = (index, dx * dx + dz * dz);
            }
            RemoveAt(farthest);
        }
    }

    /// <summary>Lets time pass over a tile since it was last looked at.</summary>
    /// <returns>Whether any mark is left.</returns>
    private bool Fill(GroundMarkTile tile, bool force = true)
    {
        var elapsed = (float)(_time - tile.Filled);
        if (elapsed <= 0) return true;
        var weather = _scene.Weather?.At(new((tile.X + 0.5f) * TileWidth, tile.Height, (tile.Z + 0.5f) * TileWidth));
        var snowing = (weather?.Snow ?? 0) * _settings.SnowfallFill;
        Span<float> rates = stackalloc float[256], deepest = stackalloc float[256];
        var fastest = 0f;
        // Marks in snow go with the snow when it melts.
        var melted = weather is not { } now ? float.PositiveInfinity : now.SnowCover <= 0.005f ? 0 : _settings.Snow.Depth * now.SnowCover + DeepestLayer;
        for (var kind = 0; kind < _kinds.Count; kind++)
        {
            rates[kind] = (_kinds[kind].Marks.Fill + snowing) * _settings.FillSpeed * elapsed / 60;
            deepest[kind] = _kinds[kind].Weather ? melted : float.PositiveInfinity;
            fastest = MathF.Max(fastest, rates[kind]);
        }
        if (!force && fastest < VisibleChange && elapsed < 2) return true;
        tile.Filled = _time;
        bool changed = false, left = false;
        for (var i = 0; i < GroundMarkTile.Samples; i++)
        {
            var depth = tile.Depth[i];
            if (depth == 0) continue;
            var kind = tile.Kind[i];
            var filled = depth > 0 ? MathF.Min(MathF.Max(depth - rates[kind], 0), deepest[kind]) : MathF.Min(depth + rates[kind] * 0.3f, 0);
            if (filled < 0 && deepest[kind] <= 0) filled = 0;
            if (filled != depth)
            {
                tile.Depth[i] = filled;
                changed = true;
            }
            left |= filled != 0;
        }
        if (changed) tile.Revision = ++_revision;
        return left;
    }

    /// <summary>Moves the clock of the marks on. The host calls it once a frame on the active scene.</summary>
    internal void Advance(float seconds)
    {
        _lastMilliseconds = (float)(_ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        _ticks = 0;
        if (!_settings.Enabled || !(seconds > 0)) return;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        _time += seconds;
        for (var count = Math.Min(RefreshesPerFrame, _order.Count); count > 0 && _order.Count > 0; count--)
        {
            _next = (_next + 1) % _order.Count;
            if (!Fill(_order[_next], force: false)) RemoveAt(_next);
        }
        _ticks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
    }

    /// <summary>The map around a camera, with the tiles the picture has to take over. Null while there are no marks to draw.</summary>
    internal GroundMarkMap? Follow(Vector3 camera)
    {
        _camera = camera;
        if (!_settings.Enabled) return null;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        _map ??= new(MapTiles);
        _map.Follow(camera.X / TileWidth, camera.Z / TileWidth, (x, z) => _tiles.GetValueOrDefault((x, z)));
        _written = _map.Pending.Count;
        _ticks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
        return _map;
    }

    /// <summary>What the shaders read besides the map.</summary>
    /// <param name="followed">Whether the terrain's triangles follow the marks, instead of only its shading.</param>
    internal GroundMarkUniforms Uniforms(Vector3 camera, bool followed)
    {
        var uniforms = new GroundMarkUniforms
        {
            Marks = new(1 / (_map!.Tiles * TileWidth), _settings.TexelSize, _settings.Range, followed ? 1 : 2),
            Snow = new(_settings.Snow.Depth, camera.X, camera.Z, 0),
        };
        var marks = LayerMarks;
        for (var layer = 0; layer < marks.Length && layer < SplatMap.MaxLayers; layer++)
        {
            if (marks[layer] is not { Depth: > 0 and var depth }) continue;
            uniforms.Layers[layer / 4][layer % 4] = depth;
            uniforms.Snow.W = 1;
        }
        return uniforms;
    }

    /// <summary>Packs one of the pending tiles of the map, see <see cref="GroundMarkMap.Write"/>.</summary>
    internal void Write(GroundMarkMap map, int pending, Span<Half> chain)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var (_, x, z, _) = map.Pending[pending];
        map.Write(pending, _tiles.GetValueOrDefault((x, z)), _kinds, chain);
        _ticks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
    }

    /// <summary>All marks as bytes, for a game that saves them itself; <see cref="Load"/> brings them back.</summary>
    public byte[] Save()
    {
        var lead = Lead;
        for (var index = lead._order.Count - 1; index >= 0; index--)
            if (!lead.Fill(lead._order[index])) lead.RemoveAt(index);
        return GroundMarkFile.Write(lead._settings.TexelSize, lead._time, lead._kinds, lead._order);
    }

    /// <summary>What a save game holds of this scene: null for smooth ground, and for a scene whose marks the active one holds.</summary>
    internal byte[]? Capture() => ReferenceEquals(Lead, this) && _settings is { Enabled: true, Save: true } && HasMarks ? Save() : null;

    internal void Restore(GroundMarkFile.Contents? saved)
    {
        if (!ReferenceEquals(Lead, this) || !_settings.Save) return;
        if (saved is null) Smooth();
        else Take(saved);
    }

    /// <summary>Replaces all marks with those <see cref="Save"/> wrote.</summary>
    /// <returns>False when they were made with another <see cref="GroundMarkSettings.TexelSize"/>, which leaves the ground smooth.</returns>
    /// <exception cref="InvalidDataException">The bytes are not ground marks.</exception>
    public bool Load(ReadOnlySpan<byte> data)
    {
        ArgumentOutOfRangeException.ThrowIfZero(data.Length);
        return Lead.Take(GroundMarkFile.Read(data));
    }

    private bool Take(GroundMarkFile.Contents saved)
    {
        Smooth();
        if (saved.Texel != _settings.TexelSize) return false;
        _kinds.AddRange(saved.Kinds);
        // This scene can have other snow settings than the save.
        if (_kinds.FindIndex(static kind => kind.Weather) is >= 0 and var snow) _kinds[snow] = new(_settings.Snow, true);
        foreach (var tile in saved.Tiles)
        {
            if (!_tiles.TryAdd((tile.X, tile.Z), tile)) continue;
            // The file counts from the moment of the save.
            foreach (ref var time in tile.Time.AsSpan()) time += (float)_time;
            (tile.Filled, tile.Revision) = (_time, ++_revision);
            _order.Add(tile);
        }
        Evict();
        return true;
    }
}
