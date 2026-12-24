using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// One water as the shaders put its light patterns on surfaces: CausticWater of caustics.glsl and mesh.wgsl. The pattern
/// is where rays through a sum of waves crowd together: six small waves around the wind or the current, and the two
/// strongest waves of the surface, which make it sway.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuCausticWater
{
    internal const float Unbounded = 0, Rectangle = 1, Ellipse = 2;

    /// <summary>xyz = a point of the still surface, w = the outline.</summary>
    public Vector4 Center;
    /// <summary>xy = rise per metre of X and Z, z = how deep the water goes, w = how much its long waves bend the light.</summary>
    public Vector4 Slope;
    /// <summary>Rows that turn an XZ offset from the centre into -1 to 1 across the outline.</summary>
    public Vector4 Axes;
    /// <summary>x = contrast, y = depth it fades over, z = contrast above the surface, w = height that fades over.</summary>
    public Vector4 Look;
    /// <summary>xy = wave vector, z = amplitude, w = phase now. The small waves first.</summary>
    public WaveArray Waves;

    internal const int SmallWaves = 6;

    [InlineArray(SmallWaves + 2)]
    internal struct WaveArray
    {
        private Vector4 _first;
    }

    // Wavelengths as shares of the pattern's scale, directions around the wind in radians, and amplitudes that make each
    // wave bend the light alike.
    private static readonly Vector3[] Small =
    [
        new(1.90f, 0.20f, 0.30f), new(1.45f, -0.95f, 0.30f), new(1.13f, 1.25f, 0.28f),
        new(0.90f, -1.90f, 0.25f), new(0.72f, 2.30f, 0.22f), new(0.58f, -0.35f, 0.20f),
    ];
    // Slower than water waves of that length, which would flicker.
    private const float Pace = 0.6f;

    internal static GpuCausticWater For(WaterBody body)
    {
        var settings = body.Current;
        var under = settings.Underwater;
        var (center, slope, axes) = body.Plane;
        var water = new GpuCausticWater
        {
            Center = new(center, settings.Shape switch { WaterShape.Infinite => Unbounded, WaterShape.Circle => Ellipse, _ => Rectangle }),
            Slope = new(slope, body.Reach, 0.25f), // 1 - 1/1.33 of a surface's slope is what a ray turns by.
            Axes = axes,
            Look = new(under.Caustics, under.CausticsDepth, under.Caustics * under.CausticsAbove, 1.5f * under.CausticsScale + 1),
        };
        var heading = Heading(body);
        for (var index = 0; index < SmallWaves; index++)
        {
            var (length, turn, bend) = (Small[index].X, Small[index].Y, Small[index].Z);
            var k = MathF.Tau / (length * under.CausticsScale);
            var (sin, cos) = MathF.SinCos(heading + turn);
            water.Waves[index] = new(k * cos, k * sin, bend / (k * k), Wrapped(index * 2.4 - Pace * Math.Sqrt(OceanWaves.Gravity * k) * body.Seconds));
        }
        if (body.HasOceanWaves) LongWaves(body, ref water);
        return water;
    }

    // Where the small waves run: with the sea's wind, or with the current.
    private static float Heading(WaterBody body)
    {
        if (body.HasOceanWaves && body.Current.Preset == WaterPreset.Realistic) return float.DegreesToRadians(body.OceanWind.Y);
        var current = body.CurrentAt(body.Node.WorldMatrix.Translation);
        return current.LengthSquared() > 1e-8f ? MathF.Atan2(current.Z, current.X) : 0;
    }

    private static void LongWaves(WaterBody body, ref GpuCausticWater water)
    {
        var seconds = body.Seconds;
        switch (body.Current.Preset)
        {
            case WaterPreset.Realistic:
                var modes = body.StrongestWaves;
                for (var index = 0; index < Math.Min(2, modes.Length); index++)
                {
                    var mode = modes[index];
                    // x cos p - y sin p as one sine.
                    water.Waves[SmallWaves + index] = new(mode.K, mode.Coefficient.Length(),
                        Wrapped(Math.Atan2(mode.Coefficient.X, -mode.Coefficient.Y) - mode.Omega * seconds));
                }
                break;
            case WaterPreset.Stylized:
                for (var index = 0; index < 2; index++)
                {
                    var wave = ToonWaves.Waves[index];
                    water.Waves[SmallWaves + index] = wave with { W = Wrapped(-wave.W * seconds) };
                }
                break;
            default:
                var strongest = GerstnerPair;
                for (var index = 0; index < 2; index++)
                {
                    var wave = WaterBody.GerstnerWaves[index == 0 ? strongest.First : strongest.Second];
                    var k = new Vector2(wave.X, wave.Y).Length();
                    water.Waves[SmallWaves + index] = wave with { W = Wrapped(wave.W - OceanWaves.AngularFrequency(k) * seconds) };
                }
                break;
        }
    }

    private static readonly (int First, int Second) GerstnerPair = Strongest();

    private static (int, int) Strongest()
    {
        var order = Enumerable.Range(0, WaterBody.GerstnerWaves.Length)
            .OrderByDescending(index => WaterBody.GerstnerWaves[index].Z * new Vector2(WaterBody.GerstnerWaves[index].X, WaterBody.GerstnerWaves[index].Y).Length())
            .ToArray();
        return (order[0], order[1]);
    }

    private static float Wrapped(double phase) => (float)Math.IEEERemainder(phase, Math.Tau);
}

