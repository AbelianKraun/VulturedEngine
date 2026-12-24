using System.Numerics;

namespace Vultured;

/// <summary>
/// The bones a <see cref="SpringBones"/> reads and turns: those of an Animator's model, or plain scene nodes. The local
/// transforms are the animated pose, without the swing of the frame before.
/// </summary>
internal abstract class SpringRig
{
    public abstract int Count { get; }
    public abstract string Name(int bone);
    /// <summary>The bone above, or -1 for one directly in the space of <see cref="ToWorld"/>.</summary>
    public abstract int Parent(int bone);
    /// <summary>Whether <paramref name="child"/> belongs to a chain through its parent, and is not a mesh that hangs there.</summary>
    public virtual bool Continues(int bone, int child) => true;
    /// <summary>Position in the space of <see cref="ToWorld"/> with the model at rest.</summary>
    public abstract Vector3 RestPosition(int bone);
    public abstract Quaternion RestRotation(int bone);

    public abstract Matrix4x4 ToWorld { get; }
    public abstract void Read(int bone, out Vector3 translation, out Quaternion rotation, out Vector3 scale);
    public abstract void Write(int bone, Quaternion rotation, Vector3? translation);
}

/// <summary>The bones of a model as its Animator and the constraints posed them.</summary>
internal sealed class PoseSpringRig(ModelInstance model) : SpringRig
{
    private readonly AnimationRig _rig = model.Rig;

    /// <summary>The pose being constrained, set for the length of a solve.</summary>
    public ConstrainedPose Pose { get; set; } = null!;

    public ModelInstance Model => model;
    public override int Count => _rig.Count;
    public override string Name(int bone) => _rig.Names[bone];
    public override int Parent(int bone) => _rig.Parents[bone];
    public override bool Continues(int bone, int child) => _rig.IsJoint(child) || !_rig.IsJoint(bone);
    public override Vector3 RestPosition(int bone) => _rig.RestPosition(bone);
    public override Quaternion RestRotation(int bone) => _rig.RestRotation(bone);
    public override Matrix4x4 ToWorld => Pose.ToWorld;

    public override void Read(int bone, out Vector3 translation, out Quaternion rotation, out Vector3 scale) =>
        (translation, rotation, scale) = (Pose.Local.Translation[bone], Pose.Local.Rotation[bone], Pose.Local.Scale[bone]);

    public override void Write(int bone, Quaternion rotation, Vector3? translation)
    {
        Pose.SetRotation(bone, rotation);
        if (translation is { } moved) Pose.SetPosition(bone, moved);
    }
}

/// <summary>
/// The swing on a node's transform. A node that still has what was written to it goes back to the transform it had before;
/// one that a script or tween moved since keeps the new one as its pose.
/// </summary>
internal sealed class NodeSwing
{
    public (Quaternion Own, Quaternion Written)? Turn;
    public (Vector3 Own, Vector3 Written)? Shift;

    public (Vector3 Position, Quaternion Rotation) Without(Transform transform) => (
        Shift is { } shift && transform.Position == shift.Written ? shift.Own : transform.Position,
        Turn is { } turn && transform.Rotation == turn.Written ? turn.Own : transform.Rotation);

    /// <summary>Puts the node back to where it was.</summary>
    public void Take(Transform transform)
    {
        if (Turn is null && Shift is null) return;
        var own = Without(transform);
        if (own.Position != transform.Position) transform.Position = own.Position;
        if (own.Rotation != transform.Rotation) transform.Rotation = own.Rotation;
        (Turn, Shift) = (null, null);
    }
}

/// <summary>The nodes below the component when no Animator moves them.</summary>
internal sealed class NodeSpringRig : SpringRig
{
    private struct Bone
    {
        public Node Node;
        public int Parent;
        public string Name;
        public Vector3 RestPosition;
        public Quaternion RestRotation;
    }

    private readonly Node _root;
    private readonly Bone[] _bones;

    public NodeSpringRig(Node root)
    {
        _root = root;
        var bones = new List<Bone>();
        Visit(root, -1);
        _bones = [.. bones];

        void Visit(Node node, int parent)
        {
            foreach (var child in node.Children)
            {
                var transform = child.Transform;
                var bone = new Bone { Node = child, Parent = parent, Name = child.Name, RestPosition = transform.Position, RestRotation = transform.Rotation };
                if (parent >= 0)
                {
                    var above = bones[parent];
                    // Scale matters only to the length of the last bone, and there the transform's own is close enough.
                    bone.RestPosition = above.RestPosition + Vector3.Transform(transform.Position * above.Node.Transform.Scale, above.RestRotation);
                    bone.RestRotation = Quaternion.Normalize(above.RestRotation * transform.Rotation);
                }
                bones.Add(bone);
                Visit(child, bones.Count - 1);
            }
        }
    }

    /// <summary>Whether the nodes below the component are still the ones this was made of.</summary>
    public bool Matches()
    {
        var index = 0;
        return Same(_root, -1) && index == _bones.Length;

        bool Same(Node node, int parent)
        {
            foreach (var child in node.Children)
            {
                if (index == _bones.Length) return false;
                ref var bone = ref _bones[index];
                if (bone.Node != child || bone.Parent != parent || bone.Name != child.Name) return false;
                if (!Same(child, index++)) return false;
            }
            return true;
        }
    }

    /// <summary>Puts the nodes back to where they were without the swing.</summary>
    public void Restore()
    {
        foreach (ref var bone in _bones.AsSpan()) bone.Node.Swing?.Take(bone.Node.Transform);
    }

    public Node NodeOf(int bone) => _bones[bone].Node;

    public override int Count => _bones.Length;
    public override string Name(int bone) => _bones[bone].Name;
    public override int Parent(int bone) => _bones[bone].Parent;
    public override Vector3 RestPosition(int bone) => _bones[bone].RestPosition;
    public override Quaternion RestRotation(int bone) => _bones[bone].RestRotation;
    public override Matrix4x4 ToWorld => _root.WorldMatrix;

    public override void Read(int bone, out Vector3 translation, out Quaternion rotation, out Vector3 scale)
    {
        var transform = _bones[bone].Node.Transform;
        (translation, rotation, scale) = (transform.Position, transform.Rotation, transform.Scale);
    }

    public override void Write(int bone, Quaternion rotation, Vector3? translation)
    {
        var node = _bones[bone].Node;
        var transform = node.Transform;
        var swing = node.Swing ??= new();
        var turned = transform.Rotation;
        transform.Rotation = rotation;
        swing.Turn = (turned, transform.Rotation);
        if (translation is not { } moved) return;
        var at = transform.Position;
        transform.Position = moved;
        swing.Shift = (at, transform.Position);
    }
}
