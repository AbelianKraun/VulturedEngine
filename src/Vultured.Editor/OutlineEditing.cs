using System.Numerics;

namespace Vultured.Editor;

internal enum OutlineAction { Move, Insert, Delete, Set }

/// <summary>Edits the corners of a 2D collider, a freeform 2D light or a shadow caster by number, as the handles in the scene view do with the mouse.</summary>
internal static class OutlineEditing
{
    /// <summary>The corners a component of <paramref name="node"/> has, in the node's units.</summary>
    /// <param name="component">rigidBody2D, light2D or shadowCaster2D.</param>
    public static Vector2[] Points(Node node, string component, int collider = 0) => component switch
    {
        "rigidBody2D" => Collider(node, collider) is { Shape: Collider2DShape.Polygon or Collider2DShape.Edge } shape ? shape.Outline
            : throw new ArgumentException("Only a Polygon or Edge collider has points. Change the others with component_set."),
        "light2D" => Light2DEditing.Points(node, component) ?? throw new ArgumentException($"'{node.Name}' has no 2D light of type Freeform."),
        "shadowCaster2D" => Light2DEditing.Points(node, component) ?? throw new ArgumentException($"'{node.Name}' has no Shadow caster 2D with the shape Polygon."),
        _ => throw new ArgumentException("The component is rigidBody2D, light2D or shadowCaster2D."),
    };

    /// <summary>Changes the outline and returns it. Nothing changes when the result is not a valid one.</summary>
    public static Vector2[] Edit(Node node, string component, int collider, OutlineAction action, int index, Vector2[] values)
    {
        var points = Points(node, component, collider);
        if (action != OutlineAction.Set && (index < 0 || index >= points.Length + (action == OutlineAction.Insert ? 1 : 0)))
            throw new ArgumentException($"There is no point {index}. The outline has {points.Length}.");
        if (action is OutlineAction.Move or OutlineAction.Insert && values.Length != 1) throw new ArgumentException($"{action} needs one point.");
        Vector2[] next = action switch
        {
            OutlineAction.Move => Light2DEditing.Drag(points, (index, false), values[0]),
            OutlineAction.Insert => Light2DEditing.Drag(points, (index, true), values[0]),
            OutlineAction.Delete => Light2DEditing.Without(points, index),
            _ => values,
        };
        if (component == "rigidBody2D")
        {
            var body = node.Components!.RigidBody2D!;
            var changed = body.Colliders[collider] with { Points = next };
            if (next.Length == 0 || changed.Problem is not null) throw new ArgumentException(next.Length == 0 ? "The collider needs its points." : changed.Problem);
            node.Components = node.Components with { RigidBody2D = body with { Colliders = [.. body.Colliders[..collider], changed, .. body.Colliders[(collider + 1)..]] } };
            return next;
        }
        if (next.Length < 3 || next.Length > Light2DEditing.MaxPoints(component))
            throw new ArgumentException($"The outline has from 3 to {Light2DEditing.MaxPoints(component)} points.");
        var before = node.Components;
        Light2DEditing.SetPoints(node, component, next);
        try
        {
            node.Components!.Light2D?.Validate();
            node.Components.ShadowCaster2D?.Validate();
        }
        catch
        {
            node.Components = before;
            throw;
        }
        return next;
    }

    private static Collider2DSettings Collider(Node node, int index) => node.Components?.RigidBody2D is not { } body
        ? throw new ArgumentException($"'{node.Name}' has no Rigid body 2D.")
        : index >= 0 && index < body.Colliders.Length ? body.Colliders[index]
        : throw new ArgumentException($"The body has {body.Colliders.Length} collider(s), counted from 0.");
}
