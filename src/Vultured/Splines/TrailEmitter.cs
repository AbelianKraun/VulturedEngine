using System.Numerics;
using Vultured.Animation;

namespace Vultured.Splines;

/// <summary>How the ribbon of a <see cref="TrailEmitter"/> turns its face.</summary>
public enum TrailOrientation
{
    /// <summary>Always faces the camera, like a billboard stretched along the path (sparks, tracers).</summary>
    CameraFacing,

    /// <summary>Lies flat, facing <see cref="TrailEmitter.Up"/> (skid marks, wakes, light streaks on the ground).</summary>
    FixedUp,
}

/// <summary>One vertex of the ribbon: position, linear RGBA colour, and UV (U across 0..1, V along the trail).</summary>
public readonly record struct TrailVertex(Vector3 Position, Vector4 Color, Vector2 TexCoord);

/// <summary>
/// Builds a ribbon behind a moving point. Call <see cref="Update"/> every frame with the point's position, then
/// <see cref="Build"/> to fill <see cref="Vertices"/> and <see cref="Indices"/> (reused between calls, so a frame costs no
/// allocation once they have grown). Width and colour follow the age of each sample: 0 at the newest end, 1 at
/// <see cref="MaxAge"/>. Add the emitter to <see cref="Scene.Trails"/> to draw it. Not thread-safe.
/// </summary>
public sealed class TrailEmitter
{
    private readonly List<(Vector3 Position, float Age)> _samples = [];
    private Vector3 _head;
    private bool _hasHead;
    private readonly List<(Vector3 Position, float Age, float Distance)> _ribbon = [];
    private const float MinSpacing = 1e-5f;
    internal const int MaxCornerSubdivisions = 8;

    /// <summary>A new sample is kept once the point has moved this far from the last kept one.</summary>
    public float MinDistance { get; set; } = 0.1f;

    /// <summary>Seconds a sample lives.</summary>
    public float MaxAge { get; set; } = 1f;

    /// <summary>Most samples kept; the oldest go first.</summary>
    public int MaxPoints { get; set; } = 256;

    /// <summary>Longest trail in meters, measured along the path; 0 means no limit.</summary>
    public float MaxLength { get; set; }

    /// <summary>Full ribbon width in meters at curve value 1.</summary>
    public float Width { get; set; } = 0.2f;

    /// <summary>Multiplier on <see cref="Width"/> over age 0..1; null means constant.</summary>
    public AnimationCurve? WidthCurve { get; set; }

    /// <summary>Colour over age 0..1; null means opaque white.</summary>
    public ColorGradient? Color { get; set; }

    public TrailOrientation Orientation { get; set; } = TrailOrientation.CameraFacing;

    /// <summary>The ribbon's face for <see cref="TrailOrientation.FixedUp"/>.</summary>
    public Vector3 Up { get; set; } = Vector3.UnitY;

    /// <summary>Meters of trail per repeat of the texture along V; 0 or less stretches one repeat over the whole trail.</summary>
    public float MetersPerV { get; set; } = 1f;

    /// <summary>Extra sections per segment next to a sharp corner, from 0 to 8. Zero leaves the polyline unchanged.</summary>
    public int CornerSubdivisions { get; set; }

    /// <summary>Minimum turn in radians for subdividing the two adjacent segments.</summary>
    public float CornerAngle { get; set; } = MathF.PI / 6;

    public ParticleBlend Blend { get; set; } = ParticleBlend.Alpha;

    /// <summary>
    /// Image drawn along the ribbon (U across, V along), such as one from <c>App.LoadTexture</c> or a <see cref="DynamicTexture"/>,
    /// on desktop and in the browser. Null, or a disposed texture, draws plain white tinted by <see cref="Color"/>.
    /// </summary>
    public Texture? Texture { get; set; }

    /// <summary>The image the desktop and web trail passes draw: <see cref="Texture"/>, or null for white once it is disposed.</summary>
    internal Texture? DrawnTexture => Texture is { IsDisposed: false } texture ? texture : null;

    /// <summary>Depth fade distance in world units. Zero disables soft intersection with opaque geometry.</summary>
    public float SoftnessDistance { get; set; }

    public List<TrailVertex> Vertices { get; } = [];
    public List<uint> Indices { get; } = [];

    /// <summary>Kept samples, not counting the live end at the tracked point.</summary>
    public int SampleCount => _samples.Count;

    public void Clear()
    {
        _samples.Clear();
        _hasHead = false;
        Vertices.Clear();
        Indices.Clear();
    }

    /// <summary>Ages the samples, drops the expired ones, and keeps <paramref name="position"/> as the new live end of the trail.</summary>
    public void Update(float deltaSeconds, Vector3 position)
    {
        for (var i = 0; i < _samples.Count; i++) _samples[i] = (_samples[i].Position, _samples[i].Age + deltaSeconds);
        var expired = 0;
        while (expired < _samples.Count && _samples[expired].Age > MaxAge) expired++;
        _samples.RemoveRange(0, expired);

        _head = position;
        _hasHead = true;
        if (_samples.Count == 0 || Vector3.Distance(_samples[^1].Position, position) >= MathF.Max(MinDistance, MinSpacing))
            _samples.Add((position, 0));
        var maxPoints = Math.Max(0, MaxPoints);
        if (_samples.Count > maxPoints) _samples.RemoveRange(0, _samples.Count - maxPoints);
        if (MaxLength > 0) TrimToLength();
    }

