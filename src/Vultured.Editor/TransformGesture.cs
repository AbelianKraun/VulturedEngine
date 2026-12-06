using System.Numerics;

namespace Vultured.Editor;

internal enum TransformTool { Move, Rotate, Scale }

internal readonly record struct LocalTransform(Vector3 Position, Quaternion Rotation, Vector3 Scale)
{
    public static LocalTransform Read(Node node) => new(node.Transform.Position, node.Transform.Rotation, node.Transform.Scale);

    public void Write(Node node)
    {
        node.Transform.Position = Position;
        node.Transform.Rotation = Rotation;
        node.Transform.Scale = Scale;
    }
}

internal sealed class TransformGesture
{
    private readonly (Node Node, LocalTransform Local, Matrix4x4 World, Matrix4x4 InverseParent,
        Quaternion ParentRotation)[] _targets;
    private readonly Vector3 _pivot;
    private readonly Vector3 _axis;
    private readonly TransformTool _tool;

    public TransformGesture(IEnumerable<Node> nodes, Vector3 pivot, Vector3 axis, TransformTool tool)
    {
        _pivot = pivot;
        _axis = axis;
        _tool = tool;
        _targets = nodes.Select(node =>
        {
            if (!Matrix4x4.Invert(node.Parent?.WorldMatrix ?? Matrix4x4.Identity, out var inverse))
                throw new InvalidOperationException("The selected object's parent has a singular transform.");
            return (node, LocalTransform.Read(node), node.WorldMatrix, inverse, WorldRotation(node.Parent));
        }).ToArray();
    }

    public bool Apply(float amount)
    {
        var changed = false;
        foreach (var (node, local, world, inverseParent, parentRotation) in _targets)
        {
            var next = local;
            if (amount != 0)
            {
                var offset = world.Translation - _pivot;
                switch (_tool)
                {
                    case TransformTool.Move:
                        next = local with { Position = local.Position + Vector3.TransformNormal(_axis * amount, inverseParent) };
                        break;
                    case TransformTool.Rotate:
                        var rotation = Quaternion.CreateFromAxisAngle(_axis, amount);
                        next = local with
                        {
                            Position = WorldPosition(Vector3.Transform(offset, rotation), inverseParent),
                            Rotation = Quaternion.Normalize(Quaternion.Conjugate(parentRotation) * rotation * parentRotation * local.Rotation),
                        };
                        break;
                    case TransformTool.Scale:
                        var factor = MathF.Max(0.01f, 1 + amount);
                        var scale = local.Scale;
                        // Project each scaled world-space basis vector back onto its local axis.
                        // A rotated node can store the diagonal part of this stretch in its TRS.
                        var basis = Matrix4x4.CreateFromQuaternion(parentRotation * local.Rotation);
                        for (var index = 0; index < 3; index++)
                        {
                            var direction = new Vector3(basis[index, 0], basis[index, 1], basis[index, 2]);
                            var alignment = Vector3.Dot(direction, _axis);
                            scale[index] *= 1 + (factor - 1) * alignment * alignment;
                        }
                        next = local with { Position = WorldPosition(Stretch(offset, factor), inverseParent), Scale = scale };
                        break;
                }
            }
            if (next == LocalTransform.Read(node)) continue;
            next.Write(node);
            changed = true;
        }
        return changed;
    }

    private Vector3 WorldPosition(Vector3 offset, Matrix4x4 inverseParent) =>
        Vector3.Transform(_pivot + offset, inverseParent);

    private Vector3 Stretch(Vector3 vector, float factor) =>
        vector + _axis * (Vector3.Dot(vector, _axis) * (factor - 1));

    public static Quaternion WorldRotation(Node? node)
    {
        var rotation = Quaternion.Identity;
        for (; node is not null; node = node.Parent) rotation = node.Transform.Rotation * rotation;
        return Quaternion.Normalize(rotation);
    }

    public static Vector3 Pivot(IReadOnlyCollection<Node> nodes)
    {
        var sum = Vector3.Zero;
        foreach (var node in nodes) sum += node.WorldMatrix.Translation;
        return sum / nodes.Count;
    }

    public static float Snap(float value, float step) => MathF.Round(value / step) * step;

    public static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis) =>
        MathF.Atan2(Vector3.Dot(axis, Vector3.Cross(from, to)), Vector3.Dot(from, to));

    public static float DistanceToSegment(Vector2 point, Vector2 start, Vector2 end)
    {
        var segment = end - start;
        if (segment.LengthSquared() < 0.0001f) return Vector2.Distance(point, start);
        var t = Math.Clamp(Vector2.Dot(point - start, segment) / segment.LengthSquared(), 0, 1);
        return Vector2.Distance(point, start + t * segment);
    }
}
