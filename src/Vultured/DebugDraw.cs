using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>Colours for <see cref="DebugDraw"/>, as RGBA in 0..1 (sRGB, like colours picked in an editor).</summary>
public static class DebugColors
{
    public static readonly Vector4 White = new(1, 1, 1, 1);
    public static readonly Vector4 Red = new(1, 0.15f, 0.15f, 1);
    public static readonly Vector4 Green = new(0.2f, 1, 0.2f, 1);
    public static readonly Vector4 Blue = new(0.3f, 0.45f, 1, 1);
    public static readonly Vector4 Yellow = new(1, 0.92f, 0.1f, 1);
    public static readonly Vector4 Cyan = new(0.1f, 0.95f, 1, 1);
    public static readonly Vector4 Magenta = new(1, 0.2f, 0.9f, 1);
    public static readonly Vector4 Orange = new(1, 0.55f, 0.1f, 1);
}

/// <summary>Position and packed RGBA8 colour of one line end, as the debug line shader reads it.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct DebugVertex(Vector3 Position, uint Color);

/// <summary>
/// Lines waiting to be drawn, with the shape helpers that turn spheres, boxes and so on into lines. A line with
/// lifetime zero is drawn in exactly one frame, the next one drawn; with a positive lifetime it stays for that many
/// seconds of real time, and is drawn at least once. Thread-safe, because gameplay code may add lines from workers.
/// </summary>
public sealed class DebugLines
{
    /// <summary>Segments in a circle; sphere and capsule outlines are built from the same.</summary>
    public const int CircleSegments = 24;

    private readonly record struct Segment(Vector3 A, Vector3 B, uint Color, double Expiry, bool OneShot);

    private readonly object _gate = new();
    private readonly List<Segment> _lines = [];
    private readonly Func<double> _clock;

    public DebugLines() : this(static () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency)
    {
    }

    /// <param name="clock">Seconds, monotonic; replaced by tests.</param>
    internal DebugLines(Func<double> clock) => _clock = clock;

    /// <summary>Lines currently queued.</summary>
    public int Count
    {
        get { lock (_gate) return _lines.Count; }
    }

    public void Clear()
    {
        lock (_gate) _lines.Clear();
    }

    public void Line(Vector3 from, Vector3 to, Vector4 color, float lifetime = 0f)
    {
        var packed = Pack(color);
        var oneShot = lifetime <= 0f;
        var expiry = oneShot ? 0 : _clock() + lifetime;
        lock (_gate) _lines.Add(new Segment(from, to, packed, expiry, oneShot));
    }

    /// <summary>A ray as a line of <paramref name="length"/>, so a normalised direction shows where a cast went.</summary>
    public void Ray(Ray ray, float length, Vector4 color, float lifetime = 0f) =>
        Line(ray.Origin, ray.Origin + ray.Direction * length, color, lifetime);

    /// <summary>A small three-axis cross, to mark a hit point.</summary>
    public void Point(Vector3 position, float size, Vector4 color, float lifetime = 0f)
    {
        var h = size * 0.5f;
        Line(position - Vector3.UnitX * h, position + Vector3.UnitX * h, color, lifetime);
        Line(position - Vector3.UnitY * h, position + Vector3.UnitY * h, color, lifetime);
        Line(position - Vector3.UnitZ * h, position + Vector3.UnitZ * h, color, lifetime);
    }

    /// <summary>A circle around <paramref name="center"/> in the plane perpendicular to <paramref name="normal"/>.</summary>
    public void Circle(Vector3 center, Vector3 normal, float radius, Vector4 color, float lifetime = 0f)
    {
        Basis(normal, out var u, out var v);
        Ring(center, u * radius, v * radius, color, lifetime);
    }

    /// <summary>Three perpendicular circles; with the world axes unless <paramref name="rotation"/> turns them.</summary>
    public void Sphere(Vector3 center, float radius, Vector4 color, float lifetime = 0f, Quaternion? rotation = null)
    {
        var q = rotation ?? Quaternion.Identity;
        var x = Vector3.Transform(Vector3.UnitX, q) * radius;
        var y = Vector3.Transform(Vector3.UnitY, q) * radius;
        var z = Vector3.Transform(Vector3.UnitZ, q) * radius;
        Ring(center, x, y, color, lifetime);
        Ring(center, y, z, color, lifetime);
        Ring(center, z, x, color, lifetime);
    }

