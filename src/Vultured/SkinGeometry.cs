using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

// The words skinning.comp reads: an ordinary Vertex, then its joints and weights.
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct SkinSourceVertex(Vertex Vertex, uint J0, uint J1, uint J2, uint J3, Vector4 Weights);

internal sealed class SkinGeometry(GpuBuffer source, SkinBounds bounds, int vertexCount)
{
    public GpuBuffer Source { get; } = source;
    public SkinBounds Bounds { get; } = bounds;
    public int VertexCount { get; } = vertexCount;

    public static SkinGeometry Upload(GraphicsDevice gd, ReadOnlySpan<Vertex> vertices, ReadOnlySpan<SkinWeights> weights)
    {
        var source = Pack(vertices, weights);
        var bounds = new SkinBounds(source);
        var buffer = GpuBuffer.CreateWithData<SkinSourceVertex>(gd, source, BufferUsageFlags.StorageBufferBit, "Skin bind vertices");
        return new SkinGeometry(buffer, bounds, vertices.Length);
    }

    internal static SkinSourceVertex[] Pack(ReadOnlySpan<Vertex> vertices, ReadOnlySpan<SkinWeights> weights)
    {
        if (vertices.IsEmpty || weights.Length != vertices.Length)
            throw new ArgumentException("Skinning requires one set of influences per vertex.", nameof(weights));

        var packed = new SkinSourceVertex[vertices.Length];
        for (var i = 0; i < vertices.Length; i++)
        {
            var skin = weights[i];
            var w = skin.Weights;
            var sum = Vector4.Dot(w, Vector4.One);
            if (!float.IsFinite(sum) || sum <= 0 || Vector4.Min(w, Vector4.Zero) != Vector4.Zero)
                throw new ArgumentException($"Vertex {i} needs finite, non-negative skin weights with a positive sum.", nameof(weights));
            w /= sum;
            // The shader reads all four entries, even for zero weights.
            packed[i] = new SkinSourceVertex(vertices[i], Joint(skin.J0, w.X), Joint(skin.J1, w.Y),
                Joint(skin.J2, w.Z), Joint(skin.J3, w.W), w);
        }
        return packed;

        static uint Joint(ushort index, float weight)
        {
            if (weight == 0) return 0;
            if (index >= SkinPose.MaxJoints)
                throw new ArgumentOutOfRangeException(nameof(weights), $"Joint {index} exceeds the GPU skin joint limit.");
            return index;
        }
    }
}

internal sealed class SkinBounds
{
    private readonly (int Joint, BoundingSphere Sphere)[] _spheres;
    public int RequiredJoints { get; }

    public SkinBounds(ReadOnlySpan<SkinSourceVertex> vertices)
    {
        Span<Vector3> min = stackalloc Vector3[SkinPose.MaxJoints];
        Span<Vector3> max = stackalloc Vector3[SkinPose.MaxJoints];
        min.Fill(new Vector3(float.PositiveInfinity));
        max.Fill(new Vector3(float.NegativeInfinity));
        Span<uint> joints = stackalloc uint[4];
        foreach (ref readonly var vertex in vertices)
        {
            joints[0] = vertex.J0;
            joints[1] = vertex.J1;
            joints[2] = vertex.J2;
            joints[3] = vertex.J3;
            for (var slot = 0; slot < joints.Length; slot++)
            {
                if (vertex.Weights[slot] <= 0) continue;
                var joint = (int)joints[slot];
                min[joint] = Vector3.Min(min[joint], vertex.Vertex.Position);
                max[joint] = Vector3.Max(max[joint], vertex.Vertex.Position);
            }
        }

        var spheres = new List<(int, BoundingSphere)>();
        for (var joint = 0; joint < min.Length; joint++)
        {
            if (min[joint].X > max[joint].X) continue;
            var center = (min[joint] + max[joint]) * 0.5f;
            var extent = Vector3.Max(max[joint] - center, center - min[joint]);
            spheres.Add((joint, new BoundingSphere(center, extent.Length())));
            RequiredJoints = joint + 1;
        }
        _spheres = [.. spheres];
    }

    public BoundingSphere Evaluate(ReadOnlySpan<Matrix4x4> joints, in Matrix4x4 model)
    {
        var box = Box(joints, model);
        var radius = box.Extents.Length();
        return new BoundingSphere(box.Center, radius + 1e-5f * (1 + radius + box.Center.Length()));
    }

    /// <summary>The box around the vertices in a pose, with the model placed by <paramref name="model"/>.</summary>
    public Aabb Box(ReadOnlySpan<Matrix4x4> joints, in Matrix4x4 model)
    {
        if (joints.Length < RequiredJoints)
            throw new ArgumentException($"The mesh needs at least {RequiredJoints} joints.", nameof(joints));

        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        // A skinned position is a convex combination of points enclosed by the transformed spheres.
        // Use the axis extents of each transformed sphere so scale and shear both remain conservative.
        foreach (var (joint, sphere) in _spheres)
        {
            var matrix = joints[joint] * model;
            var center = Vector3.Transform(sphere.Center, matrix);
            var extent = sphere.Radius * new Vector3(
                new Vector3(matrix.M11, matrix.M21, matrix.M31).Length(),
                new Vector3(matrix.M12, matrix.M22, matrix.M32).Length(),
                new Vector3(matrix.M13, matrix.M23, matrix.M33).Length());
            min = Vector3.Min(min, center - extent);
            max = Vector3.Max(max, center + extent);
        }
        return new(min, max);
    }
}
