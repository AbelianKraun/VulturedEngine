using System.Numerics;

namespace Vultured.Editor;

/// <summary>
/// The Scene View tools, as in Unity: View (Q) only navigates, Move (W), Rotate (E), Scale (R), Rect (T) resizes a
/// rectangle facing the camera, and Transform (Y) combines move, rotate and uniform scale.
/// </summary>
internal enum TransformTool { View, Move, Rotate, Scale, Rect, Transform }

internal readonly record struct LocalTransform(Vector3 Position, Quaternion Rotation, Vector3 Scale)
{
    /// <summary>The scale in the node's XY plane.</summary>
    public Vector2 Scale2 => new(Scale.X, Scale.Y);

    public static LocalTransform Read(Node node) => new(node.Transform.Position, node.Transform.Rotation, node.Transform.Scale);

    public void Write(Node node)
    {
        node.Transform.Position = Position;
        node.Transform.Rotation = Rotation;
        node.Transform.Scale = Scale;
    }
}

/// <summary>
/// One drag of a transform tool. It remembers where every target started, and each call sets the targets to the start
/// changed by the whole drag so far, so a drag never accumulates rounding and Escape returns to the start with
/// <c>Apply(0)</c>. All offsets, axes and rotations are in world space.
/// </summary>
internal sealed class TransformGesture
{
    private readonly record struct Target(Node Node, LocalTransform Local, Matrix4x4 World, Matrix4x4 InverseParent, Quaternion ParentRotation);

    private readonly Target[] _targets;
    private readonly Vector3 _pivot;
    private readonly Vector3 _axis;
    private readonly TransformTool _tool;

    /// <param name="axis">The axis <see cref="Apply"/> moves, rotates or scales along; zero scales uniformly.</param>
    public TransformGesture(IEnumerable<Node> nodes, Vector3 pivot, Vector3 axis, TransformTool tool)
    {
        _pivot = pivot;
        _axis = axis;
        _tool = tool;
        CurrentPivot = pivot;
        _targets = nodes.Select(node =>
        {
            if (!Matrix4x4.Invert(node.Parent?.WorldMatrix ?? Matrix4x4.Identity, out var inverse))
                throw new InvalidOperationException("The selected object's parent has a singular transform.");
            return new Target(node, LocalTransform.Read(node), node.WorldMatrix, inverse, WorldRotation(node.Parent));
        }).ToArray();
    }

    /// <summary>Where the drag has carried the pivot it started from, so the gizmo can follow the targets before the drag commits.</summary>
    public Vector3 CurrentPivot { get; private set; }

    /// <summary>Moves by <paramref name="amount"/> metres, rotates by that many radians or scales by 1 + amount along the gesture's axis.</summary>
    public bool Apply(float amount)
    {
        // Rotating and scaling turn about the pivot, so only a move carries it.
        if (amount == 0 || _tool != TransformTool.Move) CurrentPivot = _pivot;
        return amount == 0 ? Write(target => target.Local) : _tool switch
        {
            TransformTool.Rotate => Write(target => Rotated(target, Quaternion.CreateFromAxisAngle(_axis, amount))),
            TransformTool.Scale when _axis == Vector3.Zero => Write(target => Scaled(target, MathF.Max(0.01f, 1 + amount))),
            TransformTool.Scale => Write(target => Stretched(target, _pivot, _axis, MathF.Max(0.01f, 1 + amount))),
            _ => Translate(_axis * amount),
        };
    }

    /// <summary>Moves every target by <paramref name="offset"/> from where it started.</summary>
    public bool Translate(Vector3 offset)
    {
        CurrentPivot = _pivot + offset;
        return Write(target => Moved(target.Local, target, offset));
    }

    /// <summary>Turns the targets by <paramref name="rotation"/> about the pivot, then moves them by <paramref name="offset"/>.</summary>
    public bool Place(Vector3 offset, Quaternion rotation)
    {
        CurrentPivot = _pivot + offset;
        return Write(target => Moved(Rotated(target, rotation), target, offset));
    }

    /// <summary>
    /// Stretches the targets by <paramref name="factorA"/> along <paramref name="axisA"/> and <paramref name="factorB"/> along
    /// <paramref name="axisB"/>, two perpendicular axes, keeping <paramref name="anchor"/> in place: the Rect tool.
    /// </summary>
    public bool Stretch(Vector3 anchor, Vector3 axisA, float factorA, Vector3 axisB, float factorB)
    {
        CurrentPivot = StretchedPoint(StretchedPoint(_pivot, anchor, axisA, factorA), anchor, axisB, factorB);
        return Write(target =>
        {
            var once = Stretched(target, anchor, axisA, factorA);
            var stretched = target with { Local = once, World = WorldOf(target, once) };
            return Stretched(stretched, anchor, axisB, factorB);
        });
    }

