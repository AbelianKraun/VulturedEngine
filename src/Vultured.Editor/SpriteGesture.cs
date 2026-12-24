using System.Numerics;

namespace Vultured.Editor;

/// <summary>
/// The edits of one sprite's rectangle: its sides, its turn and its pivot. Each call starts again from how the node was, so
/// a drag never adds up rounding. Points and offsets are in the scene's XY plane.
/// </summary>
internal sealed class SpriteGesture
{
    private readonly Node _node;
    private readonly LocalTransform _transform;
    private readonly NodeComponents _components;
    private readonly (Node Node, NodeComponents? Components, Vector3 Position)[] _children;
    private readonly (Vector2 Min, Vector2 Size) _box;

    /// <param name="box">The sprite's rectangle in the node's plane.</param>
    public SpriteGesture(Node node, (Vector2 Min, Vector2 Size) box)
    {
        (_node, _transform, _components, _box) = (node, LocalTransform.Read(node), node.Components!, box);
        _children = [.. node.Children.Where(child => !child.Transient).Select(child => (child, child.Components, child.Transform.Position))];
        Pivot = PivotAt(-box.Min / box.Size);
    }

    private SpriteSettings Sprite => _components.Sprite!;

    /// <summary>The nodes the edits write to, for the undo step.</summary>
    public Node[] Nodes => [_node, .. _children.Select(child => child.Node)];

    /// <summary>The pivot in use at the start, from (0, 0) at the lower left of the image to (1, 1).</summary>
    public Vector2 Pivot { get; }

    /// <summary>Whether dragging a side changes the sprite's size instead of the node's scale.</summary>
    public bool HasSize => Sprite.Mode != SpriteDrawMode.Simple;

    /// <summary>Puts the node back as it was.</summary>
    public void Cancel()
    {
        _transform.Write(_node);
        _node.Components = _components;
        foreach (var (child, _, position) in _children) child.Transform.Position = position;
    }

    /// <summary>
    /// Moves the side or corner (<paramref name="a"/>, <paramref name="b"/>) to a point of the plane, -1 being left or bottom
    /// and 1 right or top. The opposite side stays. A sliced or tiled sprite changes its size, a simple one its scale.
    /// </summary>
    public void Resize(int a, int b, Vector2 to)
    {
        Cancel();
        if (!Matrix4x4.Invert(_node.WorldMatrix, out var inverse)) return;
        var at = Vector3.Transform(new Vector3(to, _node.WorldMatrix.M43), inverse);
        var anchor = _box.Min + _box.Size * (new Vector2(1 - a, 1 - b) / 2);
        var factor = new Vector2(Factor(a, anchor.X, _box.Size.X, at.X), Factor(b, anchor.Y, _box.Size.Y, at.Y));
        if (!HasSize)
        {
            _node.Transform.Scale = _transform.Scale * new Vector3(factor, 1);
            Shift(anchor * _transform.Scale2 - anchor * _transform.Scale2 * factor);
            return;
        }
        var size = _box.Size * factor;
        _node.Components = _components with { Sprite = Sprite with { Size = size } };
        // The pivot is a fraction of the size, so the rectangle grows around it.
        var after = _box.Min * factor + size * (new Vector2(1 - a, 1 - b) / 2);
        Shift((anchor - after) * _transform.Scale2);

        static float Factor(int side, float anchor, float size, float to) => side == 0 ? 1 : MathF.Max(0.01f, side * (to - anchor) / size);
    }

    /// <summary>
    /// Moves the node to a point of its image, from (0, 0) at the lower left to (1, 1). The picture, the children, the 2D
    /// colliders and the outlines of the light and the shadow stay where they are.
    /// </summary>
    public void SetPivot(Vector2 pivot)
    {
        Cancel();
        var moved = PivotAt(pivot) - PivotAt(Pivot);
        var offset = moved * _box.Size;
        var components = _components with { Sprite = Sprite with { Pivot = pivot } };
        if (components.RigidBody2D is { } body) components = components with { RigidBody2D = body with { Colliders = [.. body.Colliders.Select(collider => collider with { Offset = collider.Offset - offset })] } };
        if (components.Light2D is { Type: Light2DType.Freeform } light) components = components with { Light2D = light with { Points = [.. light.Points.Select(point => point - offset)] } };
        if (components.ShadowCaster2D is { Shape: ShadowCaster2DShape.Polygon } caster) components = components with { ShadowCaster2D = caster with { Points = [.. caster.Points.Select(point => point - offset)] } };
        _node.Components = components;
        foreach (var (child, _, position) in _children) child.Transform.Position = position - new Vector3(offset, 0);
        Shift(offset * _transform.Scale2);
    }

    /// <summary>The pivot that puts the node at a point of the scene's plane.</summary>
    public Vector2 PivotTo(Vector2 point)
    {
        Cancel();
        if (!Matrix4x4.Invert(_node.WorldMatrix, out var inverse)) return Pivot;
        var local = Vector3.Transform(new Vector3(point, _node.WorldMatrix.M43), inverse);
        return PivotAt((new Vector2(local.X, local.Y) - _box.Min) / _box.Size);
    }

    /// <summary>Turns the node about its own origin.</summary>
    public void Rotate(float radians)
    {
        Cancel();
        new TransformGesture([_node], _node.WorldMatrix.Translation, Vector3.UnitZ, TransformTool.Rotate).Apply(radians);
    }

    /// <summary>Between a pivot of the image and a fraction of the drawn rectangle, which a flip mirrors. It is its own inverse.</summary>
    private Vector2 PivotAt(Vector2 fraction) => new(Sprite.FlipX ? 1 - fraction.X : fraction.X, Sprite.FlipY ? 1 - fraction.Y : fraction.Y);

    private void Shift(Vector2 offset) => _node.Transform.Position = _transform.Position + Vector3.Transform(new Vector3(offset, 0), _transform.Rotation);
}
