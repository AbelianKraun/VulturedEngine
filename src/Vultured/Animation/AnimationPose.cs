using System.Numerics;

namespace Vultured;

/// <summary>The node hierarchy a model's clips animate: names, parents and the rest pose, indexed by glTF node.</summary>
internal sealed class AnimationRig
{
    public readonly string[] Names;
    public readonly int[] Parents;
    public readonly Vector3[] Translation;
    public readonly Quaternion[] Rotation;
    public readonly Vector3[] Scale;
    private readonly HashSet<int> _joints = [];

    public AnimationRig(ImportedModel model)
    {
        Names = [.. model.Nodes.Select(node => node.Name)];
        Parents = [.. model.Nodes.Select(node => node.Parent)];
        Translation = [.. model.Nodes.Select(node => node.Translation)];
        Rotation = [.. model.Nodes.Select(node => node.Rotation)];
        Scale = [.. model.Nodes.Select(node => node.Scale)];
        // The usual home of root motion: the joint above all others in the first skin.
        if (model.Skins.Count > 0)
        {
            var joints = model.Skins[0].Joints;
            RootBone = joints.FirstOrDefault(joint => !Ancestors(joint).Any(joints.Contains), -1);
        }
        _joints = [.. model.Skins.SelectMany(skin => skin.Joints)];
    }

    /// <summary>A rig over scene nodes alone, whose transforms are the rest pose.</summary>
    public AnimationRig(IReadOnlyDictionary<int, Node> nodes, int count)
    {
        Names = new string[count];
        Parents = new int[count];
        Translation = new Vector3[count];
        Rotation = new Quaternion[count];
        Scale = new Vector3[count];
        Array.Fill(Names, "");
        Array.Fill(Parents, -1);
        Array.Fill(Rotation, Quaternion.Identity);
        Array.Fill(Scale, Vector3.One);
        foreach (var (id, node) in nodes)
        {
            Names[id] = node.Name;
            Translation[id] = node.Transform.Position;
            Rotation[id] = node.Transform.Rotation;
            Scale[id] = node.Transform.Scale;
            foreach (var (other, parent) in nodes)
                if (parent == node.Parent) Parents[id] = other;
        }
    }

    public int Count => Names.Length;

    /// <summary>The topmost joint of the first skin, or -1 when the model has no skin.</summary>
    public int RootBone { get; } = -1;

    public int Find(string name) => Array.IndexOf(Names, name);

    /// <summary>Whether a skin follows <paramref name="node"/>.</summary>
    public bool IsJoint(int node) => _joints.Contains(node);

    /// <summary>The position of <paramref name="node"/> in the model's space with the model at rest.</summary>
    public Vector3 RestPosition(int node) => Vector3.Transform(Translation[node], ParentRest(node));

    /// <summary>The rotation of <paramref name="node"/> in the model's space with the model at rest.</summary>
    public Quaternion RestRotation(int node)
    {
        var rotation = Rotation[node];
        for (var parent = Parents[node]; parent >= 0; parent = Parents[parent]) rotation = Rotation[parent] * rotation;
        return Quaternion.Normalize(rotation);
    }

    /// <summary>The rest transform of <paramref name="node"/>'s parent in the model's space.</summary>
    public Matrix4x4 ParentRest(int node)
    {
        var world = Matrix4x4.Identity;
        foreach (var parent in Ancestors(node))
            world *= Matrix4x4.CreateScale(Scale[parent]) * Matrix4x4.CreateFromQuaternion(Rotation[parent])
                * Matrix4x4.CreateTranslation(Translation[parent]);
        return world;
    }

    private IEnumerable<int> Ancestors(int node)
    {
        for (var parent = Parents[node]; parent >= 0; parent = Parents[parent]) yield return parent;
    }
}

[Flags]
internal enum PoseParts : byte { None = 0, Translation = 1, Rotation = 2, Scale = 4 }

/// <summary>
/// The local transform of every node of a model, reused from frame to frame. <see cref="Animated"/> marks the parts a clip
/// wrote; the others hold the rest pose.
/// </summary>
internal sealed class AnimationPose
{
    private readonly Vector3[] _restTranslation;
    private readonly Quaternion[] _restRotation;
    private readonly Vector3[] _restScale;
    public readonly Vector3[] Translation;
    public readonly Quaternion[] Rotation;
    public readonly Vector3[] Scale;
    public readonly PoseParts[] Animated;

