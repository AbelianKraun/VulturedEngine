using System.Numerics;

namespace Vultured.Splines;

/// <summary>How many copies of the module fill the stretch of curve.</summary>
public enum ModuleFit
{
    /// <summary>The nearest whole number of modules, each stretched or squeezed along the curve so they fill it exactly.</summary>
    Stretch,

    /// <summary>As many whole modules as fit at their natural length; the remainder of the curve stays empty.</summary>
    Repeat,
}

/// <summary>Settings for <see cref="SplineDeformer.Deform"/>.</summary>
public sealed record DeformOptions
{
    /// <summary>The module's own axis that runs along the curve. It need not be axis-aligned, but should be a unit vector.</summary>
    public Vector3 Forward { get; init; } = Vector3.UnitX;

    /// <summary>The module's own up. The remaining axis, Forward x Up, ends up to the right of the curve.</summary>
    public Vector3 Up { get; init; } = Vector3.UnitY;

    public ModuleFit Fit { get; init; } = ModuleFit.Stretch;

    /// <summary>Extent of one module along <see cref="Forward"/>; 0 measures it from the vertices.</summary>
    public float ModuleLength { get; init; }

    public float StartDistance { get; init; }

    /// <summary>Where to stop, in meters from the start of the curve; null means the end.</summary>
    public float? EndDistance { get; init; }

    /// <summary>Shifts the module from the curve: X to the right of the direction of travel, Y up.</summary>
    public Vector2 Offset { get; init; }

    /// <summary>Multiply the cross-section by the curve's per-point <see cref="SplinePoint.Scale"/>.</summary>
    public bool UseScale { get; init; } = true;

    /// <summary>Derive normals and tangents again from the bent triangles. Otherwise the module's own are rotated into the frame.</summary>
    public bool RecomputeNormals { get; init; } = true;
}

/// <summary>
/// Bends copies of a modelled piece (a guardrail section, a fence panel, a pipe) along a <see cref="Spline"/> into one mesh.
/// A vertex at distance <c>a</c> along the module and offset <c>(v, w)</c> from its axis lands at the curve's frame at that
/// distance plus <c>v</c> to the right and <c>w</c> up. The module needs enough vertices along its length to follow bends:
/// triangles stay straight between vertices.
/// </summary>
public static class SplineDeformer
{
    public static MeshData Deform(Spline spline, MeshData module, DeformOptions? options = null)
    {
        options ??= new DeformOptions();
        var result = new MeshData();
        if (module.Vertices.Count == 0 || spline.SegmentCount == 0) return result;

        var forward = Vector3.Normalize(options.Forward);
        var up = Vector3.Normalize(options.Up);
        var right = Vector3.Cross(forward, up);
        if (right.LengthSquared() < 1e-6f) throw new ArgumentException("Forward and Up must not be parallel.", nameof(options));
        right = Vector3.Normalize(right);

        float low = float.MaxValue, high = float.MinValue;
        foreach (var vertex in module.Vertices)
        {
            var a = Vector3.Dot(vertex.Position, forward);
            low = MathF.Min(low, a);
            high = MathF.Max(high, a);
        }
        var naturalLength = options.ModuleLength > 0 ? options.ModuleLength : high - low;
        if (naturalLength <= 1e-6f) throw new ArgumentException("The module has no extent along its forward axis.", nameof(module));

        var length = spline.Length;
        var start = Math.Clamp(options.StartDistance, 0, length);
        var end = Math.Clamp(options.EndDistance ?? length, start, length);
        var range = end - start;
        var count = options.Fit == ModuleFit.Stretch
            ? Math.Max(1, (int)MathF.Round(range / naturalLength))
            : (int)MathF.Floor(range / naturalLength + 1e-4f);
        if (count == 0 || range <= 1e-6f) return result;
        var step = options.Fit == ModuleFit.Stretch ? range / count : naturalLength;
        var stretch = step / naturalLength;

        var source = module.Vertices;
        for (var copy = 0; copy < count; copy++)
        {
            var first = (uint)result.Vertices.Count;
            var origin = start + copy * step;
            foreach (var vertex in source)
            {
                var p = vertex.Position;
                var distance = origin + (Vector3.Dot(p, forward) - low) * stretch;
                var frame = spline.GetFrameAtDistance(distance);
                var scale = options.UseScale ? frame.Scale : 1f;
                var sideways = Vector3.Dot(p, right) * scale + options.Offset.X * scale;
                var height = Vector3.Dot(p, up) * scale + options.Offset.Y * scale;
                var position = frame.Position + frame.Right * sideways + frame.Up * height;

                var normal = ToFrame(vertex.Normal, frame, forward, up, right);
                var tangent = ToFrame(new Vector3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z), frame, forward, up, right);
                result.Vertices.Add(vertex with { Position = position, Normal = normal, Tangent = new(tangent, vertex.Tangent.W) });
            }
            foreach (var index in module.Indices) result.Indices.Add(first + index);
        }

        if (options.RecomputeNormals)
        {
            result.ComputeNormals();
            result.ComputeTangents();
        }
        return result;
    }

    /// <summary>Re-expresses a module-space direction in the curve's frame (ignoring stretch, so it stays a direction).</summary>
    private static Vector3 ToFrame(Vector3 direction, SplineFrame frame, Vector3 forward, Vector3 up, Vector3 right)
    {
        var bent = frame.Tangent * Vector3.Dot(direction, forward) + frame.Up * Vector3.Dot(direction, up) + frame.Right * Vector3.Dot(direction, right);
        return bent.LengthSquared() > 1e-12f ? Vector3.Normalize(bent) : direction;
    }
}