/// <summary>The waters whose light patterns a view shows, in the frame's uniforms: Underwater of common.glsl and mesh.wgsl.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuUnderwater
{
    internal const int MaxWaters = 4;

    /// <summary>x = number of waters, y = 1 when the camera is in the first one or crosses its surface.</summary>
    public Vector4 Count;
    public WaterArray Waters;

    [InlineArray(MaxWaters)]
    internal struct WaterArray
    {
        private GpuCausticWater _first;
    }
}

/// <summary>Where a camera is to the water around it.</summary>
/// <param name="Body">The water it is in, or whose surface cuts through its near plane.</param>
/// <param name="Crossing">The picture may need a waterline.</param>
internal readonly record struct UnderwaterView(WaterBody? Body, bool Crossing)
{
    // The surface moves between a script's answer and the picture. The answer has only the strongest waves of the realistic
    // ocean, and none for infinite water without Ocean waves, which is drawn with Gerstner's all the same.
    private const float Slack = 0.15f, RoughSlack = 1.6f;

    private static bool IsRough(WaterBody body) =>
        body.HasOceanWaves ? body.Current.Preset == WaterPreset.Realistic : body.Current.Shape == WaterShape.Infinite;

    /// <summary>The water a view from <paramref name="camera"/> is drawn in: the one with the lowest surface above it.</summary>
    internal static UnderwaterView Of(IEnumerable<WaterBody> bodies, Camera camera, float aspect)
    {
        // An orthographic picture has no eye that could be under water.
        if (camera.Projection == ProjectionMode.Orthographic) return default;
        var eye = camera.Position;
        var tangent = MathF.Tan(camera.FieldOfView * 0.5f);
        var corner = camera.Near * MathF.Sqrt(1 + tangent * tangent * (1 + aspect * aspect));
        var found = default(UnderwaterView);
        var nearest = float.PositiveInfinity;
        foreach (var body in bodies)
        {
            if (!body.Current.Underwater.Enabled) continue;
            var depth = body.DepthAt(eye);
            var margin = corner + (IsRough(body) ? RoughSlack : Slack);
            if (!(depth > -margin) || depth >= nearest) continue;
            nearest = depth;
            found = new(body, depth < margin);
        }
        return found;
    }

    [InlineArray(GpuUnderwater.MaxWaters)]
    private struct Nearest
    {
        private (WaterBody Body, float Distance) _first;
    }

    /// <summary>The waters nearest the camera that throw patterns, the one the camera is in first.</summary>
    internal GpuUnderwater Pack(IEnumerable<WaterBody> bodies, Vector3 eye)
    {
        var inside = Body;
        var result = new GpuUnderwater();
        var count = 0;
        Nearest nearest = default;
        foreach (var body in bodies)
        {
            if (body != inside && !(body.Current.Underwater.Caustics > 0)) continue;
            var distance = body == inside ? -1 : Distance(body);
            var place = count;
            while (place > 0 && distance < nearest[place - 1].Distance) place--;
            if (place == GpuUnderwater.MaxWaters) continue;
            if (count < GpuUnderwater.MaxWaters) count++;
            for (var index = count - 1; index > place; index--) nearest[index] = nearest[index - 1];
            nearest[place] = (body, distance);
        }
        for (var index = 0; index < count; index++) result.Waters[index] = GpuCausticWater.For(nearest[index].Body);
        result.Count = new(count, inside is null ? 0 : 1, 0, 0);
        // A bent river is not a plane, so the one around the camera goes through the surface above it.
        if (inside is { Current.Shape: WaterShape.Mesh } && inside.StillHeight(new(eye.X, eye.Z)) is var height && !float.IsNaN(height))
        {
            ref var water = ref result.Waters[0];
            water.Center.Y = height - water.Slope.X * (eye.X - water.Center.X) - water.Slope.Y * (eye.Z - water.Center.Z);
        }
        return result;

        float Distance(WaterBody body)
        {
            var (center, _, axes) = body.Plane;
            var offset = new Vector2(eye.X - center.X, eye.Z - center.Z);
            var u = MathF.Max(0, MathF.Abs(axes.X * offset.X + axes.Y * offset.Y) - 1);
            var v = MathF.Max(0, MathF.Abs(axes.Z * offset.X + axes.W * offset.Y) - 1);
            // Metres past the outline: one unit of u or v is half a side.
            return new Vector2(u / MathF.Max(new Vector2(axes.X, axes.Y).Length(), 1e-6f), v / MathF.Max(new Vector2(axes.Z, axes.W).Length(), 1e-6f)).Length();
        }
    }
}
