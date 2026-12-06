using System.Numerics;
using Vultured.Physics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private static readonly (Vector3 Direction, Vector4 Color, string Label)[] Axes =
    [
        (Vector3.UnitX, new(1, 0.32f, 0.36f, 1), "X"),
        (Vector3.UnitY, new(0.35f, 0.91f, 0.53f, 1), "Y"),
        (Vector3.UnitZ, new(0.38f, 0.63f, 1, 1), "Z"),
    ];

    private sealed record TransformDrag(TransformGesture Gesture, Node[] Targets, SceneEditState Before, TransformTool Tool, Vector3 Pivot, Quaternion Orientation,
        Vector3 Axis, float Length, Vector2 Mouse, Vector2 ScreenAxis, Vector3? Radial, ColliderGizmoDrag? Linear)
    {
        public Vector3? PreviousRadial { get; set; } = Radial;
        public float Angle { get; set; }
        public float LastAmount { get; set; }
    }

    private TransformDrag? _transformDrag;
    private TransformTool _transformTool;
    private bool _localAxes;
    private bool _snapTransforms;
    private float _gridStep = 1;
    private float _angleStep = 15;
    private float _scaleStep = 0.1f;

    private void DrawTransformGizmo(Node[] selected, Node active, Vector2 viewportOrigin, Vector2 size, bool canStart, ImDrawListPtr draw)
    {
        var roots = EditorSelection.Roots(selected, _selection.Ids).ToArray();
        var pivot = TransformGesture.Pivot(roots);
        var origin = _viewCamera.WorldToScreenPoint(pivot, size);
        if (!origin.InDepthRange) return;
        var length = _transformDrag?.Length ?? _viewCamera.FrustumHeightAt(origin.ViewDistance) * 0.12f;
        var rotation = _transformDrag?.Orientation ?? (_localAxes ? TransformGesture.WorldRotation(active) : Quaternion.Identity);
        var mouse = ImGui.GetIO().MousePos - viewportOrigin;
        var closest = 8 * Scale;
        var pickedAxis = Vector3.Zero;
        var pickedSpan = Vector2.Zero;
        var tool = _transformDrag?.Tool ?? _transformTool;
        const int circleSegments = 48;
        for (var index = 0; index < Axes.Length; index++)
        {
            var (direction, color, label) = Axes[index];
            var axis = Vector3.Transform(direction, rotation);
            var activeAxis = _transformDrag is { } drag && Vector3.Dot(drag.Axis, axis) > 0.999f;
            var shade = Color(activeAxis ? Vector4.One : color);
            if (tool == TransformTool.Rotate)
            {
                var u = Vector3.Transform(Axes[(index + 1) % Axes.Length].Direction, rotation);
                var v = Vector3.Cross(axis, u);
                var previous = _viewCamera.WorldToScreenPoint(pivot + u * length, size);
                for (var segment = 1; segment <= circleSegments; segment++)
                {
                    var angle = segment * (MathF.Tau / circleSegments);
                    var end = pivot + (u * MathF.Cos(angle) + v * MathF.Sin(angle)) * length;
                    var next = _viewCamera.WorldToScreenPoint(end, size);
                    if (previous.InDepthRange && next.InDepthRange)
                    {
                        var span = next.Position - previous.Position;
                        Test(previous.Position, next.Position, axis, span * (circleSegments / MathF.Tau));
                        draw.AddLine(viewportOrigin + previous.Position, viewportOrigin + next.Position, shade, (activeAxis ? 3 : 2) * Scale);
                    }
                    previous = next;
                }
                continue;
            }

            var tip = _viewCamera.WorldToScreenPoint(pivot + axis * length, size);
            var screenAxis = tip.Position - origin.Position;
            if (!tip.InDepthRange || screenAxis.LengthSquared() < 36) continue;
            Test(origin.Position + screenAxis * 0.18f, tip.Position, axis, screenAxis);
            draw.AddLine(viewportOrigin + origin.Position, viewportOrigin + tip.Position, shade, (activeAxis ? 3 : 2) * Scale);
            var unit = Vector2.Normalize(screenAxis);
            var side = new Vector2(-unit.Y, unit.X);
            if (tool == TransformTool.Move)
                draw.AddTriangleFilled(viewportOrigin + tip.Position, viewportOrigin + tip.Position + (-unit * 11 + side * 4) * Scale,
                    viewportOrigin + tip.Position + (-unit * 11 - side * 4) * Scale, shade);
            else
                draw.AddRectFilled(viewportOrigin + tip.Position - new Vector2(4 * Scale), viewportOrigin + tip.Position + new Vector2(4 * Scale), shade);
            draw.AddText(viewportOrigin + tip.Position + new Vector2(5, -9) * Scale, shade, label);
        }
        if (pickedAxis == Vector3.Zero) return;
        draw.AddCircle(viewportOrigin + mouse, 4 * Scale, Color(Vector4.One));
        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left)) return;
        Try(() =>
        {
            var gesture = new TransformGesture(roots, pivot, pickedAxis, tool);
            var radial = tool == TransformTool.Rotate ? RotationRadial(pivot, pickedAxis, mouse, size) : null;
            var linear = tool == TransformTool.Rotate ? null : ColliderGizmoDrag.Start(ColliderGizmoHandle.MoveX,
                pivot, pickedAxis, _viewCamera.ScreenPointToRay(mouse, size));
            _transformDrag = new(gesture, roots, SceneEditState.Capture(_editScene, roots), tool, pivot, rotation,
                pickedAxis, length, mouse, pickedSpan, radial, linear);
        });

        void Test(Vector2 a, Vector2 b, Vector3 axis, Vector2 span)
        {
            if (!canStart || _transformDrag is not null || span.LengthSquared() < 1) return;
            var distance = TransformGesture.DistanceToSegment(mouse, a, b);
            if (distance >= closest) return;
            closest = distance;
            pickedAxis = axis;
            pickedSpan = span;
        }
    }

    private Vector3? RotationRadial(Vector3 pivot, Vector3 axis, Vector2 mouse, Vector2 size)
    {
        var ray = _viewCamera.ScreenPointToRay(mouse, size);
        if (MathF.Abs(Vector3.Dot(ray.Direction, axis)) < 0.15f) return null;
        var plane = new Plane(axis, -Vector3.Dot(axis, pivot));
        if (!ray.Intersects(plane, out var t)) return null;
        var offset = ray.GetPoint(t) - pivot;
        return offset.LengthSquared() > 0.000001f ? Vector3.Normalize(offset) : null;
    }

    private void UpdateTransformDrag(Vector2 origin, Vector2 size)
    {
        if (_transformDrag is not { } drag) return;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, repeat: false))
        {
            drag.Gesture.Apply(0);
            _transformDrag = null;
            return;
        }

        var mouse = ImGui.GetIO().MousePos - origin;
        var amount = Vector2.Dot(mouse - drag.Mouse, drag.ScreenAxis) / drag.ScreenAxis.LengthSquared();
        if (drag.Linear is not null)
        {
            if (drag.Linear.TryDelta(_viewCamera.ScreenPointToRay(mouse, size), out var delta))
                amount = delta / drag.Length;
            else amount = drag.LastAmount;
        }
        drag.LastAmount = amount;
        switch (drag.Tool)
        {
            case TransformTool.Move:
                amount *= drag.Length;
                if (_snapTransforms && amount != 0)
                {
                    var start = _localAxes ? 0 : Vector3.Dot(drag.Pivot, drag.Axis);
                    amount = TransformGesture.Snap(start + amount, _gridStep) - start;
                }
                break;
            case TransformTool.Rotate:
                if (drag.PreviousRadial is { } previous)
                {
                    if (RotationRadial(drag.Pivot, drag.Axis, mouse, size) is { } next)
                    {
                        drag.Angle += TransformGesture.SignedAngle(previous, next, drag.Axis);
                        drag.PreviousRadial = next;
                    }
                    amount = drag.Angle;
                }
                if (_snapTransforms) amount = TransformGesture.Snap(amount, _angleStep * (MathF.PI / 180));
                break;
            case TransformTool.Scale:
                if (_snapTransforms) amount = TransformGesture.Snap(amount, _scaleStep);
                break;
        }
        if (float.IsFinite(amount)) drag.Gesture.Apply(amount);
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) CommitTransformDrag();
    }

    private void CommitTransformDrag()
    {
        if (_transformDrag is not { } drag) return;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        _transformDrag = null;
        var after = SceneEditState.Capture(_editScene, drag.Targets);
        var target = drag.Targets.Length == 1 ? drag.Targets[0].Name : $"{drag.Targets.Length} objects";
        _history.EndGesture();
        _history.Record($"{drag.Tool} {target}", drag.Before, after);
        RecordHistoryTime(start);
    }

}
