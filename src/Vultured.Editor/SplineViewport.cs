using System.Numerics;
using ImGuiNET;
using Vultured.Splines;

namespace Vultured.Editor;

/// <summary>What of a control point the mouse holds. <see cref="Edge"/> is the side of the path: its distance is the width there and its turn the roll.</summary>
internal enum SplineHandle { Point, X, Y, Z, In, Out, Edge }

internal sealed partial class EditorApp
{
    private static readonly Vector4 SplineColor = new(0.45f, 0.95f, 0.65f, 1);

    private sealed record SplineDrag(Guid Node, int Point, SplineHandle Handle, SplinePoint Initial, Vector3 From, Vector3 Grabbed)
    {
        public bool Changed { get; set; }
    }

    private SplineDrag? _splineDrag;
    /// <summary>The control point with the handles.</summary>
    private int _splinePoint;

    /// <summary>
    /// The control points of a selected spline. The selected one has an arrow for each axis of the world, a handle at the side
    /// of the path for width and roll, and on a Bézier curve its two tangents; dragging the point itself slides it over the
    /// terrain. Ctrl+click on the curve adds a point. Returns whether a handle has the mouse, so the click selects nothing.
    /// </summary>
    private bool DrawSplineHandles(Node node, ImDrawListPtr draw, Vector2 origin, Vector2 size, Vector2 mouse, bool canStart)
    {
        if (_splineDrag is { } held && (held.Node != node.Id || !ImGui.IsMouseDown(ImGuiMouseButton.Left) || held.Point >= node.Components!.Path!.Points.Length))
        {
            // The mesh takes longer than the ground, so it follows when the point is let go.
            if (held.Changed) Try(() => _graphics.Bind(_editScene));
            _splineDrag = null;
        }
        var path = node.Components!.Path!;
        var world = node.WorldMatrix;
        if (!Matrix4x4.Invert(world, out var inverse)) return false;
        _splinePoint = Math.Clamp(_splinePoint, 0, path.Points.Length - 1);
        var ray = _viewCamera.ScreenPointToRay(mouse, size);
        var idle = _splineDrag is null;

        (SplineHandle Handle, int Point, Vector3 At)? hover = null;
        for (var index = 0; index < path.Points.Length; index++)
        {
            var at = Vector3.Transform(path.Points[index].Position, world);
            Handle(SplineHandle.Point, index, at, index == _splinePoint ? Accent : SplineColor, index == _splinePoint ? 7 : 5);
        }
        var point = path.Points[_splinePoint];
        var place = Vector3.Transform(point.Position, world);
        var reach = Vector3.Distance(place, _viewCamera.Position) * 0.12f;
        foreach (var (handle, axis, color) in new[] { (SplineHandle.X, Vector3.UnitX, new Vector4(1, 0.35f, 0.35f, 1)), (SplineHandle.Y, Vector3.UnitY, new(0.45f, 1, 0.4f, 1)), (SplineHandle.Z, Vector3.UnitZ, new(0.4f, 0.6f, 1, 1)) })
        {
            Stem(place, place + axis * reach, color);
            Handle(handle, _splinePoint, place + axis * reach, color, 5);
        }
        var frame = _previewCurve is { } curve && ReferenceEquals(_previewPath, path) ? curve.GetFrame(_splinePoint) : ScenePaths.Curve(path).GetFrame(_splinePoint);
        var side = Vector3.Transform(point.Position + frame.Right * path.Width * 0.5f * point.Scale, world);
        Stem(place, side, CableColor);
        Handle(SplineHandle.Edge, _splinePoint, side, CableColor, 5);
        if (path.Type == SplineType.Bezier)
            foreach (var (handle, offset) in new[] { (SplineHandle.In, point.HandleIn), (SplineHandle.Out, point.HandleOut) })
            {
                var at = Vector3.Transform(point.Position + offset, world);
                Stem(place, at, SplineColor);
                Handle(handle, _splinePoint, at, SplineColor, 4);
            }

        var input = ImGui.GetIO();
        if (idle && hover is { } grabbed && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            _splinePoint = grabbed.Point;
            if (Touch(grabbed.Handle, grabbed.At, Vector3.Transform(path.Points[grabbed.Point].Position, world)) is { } touched)
                _splineDrag = new(node.Id, grabbed.Point, grabbed.Handle, path.Points[grabbed.Point], grabbed.At, touched);
        }
        else if (idle && canStart && input.KeyCtrl && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && NearCurve() is { } spot)
        {
            Try(() => MutateNode($"Add a point to {node.Name}", node, () =>
            {
                var (longer, index) = TerrainPathEditing.Insert(path, spot);
                node.Components = node.Components! with { Path = longer };
                _graphics.Bind(_editScene);
                _splinePoint = index;
            }));
            return true;
        }
        if (_splineDrag is { } drag && (drag.Changed || ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            && Touch(drag.Handle, drag.From, Vector3.Transform(drag.Initial.Position, world)) is { } now)
        {
            var moved = Dragged(drag, now);
            if (moved != path.Points[drag.Point]) Try(() =>
            {
                MutateNode($"Move a point of {node.Name}", node, () =>
                {
                    var next = TerrainPathEditing.Set(path, drag.Point, moved);
                    next.Validate();
                    node.Components = node.Components! with { Path = next };
                }, mergeUndo: drag.Changed);
                drag.Changed = true;
            });
        }
        return _splineDrag is not null || hover is not null;

        void Stem(Vector3 from, Vector3 to, Vector4 color)
        {
            var (a, b) = (_viewCamera.WorldToScreenPoint(from, size), _viewCamera.WorldToScreenPoint(to, size));
            if (a.InDepthRange && b.InDepthRange) draw.AddLine(origin + a.Position, origin + b.Position, Color(color with { W = 0.8f }), 2 * Scale);
        }

        void Handle(SplineHandle handle, int index, Vector3 at, Vector4 color, float radius)
        {
            var spot = _viewCamera.WorldToScreenPoint(at, size);
            if (!spot.InDepthRange) return;
            var over = idle && canStart && !ImGui.GetIO().KeyCtrl && Vector2.Distance(spot.Position, mouse) < 9 * Scale;
            // The arrows and the tangents lie over the points, and come later.
            if (over) hover = (handle, index, at);
            if (over || _splineDrag is { } active && active.Handle == handle && active.Point == index) radius += 2;
            draw.AddCircleFilled(origin + spot.Position, radius * Scale, Color(color));
            draw.AddCircle(origin + spot.Position, radius * Scale, Color(new(0.07f, 0.10f, 0.14f, 0.95f)));
        }

        // Where the mouse is on what the handle moves along: an axis, the ground, or a plane.
        Vector3? Touch(SplineHandle handle, Vector3 at, Vector3 middle)
        {
            if (handle is SplineHandle.X or SplineHandle.Y or SplineHandle.Z)
            {
                var axis = handle switch { SplineHandle.X => Vector3.UnitX, SplineHandle.Y => Vector3.UnitY, _ => Vector3.UnitZ };
                // The plane through the axis that faces the camera most.
                var facing = Vector3.Cross(axis, Vector3.Cross(ray.Direction, axis));
                return Plane(at, facing) is { } hit ? at + axis * Vector3.Dot(hit - at, axis) : null;
            }
            if (handle == SplineHandle.Edge) return Plane(middle, Vector3.TransformNormal(ScenePaths.Curve(path).GetTangent(_splinePoint), world));
            // The ground before the spline shaped it, or the point would never leave the height it levels the terrain to.
            if (handle == SplineHandle.Point && Renderer.Terrain?.Heightfield.Under(node.Id) is { } ground
                && ground.Raycast(ray.Origin, ray.Direction, _viewCamera.Far, out var distance, throughHoles: true)) return ray.GetPoint(distance);
            return Plane(at, handle == SplineHandle.Point ? Vector3.UnitY : _viewCamera.Forward);
        }

        Vector3? Plane(Vector3 through, Vector3 normal)
        {
            var facing = Vector3.Dot(ray.Direction, normal);
            if (MathF.Abs(facing) < 1e-4f * normal.Length()) return null;
            var distance = Vector3.Dot(through - ray.Origin, normal) / facing;
            return distance > 0 && distance < _viewCamera.Far ? ray.GetPoint(distance) : null;
        }

        SplinePoint Dragged(SplineDrag drag, Vector3 now)
        {
            var start = drag.Initial;
            if (drag.Handle == SplineHandle.Edge)
            {
                // The handle stands at the side, so its distance is half the width there and its height over the point the roll.
                var tangent = ScenePaths.Curve(path).GetTangent(drag.Point);
                var right = Vector3.Cross(tangent, Vector3.UnitY);
                var offset = Vector3.Transform(now, inverse) - start.Position;
                if (right.LengthSquared() < 1e-6f) return start with { Scale = Math.Clamp(offset.Length() * 2 / path.Width, 0.05f, 100) };
                right = Vector3.Normalize(right);
                var up = Vector3.Cross(right, tangent);
                var roll = input.KeyShift ? start.Roll : -MathF.Atan2(Vector3.Dot(offset, up), MathF.Max(Vector3.Dot(offset, right), 0.01f));
                return start with { Scale = Math.Clamp(offset.Length() * 2 / path.Width, 0.05f, 100), Roll = path.Level ? roll : start.Roll };
            }
            var by = now - drag.Grabbed;
            // Over the terrain the height over the ground stays, so the difference between two hits is what to add.
            var shift = Vector3.TransformNormal(by, inverse);
            return drag.Handle switch
            {
                SplineHandle.In => start with { HandleIn = start.HandleIn + shift },
                SplineHandle.Out => start with { HandleOut = start.HandleOut + shift },
                _ => start with { Position = start.Position + shift },
            };
        }

        Vector3? NearCurve()
        {
            var curve = ScenePaths.Curve(path);
            var steps = Math.Clamp(curve.SegmentCount * 24, 24, 1024);
            var best = 12 * Scale;
            Vector3? nearest = null;
            for (var i = 0; i <= steps; i++)
            {
                var local = curve.GetPosition(curve.MaxParameter * i / steps);
                var spot = _viewCamera.WorldToScreenPoint(Vector3.Transform(local, world), size);
                if (!spot.InDepthRange || Vector2.Distance(spot.Position, mouse) is var away && away >= best) continue;
                (best, nearest) = (Vector2.Distance(spot.Position, mouse), local);
            }
            return nearest;
        }
    }
}
