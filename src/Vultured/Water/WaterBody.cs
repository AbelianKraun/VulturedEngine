using System.Numerics;

namespace Vultured;

/// <summary>
/// The runtime half of the Water component, from <c>App.GetWater(node)</c>: heights, ripples and splashes. It exists
/// while the node has <see cref="NodeComponents.Water"/> settings and follows them and the node transform every frame.
/// </summary>
public sealed class WaterBody
{
    // Generated rectangles and circles get a vertex about every half metre, so ocean waves and ripples bend them.
    private const float VertexSpacing = 0.5f;
    private const int MaxSegments = 128;
    // Rain: drops per square metre per second at full intensity, and caps that keep a sea of puddles cheap.
    internal const float DropsPerSquareMetre = 6;
    internal const float MaxDropsPerSecond = 150;
    private const int MaxDropsPerFrame = 6;

    private readonly Node _node;
    private readonly Random _rain;
    private double _stepDebt;
    private double _rainDebt;
    private OceanSpectrum.Mode[]? _buoyancyModes;
    private Vector2 _buoyancyWind;
    private SurfaceKey? _key;
    private WaterSettings? _checked;
    private bool _invalid;
    private MeshHeights? _heights;
    private (Vector3 Center, Vector2 Slope, Vector4 Axes)? _plane;
    private float _shorterSide;
    private Vector3 _planeNormal = Vector3.UnitY;
    private Matrix4x4 _inversePlacement = Matrix4x4.Identity;
#if !VULTURED_BROWSER
    private (string? Key, Texture? Texture) _flow, _normal;
#endif

    internal WaterBody(Node node)
    {
        _node = node;
        _rain = new Random(StableSeed(node.Name));
        Current = node.Components?.Water ?? new();
        Ripples = new RippleGrid(Vector2.Zero, 1);
    }

    /// <summary>Gerstner wave table shared by every <see cref="WaterPreset.Gerstner"/> ocean: xy = k, z = amplitude, w = phase.</summary>
    internal static readonly Vector4[] GerstnerWaves = OceanWaves.Create();

    public Node Node => _node;

    /// <summary>The component's settings on the node. Assigning replaces them, as editing the component does.</summary>
    public WaterSettings Settings
    {
        get => _node.Components?.Water ?? Current;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            _node.Components = (_node.Components ?? new()) with { Water = value };
        }
    }

    /// <summary>The water level: the node's world Y. Setting it moves the node, so a puddle fills or a pool drains.</summary>
    public float Level
    {
        get => _node.WorldMatrix.Translation.Y;
        set
        {
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            var target = _node.WorldMatrix.Translation with { Y = value };
            if (Matrix4x4.Invert(_node.Parent?.WorldMatrix ?? Matrix4x4.Identity, out var inverse))
                _node.Transform.Position = Vector3.Transform(target, inverse);
        }
    }

    /// <summary>A caller-owned flow texture that overrides <see cref="WaterSettings.FlowMap"/> while set.</summary>
    public Texture? FlowMap { get; set; }

    /// <summary>A caller-owned normal map that overrides <see cref="WaterSettings.NormalMap"/> while set.</summary>
    public Texture? NormalMap { get; set; }

    /// <summary>Optional emitter configured for droplets, registered with the scene. Splashes at least <see cref="SplashThreshold"/> strong burst it.</summary>
    public ParticleEmitter? SplashEmitter { get; set; }

    /// <summary>Minimum absolute splash strength that bursts <see cref="SplashEmitter"/>, in metres per second.</summary>
    public float SplashThreshold { get; set; } = 1;

    /// <summary>
    /// Optional script current: the water's velocity in m/s at a world position, in place of
    /// <see cref="WaterSettings.CurrentSpeed"/>. Use it for rivers that bend, whirlpools and tides.
    /// </summary>
    public Func<Vector3, Vector3>? CurrentField { get; set; }

    /// <summary>The velocity in m/s with which the water carries bodies at a world position.</summary>
    public Vector3 CurrentAt(Vector3 position)
    {
        if (CurrentField is { } field) return field(position);
        var settings = Settings;
        if (settings.CurrentSpeed == 0) return Vector3.Zero;
        if (settings.FlowsAlong)
            return Refresh() && (_heights ??= new(Surface!)).Along(new(position.X, position.Z)) is { } along
                ? new Vector3(along.X, 0, along.Y) * settings.CurrentSpeed : Vector3.Zero;
        var (sin, cos) = MathF.SinCos(float.DegreesToRadians(settings.CurrentDirectionDegrees));
        var direction = Vector3.TransformNormal(new(cos, 0, sin), _node.WorldMatrix) with { Y = 0 };
        return direction.LengthSquared() > 1e-12f ? Vector3.Normalize(direction) * settings.CurrentSpeed : Vector3.Zero;
    }

    internal WaterSettings Current { get; private set; }