    /// <summary>The twelve edges of a box of the given edge lengths, turned by <paramref name="rotation"/> about its centre.</summary>
    public void Box(Vector3 center, Vector3 size, Quaternion rotation, Vector4 color, float lifetime = 0f)
    {
        var h = size * 0.5f;
        Span<Vector3> corners = stackalloc Vector3[8];
        for (var i = 0; i < 8; i++)
        {
            var local = new Vector3((i & 1) == 0 ? -h.X : h.X, (i & 2) == 0 ? -h.Y : h.Y, (i & 4) == 0 ? -h.Z : h.Z);
            corners[i] = center + Vector3.Transform(local, rotation);
        }
        Edges(corners, color, lifetime);
    }

    public void Box(Aabb box, Vector4 color, float lifetime = 0f) =>
        Box(box.Center, box.Size, Quaternion.Identity, color, lifetime);

    /// <summary>A capsule given by its end-cap centres, like <c>PhysicsWorld.CapsuleCast</c>: end rings, the four side lines and a half circle at each end in two planes.</summary>
    public void Capsule(Vector3 point0, Vector3 point1, float radius, Vector4 color, float lifetime = 0f)
    {
        var axis = point1 - point0;
        var length = axis.Length();
        var up = length < 1e-6f ? Vector3.UnitY : axis / length;
        Basis(up, out var u, out var v);
        u *= radius;
        v *= radius;
        Ring(point0, u, v, color, lifetime);
        Ring(point1, u, v, color, lifetime);
        foreach (var side in new[] { u, -u, v, -v }) Line(point0 + side, point1 + side, color, lifetime);
        // Half circles over the caps, in the planes of u and of v.
        var cap = up * radius;
        Arc(point1, u, cap, color, lifetime);
        Arc(point1, v, cap, color, lifetime);
        Arc(point0, u, -cap, color, lifetime);
        Arc(point0, v, -cap, color, lifetime);
    }

    /// <summary>Red, green and blue lines along the X, Y and Z axes of a pose.</summary>
    public void Axes(Vector3 position, Quaternion rotation, float size, float lifetime = 0f)
    {
        Line(position, position + Vector3.Transform(Vector3.UnitX, rotation) * size, DebugColors.Red, lifetime);
        Line(position, position + Vector3.Transform(Vector3.UnitY, rotation) * size, DebugColors.Green, lifetime);
        Line(position, position + Vector3.Transform(Vector3.UnitZ, rotation) * size, DebugColors.Blue, lifetime);
    }

    /// <summary>The edges of the volume a view-projection matrix (world to clip, depth 0..1) can see.</summary>
    public void Frustum(in Matrix4x4 viewProjection, Vector4 color, float lifetime = 0f)
    {
        if (!Matrix4x4.Invert(viewProjection, out var inverse)) return;
        Span<Vector3> corners = stackalloc Vector3[8];
        for (var i = 0; i < 8; i++)
        {
            var clip = new Vector4((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? 0 : 1, 1);
            var world = Vector4.Transform(clip, inverse);
            corners[i] = new Vector3(world.X, world.Y, world.Z) / world.W;
        }
        Edges(corners, color, lifetime);
    }

    /// <summary>
    /// Moves the queued lines into <paramref name="output"/> (two vertices each), dropping those that were one-shot
    /// or have expired, and returns the vertex count. Lines beyond the capacity of <paramref name="output"/> are
    /// discarded, so a runaway caller cannot overrun the GPU buffer.
    /// </summary>
    internal int Collect(Span<DebugVertex> output)
    {
        var now = _clock();
        var written = 0;
        lock (_gate)
        {
            foreach (var line in _lines)
            {
                if (written + 2 > output.Length) break;
                output[written++] = new DebugVertex(line.A, line.Color);
                output[written++] = new DebugVertex(line.B, line.Color);
            }
            _lines.RemoveAll(line => line.OneShot || line.Expiry <= now);
        }
        return written;
    }

    private void Ring(Vector3 center, Vector3 u, Vector3 v, Vector4 color, float lifetime)
    {
        var previous = center + u;
        for (var i = 1; i <= CircleSegments; i++)
        {
            var angle = i * MathF.Tau / CircleSegments;
            var next = center + u * MathF.Cos(angle) + v * MathF.Sin(angle);
            Line(previous, next, color, lifetime);
            previous = next;
        }
    }

    // Half circle from +u around through +up to -u.
    private void Arc(Vector3 center, Vector3 u, Vector3 up, Vector4 color, float lifetime)
    {
        var previous = center + u;
        for (var i = 1; i <= CircleSegments / 2; i++)
        {
            var angle = i * MathF.PI / (CircleSegments / 2);
            var next = center + u * MathF.Cos(angle) + up * MathF.Sin(angle);
            Line(previous, next, color, lifetime);
            previous = next;
        }
    }

    // Corners are numbered by bit: x is bit 0, y bit 1, z bit 2.
    private void Edges(ReadOnlySpan<Vector3> corners, Vector4 color, float lifetime)
    {
        for (var i = 0; i < 8; i++)
        for (var bit = 1; bit < 8; bit <<= 1)
            if ((i & bit) == 0) Line(corners[i], corners[i | bit], color, lifetime);
    }

    private static void Basis(Vector3 normal, out Vector3 u, out Vector3 v)
    {
        normal = Vector3.Normalize(normal);
        var helper = MathF.Abs(normal.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
        u = Vector3.Normalize(Vector3.Cross(helper, normal));
        v = Vector3.Cross(normal, u);
    }

    private static uint Pack(Vector4 color)
    {
        static uint Channel(float value) => (uint)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f);
        return Channel(color.X) | Channel(color.Y) << 8 | Channel(color.Z) << 16 | Channel(color.W) << 24;
    }
}

/// <summary>
/// Lines drawn over the scene for debugging, after the opaque geometry and depth tested against it: rays, hit points,
/// bounds, query shapes. Call from anywhere on any frame, as in <c>DebugDraw.Sphere(hit.Point, 0.1f, DebugColors.Red)</c>.
/// The renderer draws what is queued once per frame; with a lifetime of zero a shape shows for exactly one frame.
/// </summary>
public static class DebugDraw
{
    /// <summary>The queue the renderer reads. Replace its contents or inspect it through this.</summary>
    public static DebugLines Lines { get; } = new();
    public static DebugLines OverlayLines { get; } = new();

