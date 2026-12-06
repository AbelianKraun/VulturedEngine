using System.Numerics;

namespace Vultured;

/// <summary>Planar reflection on a quad in the node's local XZ plane, facing +Y.</summary>
public sealed record MirrorPlane
{
    public bool Enabled { get; init; } = true;
    public float ResolutionScale { get; init; } = 0.5f;
    /// <summary>Minimum number of presented frames between captures.</summary>
    public int UpdateInterval { get; init; } = 1;
    public Vector3 Tint { get; init; } = Vector3.One;
    public Vector3 FallbackColor { get; init; } = new(0.035f, 0.045f, 0.055f);
    public float Roughness { get; init; }
    /// <summary>Distortion in normalized target coordinates, driven by the surface normal map.</summary>
    public float Distortion { get; init; }
    /// <summary>Reflection weight at normal incidence. The weight approaches one at grazing angles.</summary>
    public float Reflectivity { get; init; } = 0.92f;
}

internal static class PlanarReflection
{
    internal readonly record struct Candidate(int Index, float Area, float DistanceSquared, bool Due);

    internal static IEnumerable<int> Select(IEnumerable<Candidate> candidates, int budget) =>
        candidates.Where(c => c.Due && c.Area > 0)
            .OrderByDescending(c => c.Area).ThenBy(c => c.DistanceSquared).ThenBy(c => c.Index)
            .Take(budget).Select(c => c.Index);

    internal static bool TryPlane(Matrix4x4 world, out Plane plane)
    {
        var tangent = Vector3.TransformNormal(Vector3.UnitX, world);
        var bitangent = Vector3.TransformNormal(Vector3.UnitZ, world);
        var normal = Vector3.Cross(bitangent, tangent);
        var length = normal.Length();
        plane = default;
        if (!(length > 1e-8f) || !float.IsFinite(length)) return false;
        normal /= length;
        var offset = -Vector3.Dot(normal, world.Translation);
        if (!float.IsFinite(offset)) return false;
        plane = new Plane(normal, offset);
        return true;
    }

    internal static Camera Reflect(Camera source, Plane plane)
    {
        var reflection = Matrix4x4.CreateReflection(plane);
        return new Camera
        {
            Position = Vector3.Transform(source.Position, reflection),
            FieldOfView = source.FieldOfView,
            Projection = source.Projection,
            OrthographicSize = source.OrthographicSize,
            Near = source.Near,
            Far = source.Far,
            UseProjectionForLighting = source.UseProjectionForLighting,
            // Reflecting all three axes reverses winding. Reconstruct the right axis from
            // the reflected forward and up instead, and project samples in this same basis.
            ViewBasis = (Vector3.TransformNormal(source.Forward, reflection),
                Vector3.TransformNormal(source.Up, reflection)),
        };
    }

    /// <summary>Moves the Vulkan z=0 plane to the specified view-space plane.</summary>
    internal static bool TryOblique(Matrix4x4 projection, Plane keepPlane, out Matrix4x4 result)
    {
        result = projection;
        if (!Matrix4x4.Invert(projection, out var inverse)) return false;
        var plane = new Vector4(keepPlane.Normal, keepPlane.D);
        var clipPlane = Vector4.Transform(plane, Matrix4x4.Transpose(inverse));
        var corner = Vector4.Transform(new Vector4(MathF.CopySign(1, clipPlane.X),
            MathF.CopySign(1, clipPlane.Y), 1, 1), inverse);
        var scale = Vector4.Dot(plane, corner);
        if (!(scale > 1e-6f) || !float.IsFinite(scale)) return false;
        // Row vectors: clip-space z is the third column. The opposite far corner keeps z=w.
        plane /= scale;
        (result.M13, result.M23, result.M33, result.M43) = (plane.X, plane.Y, plane.Z, plane.W);
        return true;
    }

    internal static float ScreenArea(Aabb quad, Matrix4x4 localToClip)
    {
        // Clip the projected polygon before division, including when a corner crosses the eye.
        Span<Vector4> input = stackalloc Vector4[12];
        Span<Vector4> output = stackalloc Vector4[12];
        input[0] = Vector4.Transform(new Vector4(quad.Min.X, 0, quad.Min.Z, 1), localToClip);
        input[1] = Vector4.Transform(new Vector4(quad.Max.X, 0, quad.Min.Z, 1), localToClip);
        input[2] = Vector4.Transform(new Vector4(quad.Max.X, 0, quad.Max.Z, 1), localToClip);
        input[3] = Vector4.Transform(new Vector4(quad.Min.X, 0, quad.Max.Z, 1), localToClip);
        var count = 4;
        for (var edge = 0; edge < 6 && count > 0; edge++)
        {
            var written = 0;
            var previous = input[count - 1];
            var before = EdgeDistance(previous, edge);
            foreach (var vertex in input[..count])
            {
                var after = EdgeDistance(vertex, edge);
                if ((before >= 0) != (after >= 0))
                    output[written++] = Vector4.Lerp(previous, vertex, before / (before - after));
                if (after >= 0) output[written++] = vertex;
                previous = vertex;
                before = after;
            }
            var scratch = input;
            input = output;
            output = scratch;
            count = written;
        }

        var twiceArea = 0f;
        for (var i = 0; i < count; i++)
        {
            var a = input[i];
            var b = input[(i + 1) % count];
            if (a.W <= 0 || b.W <= 0) return 0;
            twiceArea += (a.X * b.Y - a.Y * b.X) / (a.W * b.W);
        }
        return MathF.Abs(twiceArea) / 8;
    }

    private static float EdgeDistance(Vector4 v, int edge) => edge switch
    {
        0 => v.W + v.X,
        1 => v.W - v.X,
        2 => v.W + v.Y,
        3 => v.W - v.Y,
        4 => v.Z,
        _ => v.W - v.Z,
    };
}
