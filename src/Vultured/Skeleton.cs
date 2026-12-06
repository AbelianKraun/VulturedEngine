using System.Numerics;

namespace Vultured;

/// <summary>
/// The joint hierarchy of one skin. <see cref="Evaluate"/> samples a clip on the CPU and writes
/// the matrices a skinning shader multiplies positions by (row-vector convention):
/// inverseBind * jointWorld, with joint worlds measured in the space of the hierarchy's root.
/// </summary>
public sealed class Skeleton
{
    private readonly Vector3[] _translation;
    private readonly Quaternion[] _rotation;
    private readonly Vector3[] _scale;
    private readonly int[] _parent;
    private readonly int[] _order;   // Joints and their ancestors, parents before children.
    private readonly int[] _joints;
    private readonly string[] _jointNames;
    private readonly int[] _jointByNode;
    private readonly Matrix4x4[] _inverseBind;
    private readonly Matrix4x4[] _world;

    public string Name { get; }
    public int JointCount => _joints.Length;
    public ReadOnlySpan<string> JointNames => _jointNames;

    public Skeleton(ImportedModel model, int skinIndex)
    {
        var skin = model.Skins[skinIndex];
        Name = skin.Name;
        var nodes = model.Nodes;
        _translation = [.. nodes.Select(n => n.Translation)];
        _rotation = [.. nodes.Select(n => n.Rotation)];
        _scale = [.. nodes.Select(n => n.Scale)];
        _parent = [.. nodes.Select(n => n.Parent)];
        _joints = [.. skin.Joints];
        _jointNames = [.. _joints.Select(j => nodes[j].Name)];
        _jointByNode = new int[nodes.Count];
        Array.Fill(_jointByNode, -1);
        for (var j = 0; j < _joints.Length; j++) _jointByNode[_joints[j]] = j;
        _inverseBind = [.. skin.InverseBindMatrices];
        _world = new Matrix4x4[nodes.Count];

        var needed = new HashSet<int>();
        foreach (var joint in _joints)
            for (var n = joint; n >= 0 && needed.Add(n); n = _parent[n]) { }
        _order = [.. needed.OrderBy(Depth)];
    }

    /// <summary>Index of the closest ancestor in the skin palette, or -1.</summary>
    public int GetJointParent(int joint)
    {
        for (var n = _parent[_joints[joint]]; n >= 0; n = _parent[n])
            if (_jointByNode[n] >= 0) return _jointByNode[n];
        return -1;
    }

    private int Depth(int node)
    {
        var depth = 0;
        for (; _parent[node] >= 0; node = _parent[node]) depth++;
        return depth;
    }

    /// <summary>Writes <see cref="JointCount"/> matrices. A null clip gives the rest pose.</summary>
    public void Evaluate(AnimationClip? clip, float time, Span<Matrix4x4> jointMatrices, bool loop = true)
    {
        SampleWorld(clip, time, loop, default);
        CopyJoints(jointMatrices, skinning: true);
    }

    /// <summary>Samples model-space joint transforms before applying the inverse bind matrices.</summary>
    public void EvaluateJointTransforms(AnimationClip? clip, float time, Span<Matrix4x4> transforms, bool loop = true)
    {
        SampleWorld(clip, time, loop, default);
        CopyJoints(transforms, skinning: false);
    }

    internal void EvaluateWithOverrides(AnimationClip? clip, float time, bool loop,
        ReadOnlySpan<Matrix4x4?> modelTransforms, Span<Matrix4x4> jointMatrices)
    {
        SampleWorld(clip, time, loop, modelTransforms);
        CopyJoints(jointMatrices, skinning: true);
    }

    private void SampleWorld(AnimationClip? clip, float time, bool loop, ReadOnlySpan<Matrix4x4?> modelTransforms)
    {
        var translation = (Vector3[])_translation.Clone();
        var rotation = (Quaternion[])_rotation.Clone();
        var scale = (Vector3[])_scale.Clone();
        if (clip is not null)
        {
            var t = clip.Wrap(time, loop);
            foreach (var channel in clip.Channels)
            {
                if ((uint)channel.TargetNode >= (uint)translation.Length || channel.Times.Length == 0) continue;
                switch (channel)
                {
                    case RotationChannel r: rotation[r.TargetNode] = r.Sample(t); break;
                    case VectorChannel { Path: AnimationPath.Translation } v: translation[v.TargetNode] = v.Sample(t); break;
                    case VectorChannel v: scale[v.TargetNode] = v.Sample(t); break;
                }
            }
        }

        foreach (var n in _order)
        {
            var joint = _jointByNode[n];
            if (!modelTransforms.IsEmpty && joint >= 0 && modelTransforms[joint] is { } transform)
            {
                _world[n] = transform;
                continue;
            }
            var local = Matrix4x4.CreateScale(scale[n])
                * Matrix4x4.CreateFromQuaternion(rotation[n])
                * Matrix4x4.CreateTranslation(translation[n]);
            _world[n] = _parent[n] < 0 ? local : local * _world[_parent[n]];
        }
    }

    private void CopyJoints(Span<Matrix4x4> matrices, bool skinning)
    {
        if (matrices.Length < _joints.Length)
            throw new ArgumentException("Not enough room for one matrix per joint.", nameof(matrices));
        for (var j = 0; j < _joints.Length; j++)
            matrices[j] = skinning ? _inverseBind[j] * _world[_joints[j]] : _world[_joints[j]];
    }
}