    /// <summary>
    /// Fills <see cref="Vertices"/> (two per sample, left and right) and <see cref="Indices"/> (two triangles per pair of
    /// samples, counter-clockwise from the face side). Returns the vertex count; nothing is produced with fewer than two samples.
    /// </summary>
    public int Build(Vector3 cameraPosition) => Build(cameraPosition, null);

    internal int Build(Vector3 cameraPosition, Vector3? orthographicNormal)
    {
        Vertices.Clear();
        Indices.Clear();
        if (!_hasHead) return 0;

        // Oldest first; the live end is added when it has moved off the newest kept sample.
        var count = _samples.Count;
        var addHead = count > 0 && Vector3.Distance(_samples[^1].Position, _head) > MinSpacing;
        var sampleCount = count + (addHead ? 1 : 0);
        if (sampleCount < 2) return 0;

        BuildCenterline(sampleCount);
        var total = _ribbon.Count;
        var length = _ribbon[^1].Distance;
        var maxAge = MathF.Max(MaxAge, 1e-6f);

        var previousSide = Vector3.Zero;
        for (var i = 0; i < total; i++)
        {
            var (position, sampleAge, distance) = _ribbon[i];
            var tangent = _ribbon[Math.Min(i + 1, total - 1)].Position - _ribbon[Math.Max(i - 1, 0)].Position;
            tangent = tangent.LengthSquared() > 1e-12f ? Vector3.Normalize(tangent) : -Vector3.UnitZ;

            var toViewer = Orientation == TrailOrientation.CameraFacing ? orthographicNormal ?? (cameraPosition - position) : Up;
            var side = Vector3.Cross(tangent, toViewer);
            if (side.LengthSquared() < 1e-10f) side = previousSide - Vector3.Dot(previousSide, tangent) * tangent;
            if (side.LengthSquared() < 1e-10f)
                side = Vector3.Cross(tangent, MathF.Abs(tangent.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            side = Vector3.Normalize(side);
            if (Vector3.Dot(side, previousSide) < 0) side = -side;
            previousSide = side;

            var age = Math.Clamp(sampleAge / maxAge, 0, 1);
            var half = MathF.Max(0, Width * 0.5f * (WidthCurve?.Evaluate(age) ?? 1f));
            var color = Color?.Evaluate(age) ?? Vector4.One;
            var along = length - distance;
            var v = MetersPerV > 0 ? along / MetersPerV : length > 0 ? along / length : 0;
            Vertices.Add(new TrailVertex(position - side * half, color, new Vector2(0, v)));
            Vertices.Add(new TrailVertex(position + side * half, color, new Vector2(1, v)));
        }

        for (var i = 0; i + 1 < total; i++)
        {
            var leftOld = (uint)(2 * i);
            Indices.AddRange((ReadOnlySpan<uint>)[leftOld, leftOld + 1, leftOld + 2, leftOld + 1, leftOld + 3, leftOld + 2]);
        }
        return Vertices.Count;
    }

    private (Vector3 Position, float Age) Sample(int index) => index < _samples.Count ? _samples[index] : (_head, 0);

    private void BuildCenterline(int count)
    {
        _ribbon.Clear();
        var steps = Math.Clamp(CornerSubdivisions, 0, MaxCornerSubdivisions) + 1;
        var turnCos = MathF.Cos(Math.Clamp(CornerAngle, 0, MathF.PI));
        var first = Sample(0);
        _ribbon.Add((first.Position, first.Age, 0));
        for (var i = 0; i < count - 1; i++)
        {
            var (start, startAge) = Sample(i);
            var (end, endAge) = Sample(i + 1);
            var before = i > 0 ? Sample(i - 1).Position : 2 * start - end;
            var after = i + 2 < count ? Sample(i + 2).Position : 2 * end - start;
            var chord = Vector3.Normalize(end - start);
            if (steps > 1 && (Vector3.Dot(Vector3.Normalize(start - before), chord) < turnCos ||
                              Vector3.Dot(chord, Vector3.Normalize(after - end)) < turnCos))
            {
                var cubic = Spline.CatmullRom(before, start, end, after);
                for (var j = 1; j < steps; j++)
                {
                    var t = (float)j / steps;
                    AppendSection(cubic.Evaluate(t), float.Lerp(startAge, endAge, t));
                }
            }
            AppendSection(end, endAge);
        }
    }

    private void AppendSection(Vector3 position, float age)
    {
        var previous = _ribbon[^1];
        _ribbon.Add((position, age, previous.Distance + Vector3.Distance(previous.Position, position)));
    }

    private void TrimToLength()
    {
        var length = 0f;
        for (var i = _samples.Count - 1; i > 0; i--)
        {
            length += Vector3.Distance(_samples[i].Position, _samples[i - 1].Position);
            if (length > MaxLength)
            {
                _samples.RemoveRange(0, i - 1);
                return;
            }
        }
    }
}