    private bool Write(Func<Target, LocalTransform> next)
    {
        var changed = false;
        foreach (var target in _targets)
        {
            var value = next(target);
            if (value == LocalTransform.Read(target.Node)) continue;
            value.Write(target.Node);
            changed = true;
        }
        return changed;
    }

    private static LocalTransform Moved(LocalTransform local, Target target, Vector3 offset) =>
        local with { Position = local.Position + Vector3.TransformNormal(offset, target.InverseParent) };

    private LocalTransform Rotated(Target target, Quaternion rotation)
    {
        var offset = target.World.Translation - _pivot;
        return target.Local with
        {
            Position = Vector3.Transform(_pivot + Vector3.Transform(offset, rotation), target.InverseParent),
            Rotation = Quaternion.Normalize(Quaternion.Conjugate(target.ParentRotation) * rotation * target.ParentRotation * target.Local.Rotation),
        };
    }

    private LocalTransform Scaled(Target target, float factor) => target.Local with
    {
        Position = Vector3.Transform(_pivot + (target.World.Translation - _pivot) * factor, target.InverseParent),
        Scale = target.Local.Scale * factor,
    };

    private static LocalTransform Stretched(Target target, Vector3 anchor, Vector3 axis, float factor)
    {
        var scale = target.Local.Scale;
        // Project the world-space stretch onto each local axis; a rotated node keeps the diagonal part of it in its TRS.
        var basis = Matrix4x4.CreateFromQuaternion(target.ParentRotation * target.Local.Rotation);
        for (var index = 0; index < 3; index++)
        {
            var direction = new Vector3(basis[index, 0], basis[index, 1], basis[index, 2]);
            var alignment = Vector3.Dot(direction, axis);
            scale[index] *= 1 + (factor - 1) * alignment * alignment;
        }
        var moved = StretchedPoint(target.World.Translation, anchor, axis, factor);
        return target.Local with { Position = Vector3.Transform(moved, target.InverseParent), Scale = scale };
    }

    private static Vector3 StretchedPoint(Vector3 point, Vector3 anchor, Vector3 axis, float factor) =>
        point + axis * (Vector3.Dot(point - anchor, axis) * (factor - 1));

    private static Matrix4x4 WorldOf(Target target, LocalTransform local)
    {
        Matrix4x4.Invert(target.InverseParent, out var parent);
        return Matrix4x4.CreateScale(local.Scale) * Matrix4x4.CreateFromQuaternion(local.Rotation)
            * Matrix4x4.CreateTranslation(local.Position) * parent;
    }

    public static Quaternion WorldRotation(Node? node)
    {
        var rotation = Quaternion.Identity;
        for (; node is not null; node = node.Parent) rotation = node.Transform.Rotation * rotation;
        return Quaternion.Normalize(rotation);
    }

    /// <summary>Puts <paramref name="node"/> at a world position and rotation, keeping its local scale.</summary>
    public static void SetWorldPose(Node node, Vector3 position, Quaternion rotation)
    {
        var parent = node.Parent?.WorldMatrix ?? Matrix4x4.Identity;
        if (!Matrix4x4.Invert(parent, out var inverse))
            throw new InvalidOperationException("The node's parent has a singular transform.");
        node.Transform.Position = Vector3.Transform(position, inverse);
        node.Transform.Rotation = Quaternion.Normalize(Quaternion.Conjugate(WorldRotation(node.Parent)) * rotation);
    }

    /// <summary>The mean of the nodes' world positions.</summary>
    public static Vector3 Pivot(IReadOnlyCollection<Node> nodes)
    {
        var sum = Vector3.Zero;
        foreach (var node in nodes) sum += node.WorldMatrix.Translation;
        return sum / nodes.Count;
    }

    public static float Snap(float value, float step) => TransformSnapping.Increment(value, step);

    public static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis) =>
        MathF.Atan2(Vector3.Dot(axis, Vector3.Cross(from, to)), Vector3.Dot(from, to));

    public static bool InsideQuad(Vector2 point, ReadOnlySpan<Vector2> corners)
    {
        var sign = 0f;
        for (var index = 0; index < 4; index++)
        {
            var edge = corners[(index + 1) % 4] - corners[index];
            var cross = edge.X * (point.Y - corners[index].Y) - edge.Y * (point.X - corners[index].X);
            // Before the first pointer event, ImGui reports -FLT_MAX on both axes.
            if (!float.IsFinite(cross)) return false;
            if (cross == 0) continue;
            if (sign != 0 && (cross > 0) != (sign > 0)) return false;
            sign = cross;
        }
        return sign != 0;
    }

    public static float DistanceToSegment(Vector2 point, Vector2 start, Vector2 end)
    {
        var segment = end - start;
        if (segment.LengthSquared() < 0.0001f) return Vector2.Distance(point, start);
        var t = Math.Clamp(Vector2.Dot(point - start, segment) / segment.LengthSquared(), 0, 1);
        return Vector2.Distance(point, start + t * segment);
    }
}
