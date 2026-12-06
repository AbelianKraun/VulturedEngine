using System.Numerics;

namespace Vultured;

/// <summary>A camera-centred ocean or a river mesh specified in world coordinates.</summary>
public sealed class WaterBody
{
    private double _stepDebt;
    private float _windSpeed = OceanSettings.DefaultSpeed;
    private float _windDirection = OceanSettings.DefaultDirection;
    private OceanSpectrum.Mode[]? _buoyancyModes;
    private WaterPreset _preset;

    public bool IsOcean => Mesh is null;

    /// <summary>Ocean preset. River meshes always use flow-map shading.</summary>
    public WaterPreset Preset
    {
        get => _preset;
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            _preset = value;
        }
    }

    /// <summary>Realistic ocean wind in m/s, clamped to 0–35.</summary>
    public float WindSpeed
    {
        get => _windSpeed;
        set
        {
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            var speed = Math.Clamp(value, 0, 35);
            if (_windSpeed == speed) return;
            _windSpeed = speed;
            _buoyancyModes = null;
        }
    }

    /// <summary>Realistic ocean wind in degrees from +X towards +Z.</summary>
    public float WindDirectionDegrees
    {
        get => _windDirection;
        set
        {
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            var degrees = value % 360;
            if (degrees < 0) degrees += 360;
            if (_windDirection == degrees) return;
            _windDirection = degrees;
            _buoyancyModes = null;
        }
    }

    private WaterBody(MeshData? mesh, Texture? flowMap, Texture? normalMap, float elevation,
        Vector2 rippleCenter, float rippleExtent)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rippleExtent, 0.01f);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rippleExtent, 1_000_000);
        if (!float.IsFinite(rippleExtent) || !float.IsFinite(elevation)
            || !float.IsFinite(rippleCenter.X) || !float.IsFinite(rippleCenter.Y))
            throw new ArgumentException("Water elevation and ripple bounds must be finite.");

        Mesh = mesh;
        FlowMap = flowMap;
        NormalMap = normalMap;
        Elevation = elevation;
        Ripples = new RippleGrid(rippleCenter, rippleExtent);
        Waves = mesh is null ? OceanWaves.Create() : [];
    }

    /// <summary>Creates an ocean with a fixed ripple patch centred at the given world XZ coordinates.</summary>
    public static WaterBody Ocean(float elevation = 0, Vector2 rippleCenter = default, float rippleExtent = 64) =>
        new(null, null, null, elevation, rippleCenter, rippleExtent);

    /// <summary>
    /// Creates a river from indexed world-space geometry. Use linear RG for the flow (0.5 is still)
    /// and a repeating linear normal map. The caller owns both textures.
    /// </summary>
    public static WaterBody River(MeshData mesh, Texture flowMap, Texture normalMap)
    {
        ArgumentNullException.ThrowIfNull(flowMap);
        ArgumentNullException.ThrowIfNull(normalMap);
        return CreateRiver(mesh, flowMap, normalMap);
    }

    internal static WaterBody CreateRiver(MeshData mesh, Texture? flowMap, Texture? normalMap)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var copy = new MeshData();
        copy.Vertices.AddRange(mesh.Vertices);
        copy.Indices.AddRange(mesh.Indices);
        if (copy.Vertices.Count < 3 || copy.Indices.Count < 3 || copy.Indices.Count % 3 != 0
            || copy.Indices.Exists(i => i >= copy.Vertices.Count))
            throw new ArgumentException("A river needs a valid indexed triangle mesh.", nameof(mesh));

        var min = new Vector2(float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity);
        foreach (var vertex in copy.Vertices)
        {
            min = Vector2.Min(min, Xz(vertex.Position));
            max = Vector2.Max(max, Xz(vertex.Position));
        }
        var span = Vector2.Max(max - min, Vector2.One);
        // Keep the zero-height boundary just beyond the mesh's banks.
        return new WaterBody(copy, flowMap, normalMap, 0, min + (max - min) * 0.5f, 1.1f * MathF.Max(span.X, span.Y));
    }

    /// <summary>Per-channel Beer–Lambert attenuation in inverse world units.</summary>
    public Vector3 Absorption { get; set; } = new(0.46f, 0.15f, 0.075f);

    /// <summary>Linear colour seen through deep water.</summary>
    public Vector3 DeepColor { get; set; } = new(0.018f, 0.13f, 0.17f);

    /// <summary>Normal-map UV tiling, per flow-map UV unit.</summary>
    public float NormalTiling { get; set; } = 8;

    /// <summary>Maximum UV displacement in one flow cycle.</summary>
    public float FlowDistance { get; set; } = 0.42f;

    /// <summary>Flow cycles per second.</summary>
    public float FlowRate { get; set; } = 0.8f;

    /// <summary>Optional emitter configured for droplets. Register it with the scene for update and drawing.</summary>
    public ParticleEmitter? SplashEmitter { get; set; }

    /// <summary>Minimum absolute impulse speed for a splash, in world units per second.</summary>
    public float SplashThreshold { get; set; } = 1;

    internal OceanSettings OceanSettings => new()
    {
        Preset = Preset, Elevation = Elevation, WindSpeed = WindSpeed, WindDirectionDegrees = WindDirectionDegrees,
    };

    internal void ApplyOceanSettings(OceanSettings settings)
    {
        if (!float.IsFinite(settings.Elevation)) throw new ArgumentOutOfRangeException(nameof(settings));
        Preset = settings.Preset;
        Elevation = settings.Elevation;
        WindSpeed = settings.WindSpeed;
        WindDirectionDegrees = settings.WindDirectionDegrees;
    }

    internal Renderer? Owner { get; set; }
    internal MeshData? Mesh { get; }
    internal Texture? FlowMap { get; }
    internal Texture? NormalMap { get; }
    internal float Elevation { get; private set; }
    internal Vector4[] Waves { get; }
    internal RippleGrid Ripples { get; }
    internal List<WaterImpulse> PendingImpulses { get; } = [];
    internal bool HasRipples { get; set; }
    internal double Seconds { get; private set; }

    /// <summary>
    /// Queues a vertical velocity impulse at a world XZ position in the ripple patch.
    /// Radius is in world units and strength is in world units per second. Y is ignored.
    /// </summary>
    public void AddImpulse(Vector3 worldPos, float radius, float strength)
    {
        if (!float.IsFinite(worldPos.X) || !float.IsFinite(worldPos.Z)
            || !float.IsFinite(radius) || radius <= 0 || !float.IsFinite(strength))
            throw new ArgumentException("Water impulse coordinates, radius and strength must be finite, and radius must be positive.");

        if (strength == 0) return;
        var grid = Ripples.ToGrid(Xz(worldPos));
        if (grid.X < 0 || grid.Y < 0 || grid.X >= RippleGrid.Size - 1 || grid.Y >= RippleGrid.Size - 1) return;

        var height = GetHeight(worldPos.X, worldPos.Z);
        if (float.IsNaN(height)) return;
        var gridRadius = Math.Clamp(radius / Ripples.Spacing, 1, 2 * RippleGrid.Size);
        PendingImpulses.Add(new WaterImpulse(grid, gridRadius, strength * RippleGrid.StepSeconds));
        if (SplashEmitter is { } emitter && MathF.Abs(strength) >= SplashThreshold)
        {
            emitter.Position = new Vector3(worldPos.X, height, worldPos.Z);
            emitter.Burst((int)Math.Clamp(MathF.Abs(strength) * 6, 1, 48));
        }
    }

    /// <summary>Latest simulated world Y, or NaN outside a river mesh.</summary>
    public float GetHeight(float x, float z)
    {
        if (!float.IsFinite(x) || !float.IsFinite(z)) return float.NaN;
        var position = new Vector2(x, z);
        var height = Mesh is null
            ? Elevation + OceanHeight(position)
            : RiverHeight(Mesh, position);
        return height + Ripples.Height(position);
    }

    private float OceanHeight(Vector2 position) => Preset switch
    {
        WaterPreset.Realistic => OceanSpectrum.Height(
            _buoyancyModes ??= OceanSpectrum.BuoyancyModes(WindSpeed, WindDirectionDegrees), position, (float)Seconds),
        WaterPreset.Stylized => ToonWaves.Height(position, (float)Seconds),
        _ => OceanWaves.Height(Waves, position, (float)Seconds),
    };

    internal int AdvanceClock(float delta)
    {
        Seconds += delta;
        // Limit catch-up to eight steps after a stall. Keep the fractional remainder.
        _stepDebt += Math.Min(delta, 8 * RippleGrid.StepSeconds);
        var steps = (int)(_stepDebt / RippleGrid.StepSeconds);
        _stepDebt -= steps * (double)RippleGrid.StepSeconds;
        return steps;
    }

    private static Vector2 Xz(Vector3 point) => new(point.X, point.Z);
    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    private static float RiverHeight(MeshData mesh, Vector2 point)
    {
        var height = float.NegativeInfinity;
        for (var i = 0; i < mesh.Indices.Count; i += 3)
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
}