#if !VULTURED_BROWSER
    internal Renderer? Owner { get; set; }
    /// <summary>The flow and normal textures the renderer binds: the script overrides or the resolved setting keys.</summary>
    internal Texture? FlowTexture => FlowMap ?? _flow.Texture;
    internal Texture? NormalTexture => NormalMap ?? _normal.Texture;
#endif
    /// <summary>The surface in world space with the level taken out, or null for an infinite ocean.</summary>
    internal MeshData? Surface { get; private set; }
    /// <summary>Changes whenever <see cref="Surface"/> or the ripple area does, so the renderer rebuilds its copy.</summary>
    internal int SurfaceVersion { get; private set; }
    internal float Elevation { get; private set; }
    internal float Area { get; private set; }
    internal RippleGrid Ripples { get; private set; }
    internal List<WaterImpulse> PendingImpulses { get; } = [];
    internal bool HasRipples { get; set; }
    internal double Seconds { get; private set; }
    internal bool HasOceanWaves => Current.Waves == WaterWaves.Ocean;
    /// <summary>The scene's wind, for <see cref="WaterSettings.FollowWind"/>.</summary>
    internal SceneWind? Wind { get; set; }

    /// <summary>What blows on the realistic ocean: the speed in m/s and the direction in degrees from +X towards +Z.</summary>
    internal Vector2 OceanWind
    {
        get
        {
            var settings = Settings;
            if (!settings.FollowWind || Wind is null)
                return new(Math.Clamp(settings.WindSpeed, 0, 35), Normalized(settings.WindDirectionDegrees));
            // In steps, because each new wind means a new set of waves.
            var wind = Wind.Mean;
            var speed = MathF.Round(wind.Length() * 2) / 2;
            var degrees = MathF.Round(float.RadiansToDegrees(MathF.Atan2(wind.Z, wind.X)) / 5) * 5;
            return new(MathF.Min(speed, 35), Normalized(degrees));
        }
    }

    /// <summary>
    /// Brings the surface up to date with the node's settings and transform. False when the settings or the transform
    /// cannot make a surface, which the renderer then skips.
    /// </summary>
    internal bool Refresh()
    {
        if (_node.Components?.Water is not { } settings) return !_invalid && _key is not null;
        if (!ReferenceEquals(settings, _checked))
        {
            _checked = settings;
            try
            {
                settings.Validate();
                _invalid = false;
            }
            catch (ArgumentException error)
            {
                _invalid = true;
                Log.Write(LogLevel.Warning, $"Water on '{_node.Name}': {error.Message}", new(LogTopic.Game, _node));
            }
        }
        if (_invalid) return false;
        Current = settings;

        var world = _node.WorldMatrix;
        Elevation = world.M42;
        var placement = world with { M42 = 0 };
        var mesh = settings.Shape == WaterShape.Mesh ? ShapeMesh() : default;
        var key = new SurfaceKey(settings.Shape, settings.Size, placement, mesh.Identity, mesh.Vertices, mesh.Topology);
        if (key == _key) return true;
        if (settings.Shape != WaterShape.Infinite && !Matrix4x4.Invert(placement, out _inversePlacement))
        {
            if (_key is not null) Log.Write(LogLevel.Warning, $"Water on '{_node.Name}' needs a transform with nonzero scale.", new(LogTopic.Game, _node));
            _key = null;
            return false;
        }
        _key = key;

        _shorterSide = settings.Shape == WaterShape.Infinite ? 0 : ShorterSide(settings, placement, mesh.Box);
        Surface = settings.Shape switch
        {
            WaterShape.Infinite => null,
            WaterShape.Rectangle => Placed(Rectangle(settings.Size, placement), placement),
            WaterShape.Circle => Placed(Ellipse(settings.Size, placement), placement),
            _ => Placed(mesh.Source ?? MeshData.Plane(), placement),
        };
        _planeNormal = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, Matrix4x4.Transpose(_inversePlacement)));
        var (center, extent) = RippleArea(settings, placement);
        if (Ripples.Origin != center - new Vector2(extent * 0.5f) || MathF.Abs(Ripples.Spacing * (RippleGrid.Size - 1) - extent) > 1e-4f * extent)
        {
            Ripples = new RippleGrid(center, extent);
            PendingImpulses.Clear();
            HasRipples = false;
        }
        Area = Surface is null ? extent * extent : SurfaceArea(Surface);
        SurfaceVersion++;
        _heights = null;
        _plane = null;
        return true;
    }

    /// <summary>The node's mesh that shapes <see cref="WaterShape.Mesh"/> water, with what changes when it is edited.</summary>
    private (object? Identity, MeshData? Source, long Vertices, long Topology, Aabb? Box) ShapeMesh()
    {
        var mesh = _node.MeshRenderer?.Mesh;
        return (mesh, mesh?.Source, mesh?.VertexVersion ?? 0, mesh?.TopologyVersion ?? 0, mesh?.LocalBox);
    }

