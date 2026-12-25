using System.Numerics;
using Vultured.Physics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    /// <param name="Undo">Takes the drag back when it is not in the edit history.</param>
    private sealed record ColliderEdit(Guid Node, int Part, ColliderSettings Initial, Vector3 Scale, Quaternion Rotation, ColliderGizmoDrag Drag, Action? Undo)
    {
        public bool Changed { get; set; }
    }

    private bool _showColliderHandles;
    private ColliderGizmoMode _colliderMode = ColliderGizmoMode.Resize;
    private ColliderEdit? _colliderEdit;
    private readonly List<DebugLine> _colliderLines = [];
    /// <summary>The outline of a mesh collider, in the space of its node; of convex pieces, one for each hull.</summary>
    private sealed record ColliderOutline(MeshData Source, BodyShape Kind, ConvexDecompositionSettings? Decomposition, Vector3 Scale, ColliderShape Shape, DebugLine[][] Pieces);

    // By node, then by the place of the shape in its Colliders component.
    private readonly Dictionary<Guid, Dictionary<int, ColliderOutline>> _colliderMeshes = [];

    /// <summary>The shape with the handles: its place in the node's Colliders component, or -1 for the one of the Body component.</summary>
    private int _colliderPart = -1;

    /// <summary>The shapes that the components of a node describe itself.</summary>
    private static (int Part, ColliderSettings Settings)[] NodeColliders(Node node)
    {
        var own = node.Components?.Body is { Shape: not BodyShape.None } body ? new[] { (-1, ColliderSettings.Of(body)) } : [];
        return [.. own, .. (node.Components?.Colliders?.Shapes ?? []).Select((shape, index) => (index, shape))];
    }

    private int ActiveCollider((int Part, ColliderSettings Settings)[] shapes) =>
        shapes.Any(shape => shape.Part == _colliderPart) || shapes.Length == 0 ? _colliderPart : shapes[0].Part;

    private static void SetCollider(Node node, int part, ColliderSettings settings) => node.Components = part < 0
        ? node.Components! with { Body = settings.To(node.Components.Body!) }
        : node.Components! with { Colliders = new() { Shapes = [.. node.Components.Colliders!.Shapes.Select((shape, index) => index == part ? settings : shape)] } };

    private bool DrawCollider(Node node, Vector2 mouse, Vector2 windowSize, bool overView, bool handles)
    {
        var shapes = NodeColliders(node);
        if (shapes.Length == 0 || !Matrix4x4.Decompose(node.WorldMatrix, out var scale, out var rotation, out var position)
            || MathF.Min(MathF.Abs(scale.X), MathF.Min(MathF.Abs(scale.Y), MathF.Abs(scale.Z))) < 0.0001f) return false;

        var active = ActiveCollider(shapes);
        var captured = false;
        foreach (var (part, settings) in shapes)
        {
            DebugLine[][]? pieces = null;
            ColliderShape shape;
            if (settings.Shape is BodyShape.ConvexMesh or BodyShape.TriangleMesh or BodyShape.ConvexPieces)
            {
                if (MeshCollider(node, part, settings, scale) is not { } mesh) continue;
                (shape, pieces) = (mesh.Shape, mesh.Pieces);
            }
            else shape = ColliderGeometry.Shape(node, settings, scale, static _ => null, ConvexDecomposition.Cached);
            var center = position + Vector3.Transform(settings.Offset * scale, rotation);
            var orientation = rotation * Quaternion.Normalize(settings.OffsetRotation);
            var held = handles && part == active;
            if (_showComponentGizmos || handles)
                for (var piece = 0; piece < (pieces?.Length ?? 1); piece++)
                {
                    _colliderLines.Clear();
                    PhysicsDebugDraw.AddShape(shape, center, orientation, _colliderLines, pieces?[piece]);
                    var color = settings.Shape == BodyShape.ConvexPieces && _colorHulls ? HullColor(piece) : ColliderColor;
                    if (!settings.Enabled) color.W = 0.2f;
                    else if (handles && !held) color.W = 0.5f;
                    foreach (var line in _colliderLines) DebugDraw.Line(line.From, line.To, color);
                }
            if (held && _showColliderHandles && Editing)
                captured = DrawColliderHandles(node, part, settings, shape, (scale, rotation), center, orientation, mouse, windowSize, overView, (edited, merge) =>
                    MutateNode($"Edit collider of {node.Name}", node, () => SetCollider(node, part, edited), mergeUndo: merge));
        }
        return captured;
    }

    private bool DrawColliderHandles(Node node, int part, ColliderSettings settings, ColliderShape shape, (Vector3 Scale, Quaternion Rotation) pose,
        Vector3 center, Quaternion orientation, Vector2 mouse, Vector2 windowSize, bool overView, Action<ColliderSettings, bool> write, Action? undo = null)
    {
        var gizmo = new ColliderGizmo(_viewCamera, windowSize, shape, center, orientation, pose.Rotation, _colliderMode);
        var ray = _viewCamera.ScreenPointToRay(mouse, windowSize);
        var hover = overView ? gizmo.Pick(ray, 8 * Scale) : null;
        if (_colliderEdit is null && hover is { } handle && ImGui.IsMouseClicked(ImGuiMouseButton.Left)
            && gizmo.BeginDrag(handle, ray) is { } drag)
            _colliderEdit = new(node.Id, part, settings, pose.Scale, pose.Rotation, drag, undo);

        if (_colliderEdit is { } edit && edit.Part == part && edit.Drag.TryDelta(ray, out var delta))
        {
            var updated = delta == 0 ? edit.Initial : DragCollider(edit, delta);
            if (updated != settings)
            {
                Try(() =>
                {
                    write(updated, edit.Changed);
                    edit.Changed = true;
                });
            }
        }
        gizmo.Draw(_colliderEdit?.Drag.Handle ?? hover);
        return _colliderEdit is not null;
    }

    /// <summary>Esc ends the drag of a collider, hitbox, ragdoll, outline, spline or cable handle and takes back what it changed.</summary>
    private void CancelHandleDrag()
    {
        if (!ImGui.IsKeyPressed(ImGuiKey.Escape, repeat: false)) return;
        if (_colliderEdit is { Changed: true, Undo: { } undo }) undo();
        else _cancelEdit |= _colliderEdit?.Changed == true || _collider2DEdit?.Changed == true || _outlineDrag?.Changed == true
            || _splineDrag?.Changed == true || _cableDrag?.Changed == true;
        DropHandles();
    }

    /// <summary>The outline of a mesh collider, or null without a mesh and while a mesh is being split.</summary>
    private ColliderOutline? MeshCollider(Node node, int part, ColliderSettings settings, Vector3 scale)
    {
        if (node.MeshRenderer?.Mesh?.Source is not { } source) return null;
        if (!_colliderMeshes.TryGetValue(node.Id, out var outlines)) _colliderMeshes[node.Id] = outlines = [];
        if (outlines.TryGetValue(part, out var cached) && cached.Source == source && cached.Scale == scale && cached.Kind == settings.Shape
            && cached.Decomposition == settings.Decomposition) return cached;
        IReadOnlyList<MeshData> hulls = [];
        if (settings.Shape == BodyShape.ConvexPieces)
        {
            // While a change of the settings is worked out, the hulls of the last ones stay.
            if (Hulls(source, settings.Decomposition) is not { } split) return cached is { Kind: BodyShape.ConvexPieces } && cached.Source == source && cached.Scale == scale ? cached : null;
            hulls = split;
        }
        var shape = ColliderGeometry.Shape(node, settings, scale, _ => source, (_, _) => hulls);
        return outlines[part] = new(source, settings.Shape, settings.Decomposition, scale, shape,
            shape is ColliderShape.ConvexPieces pieces ? [.. pieces.Hulls.Select(PhysicsDebugDraw.HullOutline)] : [PhysicsDebugDraw.MeshOutline(shape)]);
    }

    private static ColliderSettings DragCollider(ColliderEdit edit, float delta)
    {
        var settings = edit.Initial;
        var drag = edit.Drag;
        if (drag.IsMove)
            return settings with { Offset = settings.Offset + drag.LocalTranslation(edit.Rotation, delta) / edit.Scale };
        if (drag.IsRotation)
            return settings with { OffsetRotation = drag.LocalRotation(edit.Rotation, settings.OffsetRotation, delta) };

        var extent = Vector3.Abs(edit.Scale);
        var radiusScale = ColliderFit.RadiusScale(settings.Shape, extent);
        return settings.Shape switch
        {
            BodyShape.Box => settings with
            {
                BoxSize = ((ColliderShape.Box)drag.Resize(new ColliderShape.Box(settings.BoxSize),
                    delta / extent[(int)(drag.Handle - ColliderGizmoHandle.ExtentX)])).Size,
            },
            BodyShape.Sphere => settings with
            {
                Radius = ((ColliderShape.Sphere)drag.Resize(new ColliderShape.Sphere(settings.Radius), delta / radiusScale)).Radius,
            },
            BodyShape.Capsule => ResizeCapsule(settings, drag, delta, extent.Y, radiusScale),
            _ => settings,
        };
    }

    private static ColliderSettings ResizeCapsule(ColliderSettings settings, ColliderGizmoDrag drag, float delta, float heightScale, float radiusScale)
    {
        // Use the effective capsule so the drag starts at the displayed end, even when radial scaling has collapsed it.
        var radius = settings.Radius * radiusScale;
        var capsule = new ColliderShape.Capsule(radius, MathF.Max(2 * radius, settings.Height * heightScale));
        var result = (ColliderShape.Capsule)drag.Resize(capsule, delta);
        if (result == capsule) return settings;
        var authoredRadius = MathF.Max(0.001f, result.Radius / radiusScale);
        return settings with { Radius = authoredRadius, Height = MathF.Max(2 * authoredRadius, result.Height / heightScale) };
    }

}
