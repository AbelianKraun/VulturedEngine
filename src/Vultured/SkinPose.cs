using System.Numerics;

namespace Vultured;

/// <summary>A sampled skeleton pose. Use one per independently animated instance.</summary>
public sealed class SkinPose
{
    public const int MaxJoints = 256;

    private readonly Skeleton _skeleton;
    private readonly Matrix4x4[] _matrices;

    /// <summary>Inverse-bind times joint transform, in the model's space.</summary>
    public ReadOnlySpan<Matrix4x4> JointMatrices => _matrices;
    public Skeleton Skeleton => _skeleton;
    internal long Version { get; private set; }

    public SkinPose(Skeleton skeleton)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(skeleton.JointCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(skeleton.JointCount, MaxJoints);
        _skeleton = skeleton;
        _matrices = new Matrix4x4[skeleton.JointCount];
        Sample(null, 0);
    }

    /// <summary>Samples a clip at a time in seconds. A null clip restores the bind hierarchy's default pose.</summary>
    public void Sample(AnimationClip? clip, float time, bool loop = true)
    {
        Span<Matrix4x4> next = stackalloc Matrix4x4[_matrices.Length];
        _skeleton.Evaluate(clip, time, next, loop);
        Apply(next);
    }

    internal void Sample(AnimationPose pose)
    {
        Span<Matrix4x4> next = stackalloc Matrix4x4[_matrices.Length];
        _skeleton.Evaluate(pose, next);
        Apply(next);
    }

    internal void Sample(AnimationClip? clip, float time, bool loop, ReadOnlySpan<Matrix4x4?> modelTransforms)
    {
        Span<Matrix4x4> next = stackalloc Matrix4x4[_matrices.Length];
        _skeleton.EvaluateWithOverrides(clip, time, loop, modelTransforms, next);
        Apply(next);
    }

    private void Apply(ReadOnlySpan<Matrix4x4> next)
    {
        if (next.SequenceEqual(_matrices)) return;
        next.CopyTo(_matrices);
        Version++;
    }
}