    public AnimationPose(AnimationRig rig)
    {
        _restTranslation = [.. rig.Translation];
        _restRotation = [.. rig.Rotation];
        _restScale = [.. rig.Scale];
        Translation = new Vector3[rig.Count];
        Rotation = new Quaternion[rig.Count];
        Scale = new Vector3[rig.Count];
        Animated = new PoseParts[rig.Count];
        Reset();
    }

    public void Reset()
    {
        _restTranslation.CopyTo(Translation, 0);
        _restRotation.CopyTo(Rotation, 0);
        _restScale.CopyTo(Scale, 0);
        Array.Clear(Animated);
    }

    /// <summary>Takes the values of another pose of the same rig. The rest pose stays this one's.</summary>
    public void CopyFrom(AnimationPose other)
    {
        other.Translation.CopyTo(Translation, 0);
        other.Rotation.CopyTo(Rotation, 0);
        other.Scale.CopyTo(Scale, 0);
        other.Animated.CopyTo(Animated, 0);
    }

    /// <summary>Takes the values between two poses of the same rig, <paramref name="amount"/> of the way from one to the other.</summary>
    public void Blend(AnimationPose from, AnimationPose to, float amount)
    {
        for (var node = 0; node < Translation.Length; node++)
        {
            var parts = from.Animated[node] | to.Animated[node];
            Animated[node] = parts;
            Translation[node] = (parts & PoseParts.Translation) == 0 ? to.Translation[node] : Vector3.Lerp(from.Translation[node], to.Translation[node], amount);
            Rotation[node] = (parts & PoseParts.Rotation) == 0 ? to.Rotation[node] : Quaternion.Lerp(from.Rotation[node], to.Rotation[node], amount);
            Scale[node] = (parts & PoseParts.Scale) == 0 ? to.Scale[node] : Vector3.Lerp(from.Scale[node], to.Scale[node], amount);
        }
    }

    /// <summary>Gives a node another rest transform than the rig's.</summary>
    public void SetRest(int node, Vector3 translation, Quaternion rotation, Vector3 scale)
    {
        (_restTranslation[node], _restRotation[node], _restScale[node]) = (translation, rotation, scale);
        (Translation[node], Rotation[node], Scale[node]) = (translation, rotation, scale);
    }

    /// <summary>Writes the values of <paramref name="clip"/> at <paramref name="time"/>, already wrapped into the clip.</summary>
    public void Sample(AnimationClip clip, float time)
    {
        var channels = clip.Channels;
        for (var index = 0; index < channels.Count; index++)
        {
            var channel = channels[index];
            var node = channel.TargetNode;
            if ((uint)node >= (uint)Translation.Length || channel.Times.Length == 0) continue;
            switch (channel)
            {
                case RotationChannel rotation:
                    Rotation[node] = rotation.Sample(time);
                    Animated[node] |= PoseParts.Rotation;
                    break;
                case VectorChannel { Path: AnimationPath.Translation } translation:
                    Translation[node] = translation.Sample(time);
                    Animated[node] |= PoseParts.Translation;
                    break;
                case VectorChannel scale:
                    Scale[node] = scale.Sample(time);
                    Animated[node] |= PoseParts.Scale;
                    break;
            }
        }
    }
}

/// <summary>
/// Adds up what the clips of one layer say about each node part, weighted, then lays the result over a pose. A part keeps
/// the total weight of the clips that animate it, so a clip without a channel for it leaves the pose below showing through.
/// </summary>
internal sealed class PoseBlend(int count)
{
    private readonly Vector3[] _translation = new Vector3[count];
    private readonly Quaternion[] _rotation = new Quaternion[count];
    private readonly Vector3[] _scale = new Vector3[count];
    private readonly float[] _translationWeight = new float[count];
    private readonly float[] _rotationWeight = new float[count];
    private readonly float[] _scaleWeight = new float[count];

    public void Clear()
    {
        Array.Clear(_translationWeight);
        Array.Clear(_rotationWeight);
        Array.Clear(_scaleWeight);
    }

