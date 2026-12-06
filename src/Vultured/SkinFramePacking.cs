using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vultured;

/// <summary>Assigns each used pose one palette slice and each used mesh/pose pair one output slice.</summary>
internal sealed class SkinFramePacking(ulong outputAlignment)
{
    internal readonly record struct Job(int PaletteStart, ulong VertexOffset);

    private readonly Dictionary<SkinPose, int> _poses = [];
    private readonly Dictionary<(Mesh Mesh, SkinPose Pose), Job> _jobs = [];
    public IReadOnlyDictionary<(Mesh Mesh, SkinPose Pose), Job> Jobs => _jobs;
    public int JointCount { get; private set; }
    public ulong OutputSize { get; private set; }

    public void Clear()
    {
        _poses.Clear();
        _jobs.Clear();
        JointCount = 0;
        OutputSize = 0;
    }

    public void Add(in RenderItem item)
    {
        if (item.Skin is not { } pose) return;
        var key = (item.Mesh, pose);
        if (_jobs.ContainsKey(key)) return;
        var geometry = item.Mesh.Skin!;
        var paletteStart = AddPose(pose);
        var offset = (OutputSize + outputAlignment - 1) & ~(outputAlignment - 1);
        OutputSize = offset + (ulong)geometry.VertexCount * (uint)Unsafe.SizeOf<Vertex>();
        _jobs.Add(key, new Job(paletteStart, offset));
    }

    internal int AddPose(SkinPose pose)
    {
        if (_poses.TryGetValue(pose, out var start)) return start;
        start = JointCount;
        JointCount = checked(JointCount + pose.JointMatrices.Length);
        _poses.Add(pose, start);
        return start;
    }

    public void WritePalettes(Span<Matrix4x4> destination)
    {
        // A System.Numerics row is a GLSL column, so the bytes already represent the GLSL matrix.
        foreach (var (pose, start) in _poses)
            pose.JointMatrices.CopyTo(destination[start..]);
    }

    public ulong OutputOffset(in RenderItem item) => _jobs[(item.Mesh, item.Skin!)].VertexOffset;
}