    /// <summary>When false nothing new is queued and nothing is drawn.</summary>
    public static bool Enabled { get; set; } = true;

    public static void Line(Vector3 from, Vector3 to, Vector4? color = null, float lifetime = 0f)
    {
        if (Enabled) Lines.Line(from, to, color ?? DebugColors.White, lifetime);
    }

    /// <summary>Draws a viewport tool line over scene geometry.</summary>
    public static void OverlayLine(Vector3 from, Vector3 to, Vector4 color)
    {
        if (Enabled) OverlayLines.Line(from, to, color);
    }

    public static void Ray(Ray ray, float length, Vector4? color = null, float lifetime = 0f)
    {
        if (Enabled) Lines.Ray(ray, length, color ?? DebugColors.White, lifetime);
    }

    public static void Point(Vector3 position, float size = 0.2f, Vector4? color = null, float lifetime = 0f)
    {
        if (Enabled) Lines.Point(position, size, color ?? DebugColors.Yellow, lifetime);
    }

    public static void Circle(Vector3 center, Vector3 normal, float radius, Vector4? color = null, float lifetime = 0f)
    {
        if (Enabled) Lines.Circle(center, normal, radius, color ?? DebugColors.White, lifetime);
    }

    public static void Sphere(Vector3 center, float radius, Vector4? color = null, float lifetime = 0f)
    {
        if (Enabled) Lines.Sphere(center, radius, color ?? DebugColors.White, lifetime);
    }

    public static void Box(Vector3 center, Vector3 size, Quaternion? rotation = null, Vector4? color = null, float lifetime = 0f)
    {
        if (Enabled) Lines.Box(center, size, rotation ?? Quaternion.Identity, color ?? DebugColors.White, lifetime);
    }

    public static void Box(Aabb box, Vector4? color = null, float lifetime = 0f)
    {
        if (Enabled) Lines.Box(box, color ?? DebugColors.White, lifetime);
    }

    public static void Capsule(Vector3 point0, Vector3 point1, float radius, Vector4? color = null, float lifetime = 0f)
    {
        if (Enabled) Lines.Capsule(point0, point1, radius, color ?? DebugColors.White, lifetime);
    }

    public static void Axes(Vector3 position, Quaternion? rotation = null, float size = 1f, float lifetime = 0f)
    {
        if (Enabled) Lines.Axes(position, rotation ?? Quaternion.Identity, size, lifetime);
    }

    public static void Frustum(in Matrix4x4 viewProjection, Vector4? color = null, float lifetime = 0f)
    {
        if (Enabled) Lines.Frustum(viewProjection, color ?? DebugColors.Cyan, lifetime);
    }

    /// <summary>The volume a camera sees on a render target of <paramref name="screenSize"/> pixels.</summary>
    public static void Frustum(Camera camera, Vector2 screenSize, Vector4? color = null, float lifetime = 0f) =>
        Frustum(camera.ViewProjection(screenSize), color, lifetime);
}