    /// <summary>Adds <paramref name="clip"/> at <paramref name="time"/>, as its difference from <paramref name="reference"/> seconds when that is set.</summary>
    public void Add(AnimationClip clip, float time, float weight, float? reference, RootTrack? root)
    {
        var channels = clip.Channels;
        for (var index = 0; index < channels.Count; index++)
        {
            var channel = channels[index];
            var node = channel.TargetNode;
            if ((uint)node >= (uint)count || channel.Times.Length == 0 || root is not null && node == root.Bone && channel is not VectorChannel { Path: AnimationPath.Scale })
                continue;
            switch (channel)
            {
                case RotationChannel rotation:
                    var turn = rotation.Sample(time);
                    if (reference is { } from) turn = Quaternion.Normalize(Quaternion.Inverse(rotation.Sample(from)) * turn);
                    AddRotation(node, turn, weight);
                    break;
                case VectorChannel { Path: AnimationPath.Translation } translation:
                    AddVector(_translation, _translationWeight, node,
                        translation.Sample(time) - (reference is { } start ? translation.Sample(start) : Vector3.Zero), weight);
                    break;
                case VectorChannel scale:
                    AddVector(_scale, _scaleWeight, node, reference is { } first ? Ratio(scale.Sample(time), scale.Sample(first)) : scale.Sample(time), weight);
                    break;
            }
        }
        if (root is null || !root.Animates(clip)) return;
        var (position, orientation) = root.InPlace(clip, time);
        AddVector(_translation, _translationWeight, root.Bone, position, weight);
        AddRotation(root.Bone, orientation, weight);
    }

    /// <summary>Lays the sum over <paramref name="pose"/>, replacing it by weight or, when <paramref name="additive"/>, adding to it.</summary>
    public void Apply(AnimationPose pose, float weight, float[]? mask, bool additive)
    {
        for (var node = 0; node < count; node++)
        {
            var share = weight * (mask?[node] ?? 1);
            if (share <= 0) continue;
            if (share * _translationWeight[node] is > 0 and var move)
            {
                pose.Translation[node] = additive ? pose.Translation[node] + _translation[node] * move
                    : move >= 1 ? _translation[node] : Vector3.Lerp(pose.Translation[node], _translation[node], move);
                pose.Animated[node] |= PoseParts.Translation;
            }
            if (share * _rotationWeight[node] is > 0 and var turn)
            {
                pose.Rotation[node] = additive
                    ? Quaternion.Normalize(pose.Rotation[node] * Quaternion.Slerp(Quaternion.Identity, _rotation[node], turn))
                    : turn >= 1 ? _rotation[node] : Quaternion.Normalize(Quaternion.Slerp(pose.Rotation[node], _rotation[node], turn));
                pose.Animated[node] |= PoseParts.Rotation;
            }
            if (share * _scaleWeight[node] is > 0 and var size)
            {
                pose.Scale[node] = additive ? pose.Scale[node] * Vector3.Lerp(Vector3.One, _scale[node], size)
                    : size >= 1 ? _scale[node] : Vector3.Lerp(pose.Scale[node], _scale[node], size);
                pose.Animated[node] |= PoseParts.Scale;
            }
        }
    }

    // Each value joins the running average by its share of the weight so far, which for two rotations is their slerp.
    private static void AddVector(Vector3[] values, float[] weights, int node, Vector3 value, float weight)
    {
        var total = weights[node] + weight;
        values[node] = weights[node] == 0 ? value : Vector3.Lerp(values[node], value, weight / total);
        weights[node] = total;
    }

    private void AddRotation(int node, Quaternion value, float weight)
    {
        var total = _rotationWeight[node] + weight;
        _rotation[node] = _rotationWeight[node] == 0 ? value
            : Quaternion.Normalize(Quaternion.Slerp(_rotation[node], value, weight / total));
        _rotationWeight[node] = total;
    }

    private static Vector3 Ratio(Vector3 value, Vector3 reference) => new(
        reference.X == 0 ? 1 : value.X / reference.X, reference.Y == 0 ? 1 : value.Y / reference.Y, reference.Z == 0 ? 1 : value.Z / reference.Z);
}
