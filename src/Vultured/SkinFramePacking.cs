using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vultured;

/// <summary>A mesh in a pose and a shape of its own: what the frame makes one set of vertices for.</summary>
internal readonly record struct DeformedMesh(Mesh Mesh, SkinPose? Skin, MorphState? Morph);

/// <summary>A target of a job as the shader reads it: where its offsets start, the vertices they move and the weight.</summary>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
internal readonly record struct MorphEntry(uint Offset, uint First, uint Count, float Weight);

/// <summary>Assigns each used pose one palette slice, each used shape its targets and each deformed mesh one output slice.</summary>
internal sealed class SkinFramePacking(ulong outputAlignment)
{
    internal readonly record struct Job(int PaletteStart, ulong VertexOffset, int MorphStart = 0, int MorphCount = 0);

    private readonly Dictionary<SkinPose, int> _poses = [];
    private readonly Dictionary<DeformedMesh, Job> _jobs = [];
    // The joint of the meshes without a skin.
    private int _still = -1;
    public IReadOnlyDictionary<DeformedMesh, Job> Jobs => _jobs;
    public int JointCount { get; private set; }
    public int MorphCount { get; private set; }
    public ulong OutputSize { get; private set; }

    public void Clear()
    {
        _poses.Clear();
        _jobs.Clear();
        _still = -1;
        JointCount = 0;
        MorphCount = 0;
        OutputSize = 0;
    }

    public void Add(in RenderItem item)
    {
        if (!item.IsDeformed) return;
        var key = item.Deformed;
        if (_jobs.ContainsKey(key)) return;
        if (item.Skin is null && _still < 0) _still = JointCount++;
        var paletteStart = item.Skin is { } pose ? AddPose(pose) : _still;
        var offset = (OutputSize + outputAlignment - 1) & ~(outputAlignment - 1);
        OutputSize = offset + (ulong)item.Mesh.VertexCount * (uint)Unsafe.SizeOf<Vertex>();
        _jobs.Add(key, new Job(paletteStart, offset, MorphCount, item.Morph?.Active.Length ?? 0));
        MorphCount += item.Morph?.Active.Length ?? 0;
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
        if (_still >= 0) destination[_still] = Matrix4x4.Identity;
    }

    public void WriteMorphs(Span<MorphEntry> destination)
    {
        foreach (var (key, job) in _jobs)
        {
            if (key.Morph is not { } morph) continue;
            var next = job.MorphStart;
            foreach (var (target, weight) in morph.Active)
            {
                var (first, count) = morph.Geometry.Range(target);
                destination[next++] = new((uint)morph.Geometry.Offset(target), (uint)first, (uint)count, weight);
            }
        }
    }

    public ulong OutputOffset(in RenderItem item) => _jobs[item.Deformed].VertexOffset;
}
