using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;
using Vultured.Physics;
using Vultured.Physics2D;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    /// <param name="Grab">From the handle to where the pointer took it.</param>
    private sealed record Collider2DEdit(Guid Node, int Collider, Collider2DHandle Handle, Vector2 Grab, RigidBody2DSettings Initial)
    {
        public bool Changed { get; set; }
    }

    private Collider2DEdit? _collider2DEdit;
    private readonly List<DebugLine2D> _collider2DLines = [];

    /// <summary>Ends the drags of handles and the tile stroke in the scene view, which hold values of the scene as it was.</summary>
    private void DropHandles() => (_colliderEdit, _collider2DEdit, _outlineDrag, _tileStroke) = (null, null, null, null);

    private static bool HasCollider(Node? node) => node?.Components is { Body: not null } or { Colliders: not null } or { RigidBody2D: not null };

    /// <summary>The Rigid body 2D, Character 2D and Joint 2D fields that need more than their type.</summary>
    private bool DrawPhysics2DField(ComponentType type, string name, JsonObject settings)
    {
        switch (name)
        {
            case "layer":
                var layer = settings[name]!.GetValue<int>();
                if (SelectLayer("Collision layer", Layers, ref layer)) settings[name] = layer;
                return true;
            case "colliders":
                DrawColliders2D(settings);
                return true;
            case "bodyA" or "bodyB":
                var id = settings[name]?.GetValue<string>();
                var bodies = Scene.AuthoredNodes(_editScene.Root).Where(node => node.Components?.RigidBody2D is not null);
                var none = name == "bodyA" ? "This node, or the world" : "World";
                var chosen = id is null ? none : Guid.TryParse(id, out var body) && bodies.FirstOrDefault(node => node.Id == body) is { } found ? found.Name : "Missing body";
                if (!EditorWidgets.BeginCombo(ComponentEditing.FieldLabel(type, name), chosen)) return true;
                if (EditorWidgets.SelectionRow(none, id is null)) settings[name] = null;
                foreach (var each in bodies)
                    if (EditorWidgets.SelectionRow($"{each.Name}##{each.Id}", id == each.Id.ToString())) settings[name] = each.Id.ToString();
                ImGui.EndCombo();
                return true;
            case "lower" or "upper" or "motorSpeed" or "maxMotorForce":
                var value = settings[name]!.GetValue<float>();
                if (EditorWidgets.DragFloat($"{ComponentEditing.FieldLabel(name)} ({ComponentEditing.Joint2DUnit(name, settings["kind"]!.GetValue<string>())})###{name}",
                    ref value, 0.05f)) settings[name] = value;
                return true;
            default:
                return false;
        }
    }

    private void DrawColliders2D(JsonObject settings)
    {
        var colliders = settings["colliders"].Deserialize<Collider2DSettings[]>(Workspace.Json)!;
        if (!EditorWidgets.TreeSection(EditorIcon.Atom, $"Colliders ({colliders.Length})###colliders")) return;
        var next = colliders;
        for (var index = 0; index < colliders.Length; index++)
        {
            ImGui.PushID(index);
            if (EditorWidgets.TreeSection(EditorIcon.Square, $"{index}. {ComponentEditing.FieldLabel(colliders[index].Shape.ToString())}###collider"))
            {
                if (DrawCollider2DSettings(colliders[index]) is var edited && edited != colliders[index])
                    next = [.. colliders[..index], edited, .. colliders[(index + 1)..]];
                if (colliders.Length > 1 && EditorWidgets.Action("Remove collider", EditorTone.Danger)) next = [.. colliders[..index], .. colliders[(index + 1)..]];
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (EditorWidgets.Action("Add collider")) next = [.. colliders, new()];
        if (next != colliders) WriteArray(settings, "colliders", next);
        ImGui.TreePop();
    }

    private Collider2DSettings DrawCollider2DSettings(Collider2DSettings collider)
    {
        var shape = collider.Shape;
        // Points of one shape rarely fit another, so the next one starts from its own.
        if (EnumCombo("Shape", ref shape)) collider = collider with { Shape = shape, Points = null };
        var size = collider.Size;
        if (shape == Collider2DShape.Box && EditorWidgets.DragFloat2("Size (m)", ref size, 0.02f)) collider = collider with { Size = Vector2.Max(size, new(0.001f)) };
        var radius = collider.Radius;
        if (shape is Collider2DShape.Circle or Collider2DShape.Capsule && EditorWidgets.DragFloat("Radius (m)", ref radius, 0.01f))
        {
            radius = MathF.Max(0.001f, radius);
            collider = collider with { Radius = radius, Height = shape == Collider2DShape.Capsule ? MathF.Max(collider.Height, 2 * radius) : collider.Height };
        }
        var height = collider.Height;
        if (shape == Collider2DShape.Capsule && EditorWidgets.DragFloat("Height (m)", ref height, 0.02f)) collider = collider with { Height = MathF.Max(height, 2 * collider.Radius) };
        if (shape is Collider2DShape.Polygon or Collider2DShape.Edge) collider = DrawPoints2D(collider);
        var loop = collider.Loop;
        if (shape == Collider2DShape.Edge && EditorWidgets.CheckProperty("Closed", ref loop) && (!loop || collider.Outline.Length > 2)) collider = collider with { Loop = loop };
        var offset = collider.Offset;
        if (EditorWidgets.DragFloat2("Offset (m)", ref offset, 0.02f)) collider = collider with { Offset = offset };
        var angle = collider.Angle;
        if (shape != Collider2DShape.Circle && EditorWidgets.DragFloat("Angle (°)", ref angle, 0.5f)) collider = collider with { Angle = angle };
        var trigger = collider.IsTrigger;
        if (EditorWidgets.CheckProperty("Trigger", ref trigger)) collider = collider with { IsTrigger = trigger };
        if (trigger) return collider;
        var surface = collider.Surface;
        if (PickSurface(ref surface)) collider = collider with { Surface = surface };
        var (friction, bounce, oneWay) = (collider.Friction, collider.Bounce, collider.OneWay);
        if (EditorWidgets.DragFloat("Friction", ref friction, 0.01f)) collider = collider with { Friction = MathF.Max(0, friction) };
        if (EditorWidgets.DragFloat("Bounce", ref bounce, 0.01f)) collider = collider with { Bounce = Math.Clamp(bounce, 0, 1) };
        if (EditorWidgets.CheckProperty("One-way platform", ref oneWay)) collider = collider with { OneWay = oneWay };
        return collider;
    }

    private static Collider2DSettings DrawPoints2D(Collider2DSettings collider)
    {
        var points = collider.Outline;
        if (!EditorWidgets.TreeSection(EditorIcon.Spline, $"Points ({points.Length})###points")) return collider;
        for (var index = 0; index < points.Length; index++)
        {
            ImGui.PushID(index);
            var point = points[index];
            if (EditorWidgets.DragFloat2($"Point {index}", ref point, 0.02f))
                collider = collider with { Points = [.. points[..index], point, .. points[(index + 1)..]] };
            ImGui.PopID();
        }
        ImGui.TextWrapped("With the collider gizmo on, drag the points in the scene view. The small ones between them add a point; Ctrl+click removes one.");
        ImGui.TreePop();
        return collider;
    }

    /// <summary>The outlines of a node's 2D colliders, and with <paramref name="handles"/> the points that change them.</summary>
    /// <returns>Whether a handle is held.</returns>
    private bool DrawColliders2D(Node node, ImDrawListPtr draw, Vector2 origin, Vector2 mouse, Vector2 windowSize, bool overView, bool handles)
    {
        if (node.Components?.RigidBody2D is not { } settings || !Placement2D.TryRead(node, out var place)) return false;
        var depth = node.WorldMatrix.M43;
        if (_showComponentGizmos || handles)
        {
            _collider2DLines.Clear();
            foreach (var collider in settings.Colliders)
            {
                var shape = collider.ToShape(place.Scale);
                if (shape.Problem is not null) continue;
                var (offset, angle) = collider.Place(place.Scale);
                PhysicsDebugDraw2D.AddShape(shape, place.Pose.Apply(offset), place.Pose.Q.Angle + angle, _collider2DLines);
            }
            foreach (var line in _collider2DLines) DebugDraw.OverlayLine(new(line.From, depth), new(line.To, depth), ColliderColor);
        }
        if (!handles || !_showColliderHandles || !Editing) return false;

        Vector2? pointer = null;
        var ray = _viewCamera.ScreenPointToRay(mouse, windowSize);
        if (MathF.Abs(ray.Direction.Z) > 1e-4f && (depth - ray.Origin.Z) / ray.Direction.Z is > 0 and var distance)
            pointer = place.Pose.Unapply(new(ray.Origin.X + ray.Direction.X * distance, ray.Origin.Y + ray.Direction.Y * distance));

        (int Collider, Collider2DHandle Handle)? hover = null;
        var nearest = 9 * Scale;
        for (var index = 0; index < settings.Colliders.Length; index++)
            foreach (var handle in Collider2DEditing.Handles(settings.Colliders[index], place.Scale))
            {
                var pixel = _viewCamera.WorldToScreenPoint(new(place.Pose.Apply(handle.Position), depth), windowSize);
                // A point wins over the one that would add another next to it.
                var away = Vector2.Distance(pixel.Position, mouse) + (handle.Kind == Collider2DHandleKind.Insert ? 2 * Scale : 0);
                if (!overView || !pixel.InDepthRange || away >= nearest) continue;
                (nearest, hover) = (away, (index, handle));
            }

        var removing = ImGui.GetIO().KeyCtrl && _collider2DEdit is null && hover is { Handle.Kind: Collider2DHandleKind.Point };
        if (_collider2DEdit is null && hover is { } hit && pointer is { } start && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if (!removing) _collider2DEdit = new(node.Id, hit.Collider, hit.Handle, start - hit.Handle.Position, settings);
            else if (Collider2DEditing.Remove(settings.Colliders[hit.Collider], hit.Handle.Index) is { } fewer) SetCollider(hit.Collider, fewer, merge: false);
            else Report("The collider needs all of its points.");
        }
        if (_collider2DEdit is { } held && ImGui.IsKeyPressed(ImGuiKey.Escape, repeat: false))
        {
            _cancelEdit |= held.Changed;
            _collider2DEdit = null;
        }
        if (_collider2DEdit is { } edit && pointer is { } target)
        {
            var next = Collider2DEditing.Drag(edit.Initial.Colliders[edit.Collider], edit.Handle,
                place.Pose.Unapply(SnapPoint(place.Pose.Apply(target - edit.Grab))), place.Scale);
            var moved = edit.Changed || Vector2.Distance(target - edit.Grab, edit.Handle.Position) > 1e-4f;
            if (moved && next.Problem is null && !Same(next, settings.Colliders[edit.Collider])) edit.Changed |= SetCollider(edit.Collider, next, edit.Changed);
        }

        for (var index = 0; index < settings.Colliders.Length; index++)
            foreach (var handle in Collider2DEditing.Handles(settings.Colliders[index], place.Scale))
            {
                // The point that a drag adds is the one it holds from then on.
                var lit = _collider2DEdit is { } drag
                    ? drag.Collider == index && drag.Handle.Index == handle.Index && handle.Kind == (drag is { Changed: true, Handle.Kind: Collider2DHandleKind.Insert } ? Collider2DHandleKind.Point : drag.Handle.Kind)
                    : hover is { } over && over.Collider == index && over.Handle == handle;
                var pixel = _viewCamera.WorldToScreenPoint(new(place.Pose.Apply(handle.Position), depth), windowSize);
                if (!pixel.InDepthRange) continue;
                var center = origin + pixel.Position;
                var ink = Color(lit ? Vector4.One : handle.Kind == Collider2DHandleKind.Insert ? ColliderColor with { W = 0.6f } : ColliderColor);
                var radius = (handle.Kind == Collider2DHandleKind.Insert ? 2.5f : 4.5f) * Scale;
                if (handle.Kind == Collider2DHandleKind.Move) draw.AddCircle(center, radius, ink, 16, 1.5f * Scale);
                else draw.AddRectFilled(center - new Vector2(radius), center + new Vector2(radius), ink);
            }
        return _collider2DEdit is not null || removing;

        bool SetCollider(int index, Collider2DSettings value, bool merge)
        {
            var colliders = settings.Colliders.ToArray();
            colliders[index] = value;
            var done = false;
            Try(() =>
            {
                MutateNode($"Edit collider of {node.Name}", node,
                    () => node.Components = node.Components! with { RigidBody2D = settings with { Colliders = colliders } }, merge);
                done = true;
            });
            return done;
        }
    }

    private static bool Same(Collider2DSettings a, Collider2DSettings b) =>
        a with { Points = null } == b with { Points = null } && a.Outline.AsSpan().SequenceEqual(b.Outline);
}
