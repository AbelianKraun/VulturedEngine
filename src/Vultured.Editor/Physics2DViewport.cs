using System.Numerics;
using System.Runtime.CompilerServices;
using ImGuiNET;
using Vultured.Physics2D;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private static readonly Vector4 ContactColor = new(1, 0.42f, 0.38f, 1);
    private readonly List<DebugLine2D> _physicsLines = [];
    private readonly ConditionalWeakTable<Node, TilemapShapes> _tileShapes = [];

    /// <summary>The 2D bodies over everything: as authored while editing, and as they run in Play, with their joints and contacts.</summary>
    private void DrawPhysics2D(ImDrawListPtr draw, Vector2 min, Vector2 size)
    {
        if (!_sceneViewState.Physics2D) return;
        _physicsLines.Clear();
        if (_play is { } play) play.DrawPhysics2D(_physicsLines);
        else
            foreach (var node in SceneEditing.Traverse(_editScene.Root))
            {
                if (node.Runtime.Tilemap is null && node.Components?.RigidBody2D is null || !node.VisibleInHierarchy) continue;
                if (node.Runtime.Tilemap is { } map) AddTiles(node, map);
                if (node.Components?.RigidBody2D is { } body && Placement2D.TryRead(node, out var place))
                    foreach (var collider in body.Colliders)
                    {
                        var shape = collider.ToShape(place.Scale);
                        if (shape.Problem is not null) continue;
                        var (offset, angle) = collider.Place(place.Scale);
                        PhysicsDebugDraw2D.AddShape(shape, place.Pose.Apply(offset), place.Pose.Q.Angle + angle, _physicsLines);
                    }
            }
        foreach (var line in _physicsLines) DebugDraw.OverlayLine(new(line.From, 0), new(line.To, 0), ColliderColor);
        if (_play is null) return;
        foreach (var (point, normal) in _play.Contacts2D())
        {
            var (at, tip) = (_viewCamera.WorldToScreenPoint(new(point, 0), size), _viewCamera.WorldToScreenPoint(new(point + normal, 0), size));
            if (!at.InDepthRange) continue;
            var along = tip.Position - at.Position;
            draw.AddCircleFilled(min + at.Position, 3 * Scale, Color(ContactColor));
            if (along.LengthSquared() > 0.01f) draw.AddLine(min + at.Position, min + at.Position + Vector2.Normalize(along) * 14 * Scale, Color(ContactColor), 1.5f * Scale);
        }
    }

    /// <summary>The joined solid tiles of a map, as its body has them in Play.</summary>
    private void AddTiles(Node node, Tilemap map)
    {
        var shapes = _tileShapes.GetValue(node, _ => new());
        shapes.Update(map);
        var world = node.WorldMatrix;
        foreach (var chunk in shapes.Chunks)
            foreach (var piece in shapes.Pieces(chunk))
            {
                var corners = piece.Outline(map.Settings.CellSize);
                for (var index = 0; index < corners.Length; index++) _physicsLines.Add(new(Place(corners[index]), Place(corners[(index + 1) % corners.Length])));
            }

        Vector2 Place(Vector2 corner)
        {
            var at = Vector3.Transform(new Vector3(corner, 0), world);
            return new(at.X, at.Y);
        }
    }
}
