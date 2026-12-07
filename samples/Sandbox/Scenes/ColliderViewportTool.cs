using System.Numerics;
using Vultured;
using Vultured.Physics;
using ImGuiNET;
using Silk.NET.Input;

internal sealed class ColliderViewportTool
{
    private sealed record Edit(ColliderGizmoDrag Drag, PhysicsCollider Collider, ColliderShape Shape, Vector3 Offset,
        Quaternion LocalRotation, Quaternion BodyRotation);
    private Edit? _edit;
    private bool _wasDown;
    private PhysicsCollider? _selected;

    public PhysicsCollider? Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            SelectedBody = value?.Body;
        }
    }

    public PhysicsBody? SelectedBody { get; private set; }
    public ColliderGizmoMode Mode { get; private set; } = ColliderGizmoMode.Resize;

    public void KeyDown(Key key)
    {
        Mode = key switch
        {
            Key.Number4 => ColliderGizmoMode.Move,
            Key.Number5 => ColliderGizmoMode.Resize,
            Key.Number6 => ColliderGizmoMode.Rotate,
            _ => Mode,
        };
    }

    public void Update(Sandbox app, PhysicsWorld world)
    {
        var mouse = app.Input.Mice.FirstOrDefault();
        var down = mouse?.IsButtonPressed(MouseButton.Left) == true;
        var clicked = down && !_wasDown;
        _wasDown = down;
        if (SelectedBody?.IsDestroyed == true) Selected = null;
        if (_selected is null || _selected.IsDestroyed) _selected = SelectedBody?.Colliders.FirstOrDefault();
        if (!down || _edit?.Collider != Selected) _edit = null;

        var camera = app.Scene.MainCamera;
        var framebuffer = new Vector2(app.Window.FramebufferSize.X, app.Window.FramebufferSize.Y);
        var window = app.Canvas.Size;
        if (framebuffer.X <= 0 || framebuffer.Y <= 0 || window.X <= 0 || window.Y <= 0) return;
        var pixel = mouse is null ? Vector2.Zero : Camera.WindowToFramebuffer(mouse.Position, window, framebuffer);
        var canPick = mouse is not null && (!app.Options.Deterministic || app.Options.InputScript is not null)
            && !app.Ui.WantsMouse && !app.Gui.WantsPointer && camera.ContainsScreenPoint(pixel, framebuffer);
        var ray = camera.ScreenPointToRay(pixel, framebuffer);

        var gizmo = Selected is { } selected ? Build(selected) : null;
        var hover = canPick ? gizmo?.Pick(ray, 8 * framebuffer.Y / window.Y) : null;
        if (clicked && canPick)
        {
            if (hover is { } handle && Selected is { } collider && gizmo!.BeginDrag(handle, ray) is { } drag)
                _edit = new(drag, collider, collider.Shape, collider.Offset, collider.OffsetRotation, collider.Body.Rotation);
            else
            {
                Selected = world.Raycast(ray, camera.Far, out var hit, new QueryFilter { LayerMask = PhysicsLayers.Bit(0) })
                    ? hit.Collider : null;
                gizmo = Selected is { } picked ? Build(picked) : null;
                hover = null;
            }
        }

        if (_edit is { } edit && edit.Drag.TryDelta(ray, out var delta))
        {
            var target = edit.Collider;
            if (edit.Drag.IsMove)
            {
                var offset = edit.Offset + edit.Drag.LocalTranslation(edit.BodyRotation, delta);
                if (offset != target.Offset) target.Offset = offset;
            }
            else if (edit.Drag.IsRotation)
            {
                var rotation = delta == 0 ? edit.LocalRotation : edit.Drag.LocalRotation(edit.BodyRotation, edit.LocalRotation, delta);
                if (rotation != target.OffsetRotation) target.OffsetRotation = rotation;
            }
            else target.Shape = delta == 0 ? edit.Shape : edit.Drag.Resize(edit.Shape, delta);
            gizmo = Build(target);
        }
        gizmo?.Draw(_edit?.Drag.Handle ?? hover);

        ColliderGizmo Build(PhysicsCollider collider)
        {
            var body = collider.Body;
            var center = body.Position + Vector3.Transform(collider.Offset, body.Rotation);
            return new(camera, framebuffer, collider.Shape, center, body.Rotation * collider.OffsetRotation, body.Rotation, Mode);
        }
    }

    public void DrawMode()
    {
        if (!ImGui.BeginCombo("Collider tool", Mode.ToString())) return;
        foreach (var mode in Enum.GetValues<ColliderGizmoMode>())
            if (ImGui.Selectable(mode.ToString(), Mode == mode)) Mode = mode;
        ImGui.EndCombo();
    }
}