#if !VULTURED_BROWSER
    /// <summary>Loads the flow and normal maps the settings name, once per key; a key that fails to load draws without it.</summary>
    internal void ResolveTextures(Func<string, Texture?> resolve)
    {
        _flow = Resolve(_flow, Current.FlowMap);
        _normal = Resolve(_normal, Current.NormalMap);

        (string?, Texture?) Resolve((string? Key, Texture? Texture) loaded, string? key)
        {
            if (key == loaded.Key) return loaded;
            if (key is null) return (null, null);
            try
            {
                return (key, resolve(key));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {
                Log.Write(LogLevel.Warning, $"Water on '{_node.Name}': cannot load '{key}': {error.Message}", new(LogTopic.Game, _node));
                return (key, null);
            }
        }
    }

#endif

    /// <summary>
    /// The decal that soaks the ground under and around flowing or still water with <see cref="WaterSettings.WetShore"/>:
    /// a box on the outline, a third wider, from half a metre below the level to <c>WetShore</c> above it. Null for none.
    /// </summary>
    internal (Matrix4x4 Transform, DecalSettings Settings)? WetShoreDecal()
    {
        if (!Refresh() || Current is not { WetShore: > 0 } settings || HasOceanWaves || settings.Shape == WaterShape.Infinite)
            return null;
        var world = _node.WorldMatrix;
        var (center, size) = settings.Shape == WaterShape.Mesh
            ? ShapeMesh().Box is { } box && box.Max.X >= box.Min.X
                ? ((box.Min + box.Max) * 0.5f, new Vector2(box.Max.X - box.Min.X, box.Max.Z - box.Min.Z))
                : (Vector3.Zero, Vector2.Zero)
            : (Vector3.Zero, settings.Size);
        var across = Vector3.TransformNormal(Vector3.UnitX, world) with { Y = 0 };
        var along = Vector3.TransformNormal(Vector3.UnitZ, world) with { Y = 0 };
        if (size.X <= 0 || size.Y <= 0 || across.LengthSquared() < 1e-12f || along.LengthSquared() < 1e-12f) return null;
        const float Margin = 1.35f;
        across *= size.X * Margin;
        along *= -size.Y * Margin;
        // The box reaches SoakedBelow under the level, where the bed is wet too, and WetShore above it.
        var height = settings.WetShore + SoakedBelow;
        var middle = Vector3.Transform(center, world) with { Y = Elevation + 0.5f * (settings.WetShore - SoakedBelow) };
        var placement = new Matrix4x4(across.X, 0, across.Z, 0, along.X, 0, along.Z, 0, 0, 1, 0, 0, middle.X, middle.Y, middle.Z, 1);
        return (placement, WetShoreLook with
        {
            Size = new Vector3(1, 1, height),
            AlbedoWeight = (Elevation - middle.Y) / height,
            Mask = settings.Shape == WaterShape.Rectangle ? DecalMask.WetRectangle : DecalMask.WetEllipse,
        });
    }

    private const float SoakedBelow = 0.5f;

    // Soaked ground: albedo about halved, roughness close to a film of water, applied after painted decals.
    private static readonly DecalSettings WetShoreLook = new()
    {
        Tint = new Vector4(0.5f, 0.5f, 0.5f, 1), Roughness = 0.08f, SortOrder = int.MaxValue,
        AngleStart = 35, AngleEnd = 80, FadeStart = 70, FadeEnd = 100,
    };

    /// <summary>True when the world XZ point lies over this water's surface. Infinite water contains every point.</summary>
    public bool Contains(float x, float z) => float.IsFinite(x) && float.IsFinite(z) && Refresh() && Inside(new Vector2(x, z));

    /// <summary>The latest simulated world Y of the surface at the XZ point, or NaN where there is no water.</summary>
    public float GetHeight(float x, float z)
    {
        if (!float.IsFinite(x) || !float.IsFinite(z) || !Refresh()) return float.NaN;
        var position = new Vector2(x, z);
        var surface = SurfaceHeight(position);
        if (float.IsNaN(surface)) return float.NaN;
        var waves = HasOceanWaves ? OceanHeight(position) : 0;
        return Elevation + surface + waves + Ripples.Height(position);
    }

    /// <summary>
    /// How far <paramref name="position"/> lies under the surface in metres, waves and ripples included: negative above
    /// it, and NaN outside the outline or deeper than <see cref="UnderwaterSettings.Reach"/>.
    /// </summary>
    public float DepthAt(Vector3 position)
    {
        var depth = GetHeight(position.X, position.Z) - position.Y;
        return depth <= Reach ? depth : float.NaN;
    }

    /// <summary>Metres below the surface that belong to the water, with the automatic value worked out.</summary>
    internal float Reach => Current.Underwater.Reach is > 0 and var reach ? reach
        : Surface is null ? UnderwaterSettings.MaxReach : _shorterSide;

    /// <summary>The height of the surface without waves and ripples at an XZ point, or NaN outside the outline.</summary>
    internal float StillHeight(Vector2 position) => Elevation + SurfaceHeight(position);

    /// <summary>
    /// The still surface as the shaders place light patterns: a plane through <c>Center</c> with <c>Slope</c> metres of
    /// rise per metre of X and Z, and an outline of |u|, |v| up to 1 with u, v = the rows of <c>Axes</c> times the offset
    /// from the centre. A mesh gives the plane that fits it best and its bounding rectangle.
    /// </summary>
    internal (Vector3 Center, Vector2 Slope, Vector4 Axes) Plane
    {
        get
        {
            if (_plane is { } known) return known with { Center = known.Center with { Y = known.Center.Y + Elevation } };
            var origin = _key?.Placement.Translation ?? Vector3.Zero;
            _plane = Current.Shape switch
            {
                WaterShape.Infinite => (origin with { Y = 0 }, Vector2.Zero, Vector4.Zero),
                WaterShape.Mesh => FittedPlane(Surface!),
                _ => PlacedPlane(),
            };
            return Plane;

            (Vector3, Vector2, Vector4) PlacedPlane()
            {
                var n = _planeNormal;
                var slope = MathF.Abs(n.Y) < 1e-6f ? Vector2.Zero : new Vector2(-n.X, -n.Z) / n.Y;
                var (m, half) = (_inversePlacement, Current.Size * 0.5f);
                return (origin with { Y = 0 }, slope, new(
                    (m.M11 + m.M21 * slope.X) / half.X, (m.M31 + m.M21 * slope.Y) / half.X,
                    (m.M13 + m.M23 * slope.X) / half.Y, (m.M33 + m.M23 * slope.Y) / half.Y));
            }
        }
    }

    private static (Vector3, Vector2, Vector4) FittedPlane(MeshData mesh)
    {
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        var mean = Vector3.Zero;
        foreach (var vertex in mesh.Vertices)
        {
            (min, max) = (Vector3.Min(min, vertex.Position), Vector3.Max(max, vertex.Position));
            mean += vertex.Position / mesh.Vertices.Count;
        }
        // Least squares of the height over X and Z.
        double xx = 0, xz = 0, zz = 0, xy = 0, zy = 0;
        foreach (var vertex in mesh.Vertices)
        {
            var d = vertex.Position - mean;
            (xx, xz, zz, xy, zy) = (xx + d.X * d.X, xz + d.X * d.Z, zz + d.Z * d.Z, xy + d.X * d.Y, zy + d.Z * d.Y);
        }
        var determinant = xx * zz - xz * xz;
        var slope = determinant < 1e-9 * Math.Max(1, xx * zz) ? Vector2.Zero
            : new((float)((xy * zz - zy * xz) / determinant), (float)((zy * xx - xy * xz) / determinant));
        var center = (min + max) * 0.5f;
        var half = Vector3.Max((max - min) * 0.5f, new(1e-3f));
        center.Y = mean.Y + slope.X * (center.X - mean.X) + slope.Y * (center.Z - mean.Z);
        return (center, slope, new(1 / half.X, 0, 0, 1 / half.Z));
    }

    /// <summary>
    /// Kicks the surface around the world XZ of <paramref name="worldPosition"/>: up for a positive
    /// <paramref name="strength"/>, in metres per second, over <paramref name="radius"/> metres; the ring then spreads.
    /// Returns false when the point is outside the water or its ripple area. Y is ignored.
    /// </summary>
    public bool Splash(Vector3 worldPosition, float radius, float strength) => Splash(worldPosition, radius, strength, particles: true);

    internal bool Splash(Vector3 worldPosition, float radius, float strength, bool particles)
    {
        if (!float.IsFinite(worldPosition.X) || !float.IsFinite(worldPosition.Z)
            || !float.IsFinite(radius) || radius <= 0 || !float.IsFinite(strength))
            throw new ArgumentException("Splash coordinates, radius and strength must be finite, and radius must be positive.");

        if (strength == 0) return false;
        var height = GetHeight(worldPosition.X, worldPosition.Z);
        if (float.IsNaN(height)) return false;
        var grid = Ripples.ToGrid(new Vector2(worldPosition.X, worldPosition.Z));
        if (grid.X < 0 || grid.Y < 0 || grid.X >= RippleGrid.Size - 1 || grid.Y >= RippleGrid.Size - 1) return false;

        var gridRadius = Math.Clamp(radius / Ripples.Spacing, 1, 2 * RippleGrid.Size);
        PendingImpulses.Add(new WaterImpulse(grid, gridRadius, strength * RippleGrid.StepSeconds));
        if (particles && SplashEmitter is { } emitter && MathF.Abs(strength) >= SplashThreshold)
        {
            emitter.Position = new Vector3(worldPosition.X, height, worldPosition.Z);
            emitter.Burst((int)Math.Clamp(MathF.Abs(strength) * 6, 1, 48));
        }
        return true;
    }

    /// <summary>
    /// Drops this frame's share of rain on flowing and still water. <paramref name="sheltered"/> says whether something
    /// above a point on the surface keeps the rain off it.
    /// </summary>
    internal int Rain(float delta, float intensity, Func<Vector3, bool>? sheltered)
    {
        if (!Current.RainRipples || HasOceanWaves || intensity <= 0 || delta <= 0 || !Refresh())
        {
            _rainDebt = 0;
            return 0;
        }
        _rainDebt += MathF.Min(intensity * DropsPerSquareMetre * Area, MaxDropsPerSecond) * delta;
        var drops = (int)_rainDebt;
        _rainDebt -= drops;
        var landed = 0;
        var extent = Ripples.Spacing * (RippleGrid.Size - 1);
        for (var i = 0; i < Math.Min(drops, MaxDropsPerFrame); i++)
        {
            var point = Ripples.Origin + new Vector2(_rain.NextSingle(), _rain.NextSingle()) * extent;
            var radius = float.Lerp(0.05f, 0.11f, _rain.NextSingle());
            var strength = float.Lerp(0.5f, 1.3f, _rain.NextSingle()) * (0.6f + 0.4f * intensity);
            if (!Inside(point)) continue;
            var height = GetHeight(point.X, point.Y);
            if (float.IsNaN(height) || sheltered?.Invoke(new Vector3(point.X, height, point.Y)) == true) continue;
            if (Splash(new Vector3(point.X, height, point.Y), radius, strength, particles: false)) landed++;
        }
        return landed;
    }

    /// <summary>The visible water under <paramref name="root"/> covering the XZ of <paramref name="position"/> whose surface is nearest its Y.</summary>
    internal static WaterBody? At(Node root, Vector3 position)
    {
        WaterBody? best = null;
        var bestGap = float.PositiveInfinity;
        Visit(root);
        return best;

        void Visit(Node node)
        {
            if (!node.Visible) return;
            if (node.Runtime.Water is { } water && water.GetHeight(position.X, position.Z) is var height && !float.IsNaN(height)
                && MathF.Abs(height - position.Y) < bestGap)
            {
                best = water;
                bestGap = MathF.Abs(height - position.Y);
            }
            foreach (var child in node.Children) Visit(child);
        }
    }

    internal int AdvanceClock(float delta)
    {
        Seconds += delta;
        // Limit catch-up to eight steps after a stall. Keep the fractional remainder.
        _stepDebt += Math.Min(delta, 8 * RippleGrid.StepSeconds);
        var steps = (int)(_stepDebt / RippleGrid.StepSeconds);
        _stepDebt -= steps * (double)RippleGrid.StepSeconds;
        return steps;
    }

    private bool Inside(Vector2 point)
    {
        var settings = Current;
        if (settings.Shape == WaterShape.Infinite) return true;
        if (settings.Shape == WaterShape.Mesh) return !float.IsNaN(MeshHeight(point));
        var local = Vector3.Transform(new Vector3(point.X, PlaneHeight(point), point.Y), _inversePlacement);
        var half = settings.Size * 0.5f;
        var u = local.X / half.X;
        var v = local.Z / half.Y;
        const float edge = 1 + 1e-5f;
        return settings.Shape == WaterShape.Rectangle ? MathF.Abs(u) <= edge && MathF.Abs(v) <= edge : u * u + v * v <= edge;
    }

    // Height of the authored surface, without level, waves or ripples; NaN outside it.
    private float SurfaceHeight(Vector2 point) => Current.Shape switch
    {
        WaterShape.Infinite => 0,
        WaterShape.Mesh => MeshHeight(point),
        _ => Inside(point) ? PlaneHeight(point) : float.NaN,
    };

    // The generated rectangle and circle lie on the plane through the node's origin, tilted with the node.
    private float PlaneHeight(Vector2 point)
    {
        var origin = _key?.Placement.Translation ?? Vector3.Zero;
        var n = _planeNormal;
        return MathF.Abs(n.Y) < 1e-6f ? 0 : -(n.X * (point.X - origin.X) + n.Z * (point.Y - origin.Z)) / n.Y;
    }

    private float OceanHeight(Vector2 position)
    {
        var settings = Current;
        switch (settings.Preset)
        {
            case WaterPreset.Realistic:
                return OceanSpectrum.Height(StrongestWaves, position, (float)Seconds);
            case WaterPreset.Stylized:
                return ToonWaves.Height(position, (float)Seconds);
            default:
                // Generated shapes move only vertically, so they keep their outline; the open ocean sways sideways too.
                return settings.Shape == WaterShape.Infinite
                    ? OceanWaves.Height(GerstnerWaves, position, (float)Seconds)
                    : OceanWaves.Displacement(GerstnerWaves, position, (float)Seconds).Y;
        }
    }

    /// <summary>The strongest waves of the realistic ocean in the wind of now, the highest first.</summary>
    internal OceanSpectrum.Mode[] StrongestWaves
    {
        get
        {
            var wind = OceanWind;
            if (_buoyancyModes is null || wind != _buoyancyWind)
            {
                _buoyancyModes = OceanSpectrum.BuoyancyModes(wind.X, wind.Y);
                _buoyancyWind = wind;
            }
            return _buoyancyModes;
        }
    }

    private (Vector2 Center, float Extent) RippleArea(WaterSettings settings, Matrix4x4 placement)
    {
        if (Surface is null)
            return (new Vector2(placement.M41, placement.M43), MathF.Max(settings.Size.X, settings.Size.Y));
        var min = new Vector2(float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity);
        foreach (var vertex in Surface.Vertices)
        {
            min = Vector2.Min(min, Xz(vertex.Position));
            max = Vector2.Max(max, Xz(vertex.Position));
        }
        var span = Vector2.Max(max - min, Vector2.One);
        // Keep the zero-height boundary just beyond the surface's edges.
        return (min + (max - min) * 0.5f, 1.1f * MathF.Max(span.X, span.Y));
    }

    private static MeshData Rectangle(Vector2 size, Matrix4x4 placement)
    {
        var columns = Segments(size.X * new Vector3(placement.M11, placement.M12, placement.M13).Length());
        var rows = Segments(size.Y * new Vector3(placement.M31, placement.M32, placement.M33).Length());
        var mesh = new MeshData();
        for (var row = 0; row <= rows; row++)
        for (var column = 0; column <= columns; column++)
        {
            var uv = new Vector2((float)column / columns, (float)row / rows);
            mesh.Vertices.Add(Flat(new Vector3((uv.X - 0.5f) * size.X, 0, (uv.Y - 0.5f) * size.Y), uv));
        }
        for (var row = 0; row < rows; row++)
        for (var column = 0; column < columns; column++)
        {
            var a = (uint)(row * (columns + 1) + column);
            var b = a + (uint)(columns + 1);
            mesh.Indices.AddRange([a, b, a + 1, a + 1, b, b + 1]);
        }
        return mesh;
    }

    private static MeshData Ellipse(Vector2 size, Matrix4x4 placement)
    {
        var reach = 0.5f * MathF.Max(size.X * new Vector3(placement.M11, placement.M12, placement.M13).Length(),
            size.Y * new Vector3(placement.M31, placement.M32, placement.M33).Length());
        var rings = Math.Clamp((int)MathF.Ceiling(reach / VertexSpacing), 1, MaxSegments / 2);
        var sides = Math.Clamp((int)MathF.Ceiling(MathF.Tau * reach / VertexSpacing), 24, MaxSegments);
        var mesh = new MeshData();
        mesh.Vertices.Add(Flat(Vector3.Zero, new Vector2(0.5f)));
        for (var ring = 1; ring <= rings; ring++)
        for (var side = 0; side < sides; side++)
        {
            var (sin, cos) = MathF.SinCos(side * MathF.Tau / sides);
            var unit = new Vector2(cos, sin) * ((float)ring / rings);
            mesh.Vertices.Add(Flat(new Vector3(unit.X * size.X * 0.5f, 0, unit.Y * size.Y * 0.5f), unit * 0.5f + new Vector2(0.5f)));
        }
        for (var side = 0; side < sides; side++)
            mesh.Indices.AddRange([0u, (uint)(1 + (side + 1) % sides), (uint)(1 + side)]);
        for (var ring = 1; ring < rings; ring++)
        for (var side = 0; side < sides; side++)
        {
            var inner = (uint)(1 + (ring - 1) * sides);
            var outer = inner + (uint)sides;
            var next = (uint)((side + 1) % sides);
            mesh.Indices.AddRange([inner + (uint)side, inner + next, outer + (uint)side, inner + next, outer + next, outer + (uint)side]);
        }
        return mesh;
    }

    private static float ShorterSide(WaterSettings settings, Matrix4x4 placement, Aabb? mesh)
    {
        var size = settings.Shape == WaterShape.Mesh && mesh is { } box
            ? new Vector2(box.Max.X - box.Min.X, box.Max.Z - box.Min.Z) : settings.Size;
        return MathF.Min(size.X * new Vector3(placement.M11, placement.M12, placement.M13).Length(),
            size.Y * new Vector3(placement.M31, placement.M32, placement.M33).Length());
    }

    private static int Segments(float length) => Math.Clamp((int)MathF.Ceiling(length / VertexSpacing), 1, MaxSegments);

    private static Vertex Flat(Vector3 position, Vector2 uv) => new(position, Vector3.UnitY, uv, new Vector4(1, 0, 0, 1));

    /// <summary>The local surface moved by <paramref name="placement"/>, with normals, tangents and winding kept consistent.</summary>
    private static MeshData Placed(MeshData source, Matrix4x4 placement)
    {
        if (source.Vertices.Count < 3 || source.Indices.Count < 3 || source.Indices.Count % 3 != 0
            || source.Indices.Exists(i => i >= source.Vertices.Count))
            throw new ArgumentException("Water needs a valid indexed triangle mesh.", nameof(source));
        Matrix4x4.Invert(placement, out var inverse);
        var normalMatrix = Matrix4x4.Transpose(inverse);
        var mirrored = placement.GetDeterminant() < 0;
        var mesh = new MeshData();
        foreach (var vertex in source.Vertices)
        {
            var tangent = Vector3.Normalize(Vector3.TransformNormal(new Vector3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z), placement));
            mesh.Vertices.Add(vertex with
            {
                Position = Vector3.Transform(vertex.Position, placement),
                Normal = Vector3.Normalize(Vector3.TransformNormal(vertex.Normal, normalMatrix)),
                Tangent = new Vector4(tangent, mirrored ? -vertex.Tangent.W : vertex.Tangent.W),
            });
        }
        mesh.Indices.AddRange(source.Indices);
        if (mirrored)
            for (var index = 0; index + 2 < mesh.Indices.Count; index += 3)
                (mesh.Indices[index + 1], mesh.Indices[index + 2]) = (mesh.Indices[index + 2], mesh.Indices[index + 1]);
        return mesh;
    }

    private static float SurfaceArea(MeshData mesh)
    {
        var area = 0f;
        for (var i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            var a = Xz(mesh.Vertices[(int)mesh.Indices[i]].Position);
            var b = Xz(mesh.Vertices[(int)mesh.Indices[i + 1]].Position);
            var c = Xz(mesh.Vertices[(int)mesh.Indices[i + 2]].Position);
            area += 0.5f * MathF.Abs(Cross(b - a, c - a));
        }
        return area;
    }

    private float MeshHeight(Vector2 point) => (_heights ??= new(Surface!)).At(point);

    /// <summary>
    /// The height of a mesh seen from above. A grid over it lists the triangles that touch each cell, since every body
    /// afloat samples it many times a step.
    /// </summary>
    private sealed class MeshHeights
    {
        private const int MaxSide = 64;
        private readonly MeshData _mesh;
        private readonly List<int>?[] _cells;
        private readonly Vector2 _origin;
        private readonly Vector2 _perCell;
        private readonly int _side;

        public MeshHeights(MeshData mesh)
        {
            _mesh = mesh;
            _side = Math.Clamp((int)MathF.Sqrt(mesh.Indices.Count / 3), 1, MaxSide);
            _cells = new List<int>?[_side * _side];
            var min = new Vector2(float.PositiveInfinity);
            var max = new Vector2(float.NegativeInfinity);
            foreach (var vertex in mesh.Vertices) (min, max) = (Vector2.Min(min, Xz(vertex.Position)), Vector2.Max(max, Xz(vertex.Position)));
            // The height test accepts points a hair outside a triangle.
            var margin = 1e-4f * Vector2.Max(max - min, new(1e-3f));
            _origin = min - margin;
            _perCell = new Vector2(_side) / (max - min + 2 * margin);
            for (var i = 0; i + 2 < mesh.Indices.Count; i += 3)
            {
                var (a, b, c) = (Xz(Corner(i)), Xz(Corner(i + 1)), Xz(Corner(i + 2)));
                var from = Cell(Vector2.Min(a, Vector2.Min(b, c)) - margin);
                var to = Cell(Vector2.Max(a, Vector2.Max(b, c)) + margin);
                for (var z = from.Z; z <= to.Z; z++)
                for (var x = from.X; x <= to.X; x++)
                    (_cells[z * _side + x] ??= []).Add(i);
            }
        }

        public float At(Vector2 point)
        {
            var place = (point - _origin) * _perCell;
            if (!(place.X >= 0 && place.Y >= 0 && place.X <= _side && place.Y <= _side)) return float.NaN;
            var (x, z) = Cell(point);
            return _cells[z * _side + x] is { } triangles ? Height(_mesh, triangles, point) : float.NaN;
        }

        /// <summary>The direction in which V grows at a point, or null beside the mesh.</summary>
        public Vector2? Along(Vector2 point)
        {
            var place = (point - _origin) * _perCell;
            if (!(place.X >= 0 && place.Y >= 0 && place.X <= _side && place.Y <= _side)) return null;
            var (x, z) = Cell(point);
            foreach (var i in _cells[z * _side + x] ?? [])
            {
                var (a, b, c) = (At(i), At(i + 1), At(i + 2));
                var (ab, ac, offset) = (Xz(b.Position - a.Position), Xz(c.Position - a.Position), point - Xz(a.Position));
                var determinant = Cross(ab, ac);
                if (MathF.Abs(determinant) < 1e-9f) continue;
                var (u, v) = (Cross(offset, ac) / determinant, Cross(ab, offset) / determinant);
                if (u < -1e-6f || v < -1e-6f || u + v > 1 + 1e-6f) continue;
                var (toB, toC) = (b.TexCoord.Y - a.TexCoord.Y, c.TexCoord.Y - a.TexCoord.Y);
                var slope = new Vector2(toB * ac.Y - toC * ab.Y, toC * ab.X - toB * ac.X) / determinant;
                return slope.LengthSquared() > 1e-12f ? Vector2.Normalize(slope) : null;
            }
            return null;

            Vertex At(int index) => _mesh.Vertices[(int)_mesh.Indices[index]];
        }

        private Vector3 Corner(int index) => _mesh.Vertices[(int)_mesh.Indices[index]].Position;

        private (int X, int Z) Cell(Vector2 point)
        {
            var place = (point - _origin) * _perCell;
            return (Math.Clamp((int)place.X, 0, _side - 1), Math.Clamp((int)place.Y, 0, _side - 1));
        }
    }

    private static float Height(MeshData mesh, List<int> triangles, Vector2 point)
    {
        var height = float.NegativeInfinity;
        foreach (var i in triangles)
        {
            var a = mesh.Vertices[(int)mesh.Indices[i]].Position;
            var b = mesh.Vertices[(int)mesh.Indices[i + 1]].Position;
            var c = mesh.Vertices[(int)mesh.Indices[i + 2]].Position;
            var ab = Xz(b - a);
            var ac = Xz(c - a);
            var offset = point - Xz(a);
            var determinant = Cross(ab, ac);
            if (MathF.Abs(determinant) < 1e-9f) continue;
            var u = Cross(offset, ac) / determinant;
            var v = Cross(ab, offset) / determinant;
            if (u >= -1e-6f && v >= -1e-6f && u + v <= 1 + 1e-6f)
                height = MathF.Max(height, a.Y + u * (b.Y - a.Y) + v * (c.Y - a.Y));
        }
        return float.IsNegativeInfinity(height) ? float.NaN : height;
    }

    private static float Normalized(float degrees)
    {
        degrees %= 360;
        return degrees < 0 ? degrees + 360 : degrees;
    }

    private static int StableSeed(string name)
    {
        var hash = 2166136261u;
        foreach (var c in name) hash = (hash ^ c) * 16777619u;
        return (int)(hash & 0x7fffffff);
    }

    private static Vector2 Xz(Vector3 point) => new(point.X, point.Z);
    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    private readonly record struct SurfaceKey(WaterShape Shape, Vector2 Size, Matrix4x4 Placement, object? Mesh, long Vertices, long Topology);
}
