using System.Numerics;
using System.Text.Json;
using Vultured.Physics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private sealed record ColliderEdit(Guid Node, BodySettings Initial, Vector3 Scale, Quaternion Rotation, ColliderGizmoDrag Drag)
    {
        public bool Changed { get; set; }
    }

    private bool _showColliderHandles;
    private ColliderGizmoMode _colliderMode = ColliderGizmoMode.Resize;
    private ColliderEdit? _colliderEdit;
    private readonly List<DebugLine> _colliderLines = [];
    private readonly Dictionary<Guid, (MeshData Source, BodyShape Kind, Vector3 Scale, ColliderShape Shape, DebugLine[] Outline)> _colliderMeshes = [];

    private void DrawColliderTools()
    {
        EditorWidgets.Toggle("Collider gizmo", ref _showColliderHandles);
        if (_showColliderHandles) EnumCombo("Collider tool", ref _colliderMode);
    }

    private bool DrawCollider(Node node, Vector2 mouse, Vector2 windowSize, bool overView, bool handles)
    {
        if (node.Components?.Body is not { } settings) return false;
        if (!Matrix4x4.Decompose(node.WorldMatrix, out var scale, out var rotation, out var position)
            || MathF.Min(MathF.Abs(scale.X), MathF.Min(MathF.Abs(scale.Y), MathF.Abs(scale.Z))) < 0.0001f) return false;

        var source = node.MeshRenderer?.Mesh?.Source;
        ColliderShape shape;
        DebugLine[]? outline = null;
        if (settings.Shape is BodyShape.ConvexMesh or BodyShape.TriangleMesh)
        {
            if (source is null) return false;
            if (!_colliderMeshes.TryGetValue(node.Id, out var cached) || cached.Source != source || cached.Scale != scale || cached.Kind != settings.Shape)
            {
                var meshShape = PhysicsAuthoring.Shape(node, settings, scale, _ => source);
                cached = (source, settings.Shape, scale, meshShape, PhysicsDebugDraw.MeshOutline(meshShape));
                _colliderMeshes[node.Id] = cached;
            }
            shape = cached.Shape;
            outline = cached.Outline;
        }
        else shape = PhysicsAuthoring.Shape(node, settings, scale, _ => null);

        var localRotation = Quaternion.Normalize(settings.OffsetRotation);
        var center = position + Vector3.Transform(settings.Offset * scale, rotation);
        var orientation = rotation * localRotation;
        if (_showComponentGizmos || handles)
        {
            _colliderLines.Clear();
            PhysicsDebugDraw.AddShape(shape, center, orientation, _colliderLines, outline);
            foreach (var line in _colliderLines)
                DebugDraw.Line(line.From, line.To, ColliderColor);
        }
        if (!handles || !_showColliderHandles || !Editing) return false;

        var gizmo = new ColliderGizmo(_viewCamera, windowSize, shape, center, orientation, rotation, _colliderMode);
        var ray = _viewCamera.ScreenPointToRay(mouse, windowSize);
        var hover = overView ? gizmo.Pick(ray, 8 * Scale) : null;
        if (_colliderEdit is null && hover is { } handle && ImGui.IsMouseClicked(ImGuiMouseButton.Left)
            && gizmo.BeginDrag(handle, ray) is { } drag)
            _colliderEdit = new(node.Id, settings, scale, rotation, drag);

        if (_colliderEdit is { } edit && edit.Drag.TryDelta(ray, out var delta))
        {
            var updated = delta == 0 ? edit.Initial : DragCollider(edit, delta);
            if (updated != settings)
            {
                Try(() =>
                {
                    MutateNode($"Edit collider of {node.Name}", node,
                        () => node.Components = node.Components! with { Body = updated }, mergeUndo: edit.Changed);
                    edit.Changed = true;
                    UpdateColliderDraft(node, settings, updated);
                });
            }
        }
        gizmo.Draw(_colliderEdit?.Drag.Handle ?? hover);
        return _colliderEdit is not null;
    }

    private static BodySettings DragCollider(ColliderEdit edit, float delta)
    {
        var settings = edit.Initial;
        var drag = edit.Drag;
        if (drag.IsMove)
            return settings with { Offset = settings.Offset + drag.LocalTranslation(edit.Rotation, delta) / edit.Scale };
        if (drag.IsRotation)
            return settings with { OffsetRotation = drag.LocalRotation(edit.Rotation, settings.OffsetRotation, delta) };

        var extent = Vector3.Abs(edit.Scale);
        var radiusScale = PhysicsAuthoring.RadiusScale(settings.Shape, extent);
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

    private static BodySettings ResizeCapsule(BodySettings settings, ColliderGizmoDrag drag, float delta, float heightScale, float radiusScale)
    {
        // Use the effective capsule so the drag starts at the displayed end, even when radial scaling has collapsed it.
        var radius = settings.Radius * radiusScale;
        var capsule = new ColliderShape.Capsule(radius, MathF.Max(2 * radius, settings.Height * heightScale));
        var result = (ColliderShape.Capsule)drag.Resize(capsule, delta);
        if (result == capsule) return settings;
        var authoredRadius = MathF.Max(0.001f, result.Radius / radiusScale);
        return settings with { Radius = authoredRadius, Height = MathF.Max(2 * authoredRadius, result.Height / heightScale) };
    }

    private void UpdateColliderDraft(Node node, BodySettings previous, BodySettings updated)
    {
        if (_componentNode != node || _componentType?.Name != "body" || _componentDraft is not { } draft) return;
        if (previous.Offset != updated.Offset) draft["offset"] = JsonSerializer.SerializeToNode(updated.Offset, Workspace.Json);
        if (previous.OffsetRotation != updated.OffsetRotation) draft["offsetRotation"] = JsonSerializer.SerializeToNode(updated.OffsetRotation, Workspace.Json);
        if (previous.BoxSize != updated.BoxSize) draft["boxSize"] = JsonSerializer.SerializeToNode(updated.BoxSize, Workspace.Json);
        if (previous.Radius != updated.Radius) draft["radius"] = updated.Radius;
        if (previous.Height != updated.Height) draft["height"] = updated.Height;
    }
}
