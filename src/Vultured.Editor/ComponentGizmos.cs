using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private enum OverlayIcon { Light, Camera, Audio, Collider, Joint }

    private static readonly Vector4 LightColor = new(1, 0.83f, 0.36f, 0.85f);
    private static readonly Vector4 CameraColor = new(0.39f, 0.76f, 1, 0.85f);
    private static readonly Vector4 AudioColor = new(0.86f, 0.59f, 1, 0.85f);
    private static readonly Vector4 ColliderColor = new(1, 0.75f, 0.38f, 0.85f);
    private static readonly Vector4 JointColor = new(0.49f, 0.92f, 0.62f, 0.85f);
    private bool _showComponentGizmos = true;

    private Guid? DrawComponentGizmos(ImDrawListPtr draw, Vector2 origin, Vector2 size, Vector2 mouse, Node? colliderWithHandles)
    {
        if (!_showComponentGizmos) return null;
        Guid? hit = null;
        var hitDepth = float.PositiveInfinity;
        Dictionary<Guid, Node>? targets = null;

        var sun = _editScene.Lighting;
        if (sun.SunColor.LengthSquared() > 0 && sun.SunDirection.LengthSquared() > 0)
        {
            var direction = Vector3.Normalize(sun.SunDirection);
            var position = -3 * direction;
            Icon(position, OverlayIcon.Light, LightColor);
            DebugDraw.Ray(new Ray(position, direction), 1.4f, LightColor);
        }
        // Every light shows its icon; only the selected one draws its range, so lit interiors stay readable.
        for (var index = 0; index < _editScene.PointLights.Count; index++)
        {
            var light = _editScene.PointLights[index];
            Icon(light.Position, OverlayIcon.Light, LightColor);
            if (LightSelected(LightKind.Point, index)) DebugDraw.Sphere(light.Position, light.Range, LightColor);
        }
        for (var index = 0; index < _editScene.SpotLights.Count; index++)
        {
            var light = _editScene.SpotLights[index];
            Icon(light.Position, OverlayIcon.Light, LightColor);
            if (LightSelected(LightKind.Spot, index)) Cone(light.Position, light.Direction, light.Range, light.OuterAngle, LightColor);
        }
        foreach (var light in _editScene.RectLights)
        {
            Icon(light.Position, OverlayIcon.Light, LightColor);
            var (p, right, up) = (light.Position, light.Right, light.Up);
            DebugDraw.Line(p - right - up, p + right - up, LightColor);
            DebugDraw.Line(p + right - up, p + right + up, LightColor);
            DebugDraw.Line(p + right + up, p - right + up, LightColor);
            DebugDraw.Line(p - right + up, p - right - up, LightColor);
            var normal = Vector3.Cross(right, up);
            if (normal.LengthSquared() > 0) DebugDraw.Line(p, p + Vector3.Normalize(normal) * MathF.Min(1, light.Range), LightColor);
        }

        CameraGizmo(_editScene.Camera, size);

        bool LightSelected(LightKind kind, int index) => _selection.Active is null && _lightKind == kind && _lightIndex == index;
        foreach (var view in _editScene.Views)
            if (view.Camera != _editScene.Camera)
                CameraGizmo(view.Camera, view.Target is { } target ? new Vector2(target.Width, target.Height)
                    : size * new Vector2(view.Viewport.Width, view.Viewport.Height));

        Visit(_editScene.Root);
        return hit;

        void Visit(Node node)
        {
            if (!node.Visible || node.Transient) return;
            var world = node.WorldMatrix;
            if (node.Components?.Audio is { } audio)
            {
                Icon(world.Translation, OverlayIcon.Audio, AudioColor, node.Id);
                if (audio.Spatial)
                {
                    DebugDraw.Sphere(world.Translation, audio.ReferenceDistance, AudioColor);
                    if (audio.MaxDistance > audio.ReferenceDistance)
                        DebugDraw.Sphere(world.Translation, audio.MaxDistance, AudioColor with { W = 0.35f });
                }
            }
            if (node.Components?.Body is { } body)
            {
                Icon(Vector3.Transform(body.Offset, world), OverlayIcon.Collider, ColliderColor, node.Id, -18);
                if (node != colliderWithHandles) DrawCollider(node, mouse - origin, size, overView: false, handles: false);
            }
            if (node.Components?.Joint is { } joint)
            {
                var anchor = Vector3.Transform(joint.Offset, world);
                Icon(anchor, OverlayIcon.Joint, JointColor, node.Id, 18);
                var axis = Vector3.TransformNormal(joint.Axis, world);
                if (axis.LengthSquared() > 0)
                {
                    var direction = Vector3.Normalize(axis);
                    DebugDraw.Line(anchor - direction * 0.4f, anchor + direction * 0.65f, JointColor);
                    DebugDraw.Circle(anchor, direction, 0.19f, JointColor);
                }
                if (joint.BodyA is null && node.Components.Body is not null)
                    DebugDraw.Line(anchor, world.Translation, JointColor);
                Connect(joint.BodyA, anchor);
                Connect(joint.BodyB, anchor);
            }
            foreach (var child in node.Children) Visit(child);
        }

        void Connect(string? id, Vector3 anchor)
        {
            if (!Guid.TryParse(id, out var guid)) return;
            targets ??= SceneEditing.Traverse(_editScene.Root).ToDictionary(node => node.Id);
            if (targets.TryGetValue(guid, out var node))
                DebugDraw.Line(anchor, node.WorldMatrix.Translation, JointColor);
        }

        void CameraGizmo(Camera camera, Vector2 target)
        {
            Icon(camera.Position, OverlayIcon.Camera, CameraColor);
            // Show a short section of the lens volume so a distant far plane does not obscure nearby objects.
            var reach = MathF.Min(camera.Far, MathF.Max(2, camera.Near * 2));
            Span<Vector3> near = stackalloc Vector3[4];
            Span<Vector3> far = stackalloc Vector3[4];
            camera.GetFrustumCorners(camera.Near, target, near);
            camera.GetFrustumCorners(reach, target, far);
            for (var index = 0; index < 4; index++)
            {
                var next = (index + 1) % 4;
                DebugDraw.Line(near[index], near[next], CameraColor);
                DebugDraw.Line(far[index], far[next], CameraColor);
                DebugDraw.Line(near[index], far[index], CameraColor);
            }
        }

        void Icon(Vector3 world, OverlayIcon icon, Vector4 color, Guid? id = null, float offset = 0)
        {
            var point = _viewCamera.WorldToScreenPoint(world, size);
            if (!point.InDepthRange) return;
            var pixel = origin + point.Position + new Vector2(offset * Scale, 0);
            var clipMin = draw.GetClipRectMin();
            var clipMax = draw.GetClipRectMax();
            if (pixel.X < clipMin.X || pixel.X > clipMax.X || pixel.Y < clipMin.Y || pixel.Y > clipMax.Y) return;
            var radius = 9.5f * Scale;
            var selected = id is { } guid && _selection.Ids.Contains(guid);
            draw.AddCircleFilled(pixel, radius, Color(new(0.07f, 0.10f, 0.14f, 0.95f)));
            draw.AddCircle(pixel, radius, Color(color), 16, selected ? 2 * Scale : Scale);
            DrawOverlayIcon(draw, pixel, icon, Color(color));
            if (id is not null && point.ViewDistance <= hitDepth && Vector2.DistanceSquared(pixel, mouse) <= radius * radius)
            {
                hit = id;
                hitDepth = point.ViewDistance;
            }
        }
    }

    private void DrawOverlayIcon(ImDrawListPtr draw, Vector2 center, OverlayIcon icon, uint ink)
    {
        var scale = Scale;
        Vector2 At(float x, float y) => center + new Vector2(x, y) * scale;
        void Line(float ax, float ay, float bx, float by) => draw.AddLine(At(ax, ay), At(bx, by), ink, scale);

        switch (icon)
        {
            case OverlayIcon.Light:
                draw.AddCircle(At(0, -1), 2.4f * scale, ink, 12, scale);
                Line(-1.5f, 3.5f, 1.5f, 3.5f);
                Line(-5.5f, 0, -4, 0);
                Line(4, 0, 5.5f, 0);
                Line(0, -6.5f, 0, -5);
                break;
            case OverlayIcon.Camera:
                draw.AddRect(At(-5, -3), At(2, 3), ink, scale);
                Line(2, -1, 5, -3);
                Line(5, -3, 5, 3);
                Line(5, 3, 2, 1);
                break;
            case OverlayIcon.Audio:
                draw.AddRectFilled(At(-5, -2), At(-2, 2), ink);
                draw.AddTriangleFilled(At(-3, 0), At(1, -4.5f), At(1, 4.5f), ink);
                draw.PathArcTo(At(1, 0), 4.5f * scale, -0.85f, 0.85f, 10);
                draw.PathStroke(ink, ImDrawFlags.None, scale);
                break;
            case OverlayIcon.Collider:
                draw.AddRect(At(-4, -4), At(4, 4), ink);
                Line(-4, 4, 4, -4);
                break;
            case OverlayIcon.Joint:
                draw.AddCircle(At(-2.2f, 1.5f), 3 * scale, ink, 14, scale);
                draw.AddCircle(At(2.2f, -1.5f), 3 * scale, ink, 14, scale);
                break;
        }
    }

    private static void Cone(Vector3 apex, Vector3 direction, float length, float angle, Vector4 color)
    {
        if (direction.LengthSquared() == 0) return;
        var forward = Vector3.Normalize(direction);
        var reference = MathF.Abs(forward.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        var radius = MathF.Sin(angle) * length;
        var right = Vector3.Normalize(Vector3.Cross(forward, reference)) * radius;
        var up = Vector3.Normalize(Vector3.Cross(forward, right)) * radius;
        var center = apex + forward * (MathF.Cos(angle) * length);
        DebugDraw.Circle(center, forward, radius, color);
        DebugDraw.Line(apex, center + right, color);
        DebugDraw.Line(apex, center - right, color);
        DebugDraw.Line(apex, center + up, color);
        DebugDraw.Line(apex, center - up, color);
    }
}
