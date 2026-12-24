using System.Numerics;
using ImGuiNET;
using Vultured.Physics2D;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private enum OverlayIcon { Light, Camera, Audio, Collider, Joint, Water, Force, Shake, Post, Probe, Canvas, Weather }

    private static readonly Vector4 LightColor = new(1, 0.83f, 0.36f, 0.85f);
    private static readonly Vector4 CameraColor = new(0.39f, 0.76f, 1, 0.85f);
    private static readonly Vector4 AudioColor = new(0.86f, 0.59f, 1, 0.85f);
    private static readonly Vector4 ColliderColor = new(1, 0.75f, 0.38f, 0.85f);
    private static readonly Vector4 JointColor = new(0.49f, 0.92f, 0.62f, 0.85f);
    private static readonly Vector4 WaterColor = new(0.36f, 0.78f, 1, 0.85f);
    private static readonly Vector4 ForceColor = new(0.72f, 0.95f, 0.4f, 0.85f);
    private static readonly Vector4 ShotColor = new(0.45f, 0.95f, 0.85f, 0.85f);
    private static readonly Vector4 ShakeColor = new(1, 0.5f, 0.4f, 0.85f);
    private static readonly Vector4 WeatherColor = new(0.66f, 0.76f, 0.9f, 0.85f);
    private static readonly Vector4 PostColor = new(1, 0.55f, 0.72f, 0.85f);
    private static readonly Vector4 ProbeColor = new(0.55f, 0.72f, 1, 0.85f);
    private static readonly Vector4 ProjectionColor = new(1, 0.86f, 0.45f, 0.7f);
    private bool _showComponentGizmos = true;

    private Guid? DrawComponentGizmos(ImDrawListPtr draw, Vector2 origin, Vector2 size, Vector2 mouse, Node? colliderWithHandles)
    {
        if (!_showComponentGizmos) return null;
        Guid? hit = null;
        var hitDepth = float.PositiveInfinity;
        Dictionary<Guid, Node>? targets = null;

        foreach (var view in _editScene.Views)
            if (view.Owner is null && view.Camera != _editScene.MainCamera)
                CameraGizmo(view.Camera, view.Target is { } target ? new Vector2(target.Width, target.Height)
                    : size * new Vector2(view.Viewport.Width, view.Viewport.Height), null);

        Visit(_editScene.Root);
        return hit;

        void Visit(Node node)
        {
            if (!node.Visible || node.Transient) return;
            var world = node.WorldMatrix;
            DrawLightGizmo(node, world);
            if (node.Runtime.Camera is { } camera)
            {
                var settings = node.Components!.Camera!;
                CameraGizmo(camera, settings.OutputWidth > 0 ? new Vector2(settings.OutputWidth, settings.OutputHeight)
                    : size * new Vector2(settings.Viewport.Z, settings.Viewport.W), node.Id);
            }
            if (node.Components?.VirtualCamera is not null)
                Icon(CameraEditing.Draw(node, _editScene.MainCamera.AspectRatio(size), _selection.Ids.Contains(node.Id)) ?? world.Translation,
                    OverlayIcon.Camera, ShotColor, node.Id);
            if (node.Components?.CameraShakeSource is { } shake)
            {
                Icon(world.Translation, OverlayIcon.Shake, ShakeColor, node.Id, node.Components.Body is null ? 0 : 18);
                if (_selection.Ids.Contains(node.Id))
                {
                    DebugDraw.Sphere(world.Translation, shake.InnerRadius, ShakeColor);
                    DebugDraw.Sphere(world.Translation, shake.Radius, ShakeColor with { W = 0.35f });
                }
            }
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
            if (node.Components?.AcousticZone is { } acoustic)
            {
                Icon(world.Translation, OverlayIcon.Audio, AudioColor, node.Id, node.Components.Audio is null ? 0 : 18);
                AcousticZoneOutline(acoustic, world, _selection.Ids.Contains(node.Id));
            }
            if (node.Components?.Body is { } body)
            {
                Icon(Vector3.Transform(body.Offset, world), OverlayIcon.Collider, ColliderColor, node.Id, -18);
            }
            if (node.Components is { Body: not null } or { Colliders: not null } && node != colliderWithHandles)
                DrawCollider(node, mouse - origin, size, overView: false, handles: false);
            if (node.Components?.RigidBody2D is not null)
            {
                Icon(world.Translation, OverlayIcon.Collider, ColliderColor, node.Id, -18);
                if (node != colliderWithHandles) DrawColliders2D(node, draw, origin, mouse - origin, size, overView: false, handles: false);
            }
            if (node.Components?.Character2D is { } hero)
            {
                Icon(world.Translation, OverlayIcon.Collider, ColliderColor, node.Id, -18);
                CharacterOutline2D(hero, world);
            }
            if (node.Components?.Joint2D is { } flat) DrawJoint2D(node, flat, world);
            if (node.Components?.Water is { } water)
            {
                Icon(world.Translation, OverlayIcon.Water, WaterColor, node.Id, node.Components.Body is null ? 0 : 18);
                WaterOutline(water, world, _selection.Ids.Contains(node.Id) ? WaterColor : WaterColor with { W = 0.45f });
            }
            if (_selection.Ids.Contains(node.Id)) node.Runtime.SpringBones?.Draw(JointColor, ColliderColor);
            if (_selection.Ids.Contains(node.Id) && node != colliderWithHandles && HasHitboxes(node)) EditHitboxes.Draw(node);
            if (_selection.Ids.Contains(node.Id) && node != colliderWithHandles && HasRagdoll(node)) DrawRagdollOutline(node);
            if (node.Components?.ForceZone is { } zone)
            {
                Icon(world.Translation, OverlayIcon.Force, ForceColor, node.Id, node.Components.Body is null ? 0 : 18);
                ForceZoneOutline(zone, world, _selection.Ids.Contains(node.Id) ? ForceColor : ForceColor with { W = 0.45f });
            }
            if (node.Components?.WindZone is { } gust)
            {
                Icon(world.Translation, OverlayIcon.Force, WindColor, node.Id, node.Components.Body is null ? 0 : 18);
                WindZoneOutline(gust, world, _selection.Ids.Contains(node.Id) ? WindColor : WindColor with { W = 0.45f });
            }
            if (node.Runtime.WorldCanvas is { } canvas)
            {
                Icon(world.Translation, OverlayIcon.Canvas, CanvasColor, node.Id, node.Components!.Body is null ? 0 : 18);
                WorldCanvasOutline(canvas, world, _selection.Ids.Contains(node.Id));
            }
            if (node.Components?.PostVolume is { } post)
            {
                Icon(world.Translation, OverlayIcon.Post, PostColor, node.Id, node.Components.Body is null ? 0 : 18);
                if (post.Shape != PostVolumeShape.Global)
                    VolumeOutline(post.Shape == PostVolumeShape.Sphere, post.Size, post.Radius, post.BlendDistance, world,
                        _selection.Ids.Contains(node.Id) ? PostColor : PostColor with { W = 0.45f });
            }
            if (node.Components?.WeatherRegion is { } weather)
            {
                Icon(world.Translation, OverlayIcon.Weather, WeatherColor, node.Id, node.Components.Body is null ? 0 : 18);
                VolumeOutline(weather.Shape == WeatherRegionShape.Sphere, weather.Size, weather.Radius, weather.BlendDistance, world,
                    _selection.Ids.Contains(node.Id) ? WeatherColor : WeatherColor with { W = 0.45f });
            }
            if (node.Components?.ReflectionProbe is { } probe)
            {
                Icon(world.Translation, OverlayIcon.Probe, ProbeColor, node.Id, node.Components.Body is null ? 0 : 18);
                ReflectionProbeOutline(probe, world, _selection.Ids.Contains(node.Id));
            }
            if (node.Components?.Fluid is { } fluid)
            {
                if (node.Components.Water is null)
                    Icon(world.Translation, OverlayIcon.Water, WaterColor, node.Id, node.Components.Body is null ? 0 : 18);
                FluidOutline(fluid, world, _selection.Ids.Contains(node.Id));
            }
            if (node.Components?.Ripple is { } ripple)
                DebugDraw.Circle(world.Translation, Vector3.UnitY, ripple.Radius, WaterColor with { W = 0.6f });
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
            if (Target(id) is { } node) DebugDraw.Line(anchor, node.WorldMatrix.Translation, JointColor);
        }

        Node? Target(string? id)
        {
            if (!Guid.TryParse(id, out var guid)) return null;
            targets ??= SceneEditing.Traverse(_editScene.Root).ToDictionary(node => node.Id);
            return targets.GetValueOrDefault(guid);
        }

        void DrawJoint2D(Node node, Joint2DSettings joint, Matrix4x4 world)
        {
            var anchor = Vector3.Transform(new Vector3(joint.Anchor, 0), world);
            Icon(anchor, OverlayIcon.Joint, JointColor, node.Id, 18);
            var (first, second) = (Target(joint.BodyA) ?? (node.Components!.RigidBody2D is null ? null : node), Target(joint.BodyB));
            var end = anchor;
            if (joint.Kind is Joint2DKind.Distance or Joint2DKind.Spring)
            {
                end = second is null ? new(joint.ConnectedAnchor, anchor.Z) : Vector3.Transform(new Vector3(joint.ConnectedAnchor, 0), second.WorldMatrix);
                Line(anchor, end);
                DebugDraw.OverlayLine(end - new Vector3(0.08f, 0, 0), end + new Vector3(0.08f, 0, 0), JointColor);
                DebugDraw.OverlayLine(end - new Vector3(0, 0.08f, 0), end + new Vector3(0, 0.08f, 0), JointColor);
            }
            else if (joint.Kind is Joint2DKind.Slider or Joint2DKind.Wheel)
            {
                var axis = Vector3.TransformNormal(new Vector3(joint.Axis, 0), world) with { Z = 0 };
                if (axis.LengthSquared() < 1e-8f) return;
                var way = Vector3.Normalize(axis);
                var (lower, upper) = joint.Limit ? (joint.Lower, joint.Upper) : (-0.5f, 0.5f);
                Line(anchor + way * lower, anchor + way * upper);
            }
            if (first is not null) Line(anchor, first.WorldMatrix.Translation);
            if (second is not null) Line(end, second.WorldMatrix.Translation);

            static void Line(Vector3 from, Vector3 to) => DebugDraw.OverlayLine(from, to, JointColor);
        }

        void CharacterOutline2D(Character2DSettings settings, Matrix4x4 world)
        {
            _collider2DLines.Clear();
            PhysicsDebugDraw2D.AddShape(new Shape2D.Capsule(settings.Radius, settings.Height), new(world.M41, world.M42 + settings.Height / 2), 0, _collider2DLines);
            foreach (var line in _collider2DLines) DebugDraw.OverlayLine(new(line.From, world.M43), new(line.To, world.M43), ColliderColor);
        }

        // Every light shows its icon; only a selected light draws its range, so lit interiors stay readable.
        void DrawLightGizmo(Node node, Matrix4x4 world)
        {
            if (node.Components is not { } components) return;
            var position = world.Translation;
            var forward = LightGather.Forward(world);
            var selected = _selection.Ids.Contains(node.Id);
            if (components.DirectionalLight is not null)
            {
                Icon(position, OverlayIcon.Light, LightColor, node.Id);
                DebugDraw.Ray(new Ray(position, forward), 1.4f, LightColor);
            }
            if (components.PointLight is { } point)
            {
                Icon(position, OverlayIcon.Light, LightColor, node.Id);
                if (selected) DebugDraw.Sphere(position, point.Range, LightColor);
            }
            if (components.SpotLight is { } spot)
            {
                Icon(position, OverlayIcon.Light, LightColor, node.Id);
                if (selected) Cone(position, forward, spot.Range, spot.OuterAngle, LightColor);
                else DebugDraw.Ray(new Ray(position, forward), 0.6f, LightColor);
            }
            if (components.Light2D is { } flat)
            {
                Icon(position, OverlayIcon.Light, LightColor, node.Id);
                if (selected) Light2DOutline(node, flat, world);
            }
            if (selected && components.ShadowCaster2D is not null) DrawCasterOutline(node);
            if (components.AreaLight is { } area)
            {
                Icon(position, OverlayIcon.Light, LightColor, node.Id);
                var (right, up) = LightGather.AreaAxes(world, area.Size);
                DebugDraw.Line(position - right - up, position + right - up, LightColor);
                DebugDraw.Line(position + right - up, position + right + up, LightColor);
                DebugDraw.Line(position + right + up, position - right + up, LightColor);
                DebugDraw.Line(position - right + up, position - right - up, LightColor);
                DebugDraw.Line(position, position + forward * MathF.Min(1, area.Range), LightColor);
            }
        }

        void CameraGizmo(Camera camera, Vector2 target, Guid? id)
        {
            Icon(camera.Position, OverlayIcon.Camera, CameraColor, id);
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
            case OverlayIcon.Water:
                for (var row = -1; row <= 1; row += 2)
                {
                    draw.PathClear();
                    for (var step = 0; step <= 8; step++)
                    {
                        var x = -5 + step * 1.25f;
                        draw.PathLineTo(At(x, row * 2 + MathF.Sin(x * 1.2f) * 1.2f));
                    }
                    draw.PathStroke(ink, ImDrawFlags.None, scale);
                }
                break;
            case OverlayIcon.Shake:
                for (var step = 0; step < 5; step++)
                {
                    var side = step % 2 == 0 ? 1 : -1;
                    Line(-5 + step * 2, side * 3.5f, -3 + step * 2, -side * 3.5f);
                }
                break;
            case OverlayIcon.Post:
                // A dial half dark and half light.
                draw.AddCircle(At(0, 0), 4.5f * scale, ink, 16, scale);
                draw.PathArcTo(At(0, 0), 4.5f * scale, -MathF.PI / 2, MathF.PI / 2, 10);
                draw.PathFillConvex(ink);
                break;
            case OverlayIcon.Canvas:
                // A monitor on its stand.
                draw.AddRect(At(-5, -4), At(5, 2.5f), ink, 0, ImDrawFlags.None, scale);
                Line(0, 2.5f, 0, 5);
                Line(-2.5f, 5, 2.5f, 5);
                break;
            case OverlayIcon.Weather:
                // A cloud over three drops.
                draw.PathArcTo(At(-2, -1.5f), 2.4f * scale, MathF.PI / 2, MathF.PI * 1.6f, 8);
                draw.PathArcTo(At(1.6f, -1.6f), 2.8f * scale, -MathF.PI * 0.75f, MathF.PI / 2, 10);
                draw.PathStroke(ink, ImDrawFlags.Closed, scale);
                for (var drop = -1; drop <= 1; drop++) Line(drop * 2.4f, 2.8f, drop * 2.4f - 0.8f, 5);
                break;
            case OverlayIcon.Probe:
                // A shiny ball.
                draw.AddCircle(At(0, 0), 4.5f * scale, ink, 16, scale);
                draw.AddCircleFilled(At(-1.6f, -1.6f), 1.3f * scale, ink, 8);
                break;
            case OverlayIcon.Force:
                for (var row = -1; row <= 1; row++)
                {
                    var tip = row == 0 ? 5 : 3;
                    Line(-5, row * 3, tip, row * 3);
                    Line(tip, row * 3, tip - 1.8f, row * 3 - 1.4f);
                    Line(tip, row * 3, tip - 1.8f, row * 3 + 1.4f);
                }
                break;
        }
    }

    /// <summary>The bounds of a rectangle or circle of water, or the ripple area of infinite water, on the node's plane.</summary>
    private static void WaterOutline(WaterSettings water, Matrix4x4 world, Vector4 color)
    {
        if (water.Shape == WaterShape.Mesh) return;
        var half = water.Size * 0.5f;
        if (water.Shape == WaterShape.Infinite)
        {
            // The ripple area is a world-aligned square around the node, whatever its rotation and scale.
            var side = MathF.Max(half.X, half.Y);
            world = Matrix4x4.CreateTranslation(world.Translation);
            half = new Vector2(side);
        }
        Vector3 At(float x, float z) => Vector3.Transform(new Vector3(x, 0, z), world);
        if (water.Shape == WaterShape.Circle)
        {
            const int sides = 48;
            for (var i = 0; i < sides; i++)
            {
                var (sinA, cosA) = MathF.SinCos(i * MathF.Tau / sides);
                var (sinB, cosB) = MathF.SinCos((i + 1) * MathF.Tau / sides);
                DebugDraw.Line(At(cosA * half.X, sinA * half.Y), At(cosB * half.X, sinB * half.Y), color);
            }
            return;
        }
        DebugDraw.Line(At(-half.X, -half.Y), At(half.X, -half.Y), color);
        DebugDraw.Line(At(half.X, -half.Y), At(half.X, half.Y), color);
        DebugDraw.Line(At(half.X, half.Y), At(-half.X, half.Y), color);
        DebugDraw.Line(At(-half.X, half.Y), At(-half.X, -half.Y), color);
    }

    /// <summary>The border of an Acoustic zone and, when it is selected, where the listener hears all of it.</summary>
    private static void AcousticZoneOutline(AcousticZoneSettings zone, Matrix4x4 world, bool selected)
    {
        var color = selected ? AudioColor : AudioColor with { W = 0.45f };
        Outline(0, color);
        if (selected && zone.Blend > 0) Outline(zone.Blend, AudioColor with { W = 0.35f });

        // The blend is in metres and the zone in node units.
        void Outline(float inset, Vector4 color)
        {
            var scale = new Vector3(Vector3.TransformNormal(Vector3.UnitX, world).Length(), Vector3.TransformNormal(Vector3.UnitY, world).Length(),
                Vector3.TransformNormal(Vector3.UnitZ, world).Length());
            if (zone.Shape == AcousticZoneShape.Box)
            {
                var half = zone.Size * 0.5f - new Vector3(inset) / scale;
                if (half.X > 0 && half.Y > 0 && half.Z > 0) LocalBox(world, half, color);
                return;
            }
            var radius = zone.Radius - inset / MathF.Min(scale.X, MathF.Min(scale.Y, scale.Z));
            if (radius <= 0) return;
            const int sides = 48;
            foreach (var (u, v) in new[] { (Vector3.UnitX, Vector3.UnitZ), (Vector3.UnitX, Vector3.UnitY), (Vector3.UnitZ, Vector3.UnitY) })
                for (var side = 0; side < sides; side++) DebugDraw.Line(At(u, v, side), At(u, v, side + 1), color);

            Vector3 At(Vector3 u, Vector3 v, int side)
            {
                var (sin, cos) = MathF.SinCos(side * MathF.Tau / sides);
                return Vector3.Transform((u * cos + v * sin) * radius, world);
            }
        }
    }

    /// <summary>The box or sphere of a Post volume or Weather region and, fainter, where its blend distance ends.</summary>
    private static void VolumeOutline(bool sphere, Vector3 size, float sphereRadius, float blendDistance, Matrix4x4 world, Vector4 color)
    {
        var scale = new Vector3(new Vector3(world.M11, world.M12, world.M13).Length(), new Vector3(world.M21, world.M22, world.M23).Length(),
            new Vector3(world.M31, world.M32, world.M33).Length());
        if (MathF.Min(scale.X, MathF.Min(scale.Y, scale.Z)) < 1e-6f) return;
        var outer = color with { W = color.W * 0.4f };
        if (!sphere)
        {
            LocalBox(world, size * 0.5f, color);
            // The distance is in metres whatever the node's scale.
            if (blendDistance > 0) LocalBox(world, size * 0.5f + new Vector3(blendDistance) / scale, outer);
            return;
        }
        var radius = sphereRadius * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z));
        DebugDraw.Sphere(world.Translation, radius, color);
        if (blendDistance > 0) DebugDraw.Sphere(world.Translation, radius + blendDistance, outer);
    }

    /// <summary>
    /// The influence volume of a Reflection probe and, fainter, where its blend distance ends. A selected probe with its own
    /// projection box shows that in yellow.
    /// </summary>
    private static void ReflectionProbeOutline(ReflectionProbeSettings settings, Matrix4x4 world, bool selected)
    {
        if (GpuReflectionProbe.Create(settings, world) is not { } probe) return;
        var color = selected ? ProbeColor : ProbeColor with { W = 0.45f };
        var outer = color with { W = color.W * 0.4f };
        var blend = settings.BlendDistance;
        if (settings.Shape == ReflectionProbeShape.Sphere)
        {
            var center = World(probe.Center.AsVector3()).Translation;
            DebugDraw.Sphere(center, probe.Extent.X, color);
            if (blend > 0) DebugDraw.Sphere(center, probe.Extent.X + blend, outer);
        }
        else
        {
            var volume = World(probe.Center.AsVector3());
            LocalBox(volume, probe.Extent.AsVector3(), color);
            if (blend > 0) LocalBox(volume, probe.Extent.AsVector3() + new Vector3(blend), outer);
        }
        if (!selected || !settings.BoxProjection || settings.ProjectionSize == Vector3.Zero) return;
        Vector3 min = probe.BoxMin.AsVector3(), max = probe.BoxMax.AsVector3();
        LocalBox(World((min + max) * 0.5f), (max - min) * 0.5f, ProjectionColor);

        // The probe's own axes, in metres, moved to a point along them.
        Matrix4x4 World(Vector3 local)
        {
            Vector3 x = probe.AxisX.AsVector3(), y = probe.AxisY.AsVector3(), z = probe.AxisZ.AsVector3();
            var at = world.Translation + x * local.X + y * local.Y + z * local.Z;
            return new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, at.X, at.Y, at.Z, 1);
        }
    }

    /// <summary>
    /// The volume of a Force zone in the node's frame, with arrows along its direction, or out of or into its centre as it
    /// pushes. Drag zones have no arrows.
    /// </summary>
    private static void ForceZoneOutline(ForceZoneSettings zone, Matrix4x4 world, Vector4 color)
    {
        var half = zone.Size * 0.5f;
        if (zone.Shape == ForceZoneShape.Box) LocalBox(world, half, color);
        else
        {
            var straight = zone.Shape == ForceZoneShape.Capsule ? MathF.Max(0, zone.Height * 0.5f - zone.Radius) : 0;
            half = new(zone.Radius, zone.Radius + straight, zone.Radius);
            Ring(Vector3.UnitX, Vector3.UnitZ, straight);
            if (straight > 0) Ring(Vector3.UnitX, Vector3.UnitZ, -straight);
            Ring(Vector3.UnitX, Vector3.UnitY, straight);
            Ring(Vector3.UnitZ, Vector3.UnitY, straight);
        }
        if (zone.HasDirection && zone.Direction.LengthSquared() > 1e-12f)
        {
            // Three arrows side by side across the direction, reversed by a negative strength.
            var along = Vector3.Normalize(zone.Direction) * (zone.Strength < 0 ? -1 : 1);
            var side = Vector3.Cross(along, MathF.Abs(along.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            var length = MathF.Min(half.X, MathF.Min(half.Y, half.Z)) * 0.6f;
            length = MathF.Max(length, Vector3.Dot(Vector3.Abs(along), half) * 0.6f);
            var gap = Vector3.Normalize(side) * (Vector3.Dot(Vector3.Abs(Vector3.Normalize(side)), half) * 0.5f);
            for (var lane = -1; lane <= 1; lane++) Arrow(gap * lane - along * length, gap * lane + along * length);
        }
        else if (zone.Mode is ForceZoneMode.Radial or ForceZoneMode.GravityWell)
        {
            var outwards = zone.Mode == ForceZoneMode.Radial == zone.Strength >= 0;
            foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            foreach (var sign in new[] { -1, 1 })
            {
                var (near, far) = (axis * half * (0.25f * sign), axis * half * (0.75f * sign));
                if (outwards) Arrow(near, far);
                else Arrow(far, near);
            }
        }

        // An ellipse through both axes; "straight" pulls its halves apart along Y into a capsule's outline.
        void Ring(Vector3 u, Vector3 v, float straight)
        {
            const int sides = 48;
            Vector3 At(int i)
            {
                var (sin, cos) = MathF.SinCos(i * MathF.Tau / sides);
                var lift = v == Vector3.UnitY ? (i % sides <= sides / 2 ? straight : -straight) : straight;
                return Vector3.Transform((u * cos + v * sin) * zone.Radius + Vector3.UnitY * lift, world);
            }
            for (var i = 0; i < sides; i++) DebugDraw.Line(At(i), At(i + 1), color);
        }

        void Arrow(Vector3 from, Vector3 to)
        {
            var (tail, tip) = (Vector3.Transform(from, world), Vector3.Transform(to, world));
            var way = tip - tail;
            if (way.LengthSquared() < 1e-10f) return;
            var barb = Vector3.Normalize(Vector3.Cross(way, MathF.Abs(way.Y) < 0.9f * way.Length() ? Vector3.UnitY : Vector3.UnitX)) * (way.Length() * 0.12f);
            DebugDraw.Line(tail, tip, color);
            DebugDraw.Line(tip, tip - way * 0.2f + barb, color);
            DebugDraw.Line(tip, tip - way * 0.2f - barb, color);
        }
    }

    /// <summary>The Fill box, the kill box (Bounds) and the pouring direction of a Fluid, all in the node's frame.</summary>
    private static void FluidOutline(FluidSettings fluid, Matrix4x4 world, bool selected)
    {
        var color = selected ? WaterColor : WaterColor with { W = 0.45f };
        if (fluid.Fill == FluidFill.Box) LocalBox(world, fluid.Size * 0.5f, color);
        if (selected) LocalBox(world, fluid.Bounds, WaterColor with { W = 0.3f });
        if (fluid.EmissionRate <= 0) return;
        var direction = Vector3.TransformNormal(-Vector3.UnitZ, world);
        if (direction.LengthSquared() == 0) return;
        direction = Vector3.Normalize(direction);
        var length = Math.Clamp(fluid.EmissionSpeed * 0.25f, 0.2f, 2);
        DebugDraw.Circle(world.Translation, direction, MathF.Max(fluid.EmissionRadius, 0.02f), color);
        DebugDraw.Line(world.Translation, world.Translation + direction * length, color);
        Cone(world.Translation + direction * length, -direction, 0.12f, 0.35f, color);
    }

    private static void LocalBox(Matrix4x4 world, Vector3 half, Vector4 color)
    {
        Vector3 Corner(int i) => Vector3.Transform(new Vector3((i & 1) == 0 ? -half.X : half.X, (i & 2) == 0 ? -half.Y : half.Y,
            (i & 4) == 0 ? -half.Z : half.Z), world);
        for (var i = 0; i < 8; i++)
            for (var bit = 1; bit < 8; bit <<= 1)
                if ((i & bit) == 0) DebugDraw.Line(Corner(i), Corner(i | bit), color);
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
