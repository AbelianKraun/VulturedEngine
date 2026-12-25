using System.Numerics;
using System.Text.Json.Nodes;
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

    /// <summary>The part of the gizmo a drag holds: an arrow, a plane square, a rotation ring, the uniform-scale centre, a Rect handle, a vertex (V), or the pivot of a sprite.</summary>
    private enum GizmoHandle { Axis, Plane, Ring, Uniform, Rect, Vertex, Pivot }

    /// <param name="Axis">The arrow or ring axis, or the plane square's normal.</param>
    /// <param name="RectA">For a Rect handle, its side along the rect's first axis (−1, 0, +1); (0, 0) is the body.</param>
    private readonly record struct GizmoPick(GizmoHandle Handle, TransformTool Operation, Vector3 Axis, Vector2 ScreenAxis, int RectA = 0, int RectB = 0);

    /// <param name="Start">The world point the drag grabbed: on the plane or rect, or the vertex being snapped.</param>
    /// <param name="Up">The active node's world up at the start, which surface snapping turns to the normal.</param>
    /// <param name="Moving">Every node that moves with the drag, children included, so rays under the cursor skip them.</param>
    private sealed record TransformDrag(TransformGesture Gesture, Node[] Targets, SceneEditState Before, GizmoPick Pick, Vector3 Pivot,
        Quaternion Orientation, float Length, Vector2 Mouse, Vector3 Start, Vector3 Up, HashSet<Node> Moving)
    {
        public ColliderGizmoDrag? Linear { get; init; }
        public GizmoRect Rect { get; init; }
        /// <summary>In the 2D mode, the sprite whose own sides or pivot the drag moves in place of <see cref="Gesture"/>.</summary>
        public SpriteGesture? Sprite { get; init; }
        /// <summary>The side of that sprite the handle is on, in its own space.</summary>
        public (int A, int B) Side { get; init; }
        /// <summary>From where the pointer took the handle to the handle.</summary>
        public Vector2 Grab { get; init; }
        /// <summary>The component icon under the pointer when it pressed.</summary>
        public Guid? Icon { get; init; }
        /// <summary>Whether the pointer left the spot it pressed. Until then a handle that <see cref="WaitsToMove"/> does nothing.</summary>
        public bool Moved { get; set; }
        /// <summary>Whether the handle covers objects that a click means to select, or a plane whose snapping would move the selection on the press.</summary>
        public bool WaitsToMove => Inside || Pick.Handle == GizmoHandle.Plane;
        public bool Inside => Pick is { Handle: GizmoHandle.Rect, RectA: 0, RectB: 0 };
        public Vector3? PreviousRadial { get; set; }
        public float Angle { get; set; }
        public float LastAmount { get; set; }
        public Vector3 Current { get; set; } = Start;
        /// <summary>In Play, the targets as the drag found them and as it last left them; the game may move them in between.</summary>
        public JsonObject[]? LiveBefore { get; init; }
        public JsonObject[]? LiveAfter { get; set; }
    }

    private TransformDrag? _transformDrag;
    private TransformTool _transformTool = TransformTool.Move;
    private bool _localAxes;
    private bool _snapTransforms;
    private readonly List<SceneHit> _rayHits = [];

    /// <summary>Increment snapping: always on from the Snap popup, or while Ctrl is held without Shift (Ctrl+Shift snaps to surfaces).</summary>
    private bool SnapIncrements => _snapTransforms || ImGui.GetIO() is { KeyCtrl: true, KeyShift: false };

    private void DrawTransformGizmo(Node[] selected, Node active, Vector2 viewportOrigin, Vector2 size, bool canStart, ImDrawListPtr draw, Guid? icon)
    {
        var roots = EditorSelection.Roots(selected, _selection.Ids).ToArray();
        var mouse = ImGui.GetIO().MousePos - viewportOrigin;
        if (_transformDrag is { Pick.Handle: GizmoHandle.Vertex } snapping)
        {
            DrawVertexMarker(draw, viewportOrigin, size, snapping.Current);
            return;
        }
        if (_transformDrag is null && _transformTool is TransformTool.Move or TransformTool.Transform && ShortcutHeld(EditorCommand.VertexSnap)
            && DrawVertexSnap(roots, active, mouse, viewportOrigin, size, canStart, draw)) return;

        var pivot = _transformDrag?.Gesture.CurrentPivot ?? GizmoPivot(roots, active);
        var origin = _viewCamera.WorldToScreenPoint(pivot, size);
        if (!origin.InDepthRange) return;
        var length = _transformDrag?.Length ?? _viewCamera.FrustumHeightAt(origin.ViewDistance) * 0.12f;
        var rotation = _transformDrag?.Orientation ?? (_localAxes ? TransformGesture.WorldRotation(active) : Quaternion.Identity);
        var tool = _transformTool;
        var dragging = _transformDrag?.Pick;
        var picking = canStart && _transformDrag is null;
        var closest = 8 * Scale;
        GizmoPick? picked = null;
        GizmoRect? rect = null;

        var flat = tool == TransformTool.Rect ? FlatSprite(roots) : null;
        if (tool == TransformTool.Rect) rect = DrawRect(roots, flat is null ? rotation : TransformGesture.WorldRotation(roots[0]));
        else
        {
            if (tool is TransformTool.Rotate or TransformTool.Transform) DrawRings(tool == TransformTool.Transform ? length * 1.15f : length);
            if (tool is TransformTool.Move or TransformTool.Transform) DrawPlanes();
            if (tool is TransformTool.Move or TransformTool.Scale or TransformTool.Transform) DrawArrows(tool == TransformTool.Scale ? TransformTool.Scale : TransformTool.Move);
            if (tool is TransformTool.Scale or TransformTool.Transform) DrawUniform();
        }
        if (picked is not { } pick) return;
        draw.AddCircle(viewportOrigin + mouse, 4 * Scale, Color(Vector4.One));
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            Try(() => StartTransformDrag(pick, roots, active, pick.Handle == GizmoHandle.Ring && flat is not null ? roots[0].WorldMatrix.Translation : pivot,
                rotation, length, mouse, size, rect, sprite: flat, icon: icon));

        bool Held(GizmoHandle handle, Vector3 axis) =>
            dragging is { } held && held.Handle == handle && Vector3.Dot(held.Axis, axis) > 0.999f;

        void Offer(GizmoPick candidate, float distance)
        {
            if (!picking || !float.IsFinite(distance) || distance >= closest) return;
            closest = distance;
            picked = candidate;
        }

        void DrawRings(float radius)
        {
            const int segments = 48;
            for (var index = View2D ? 2 : 0; index < Axes.Length; index++)
            {
                var axis = Vector3.Transform(Axes[index].Direction, rotation);
                var shade = Color(Held(GizmoHandle.Ring, axis) ? Vector4.One : Axes[index].Color);
                var u = Vector3.Transform(Axes[(index + 1) % Axes.Length].Direction, rotation);
                var v = Vector3.Cross(axis, u);
                var previous = _viewCamera.WorldToScreenPoint(pivot + u * radius, size);
                for (var segment = 1; segment <= segments; segment++)
                {
                    var angle = segment * (MathF.Tau / segments);
                    var next = _viewCamera.WorldToScreenPoint(pivot + (u * MathF.Cos(angle) + v * MathF.Sin(angle)) * radius, size);
                    if (previous.InDepthRange && next.InDepthRange)
                    {
                        var span = (next.Position - previous.Position) * (segments / MathF.Tau);
                        if (span.LengthSquared() >= 1)
                            Offer(new(GizmoHandle.Ring, TransformTool.Rotate, axis, span),
                                TransformGesture.DistanceToSegment(mouse, previous.Position, next.Position));
                        draw.AddLine(viewportOrigin + previous.Position, viewportOrigin + next.Position, shade, (Held(GizmoHandle.Ring, axis) ? 3 : 2) * Scale);
                    }
                    previous = next;
                }
            }
        }

        void DrawArrows(TransformTool operation)
        {
            for (var index = 0; index < Axes.Length; index++)
            {
                var (direction, color, label) = Axes[index];
                var axis = Vector3.Transform(direction, rotation);
                var held = Held(GizmoHandle.Axis, axis);
                var shade = Color(held ? Vector4.One : color);
                var tip = _viewCamera.WorldToScreenPoint(pivot + axis * length, size);
                var screenAxis = tip.Position - origin.Position;
                if (!tip.InDepthRange || screenAxis.LengthSquared() < 36) continue;
                Offer(new(GizmoHandle.Axis, operation, axis, screenAxis),
                    TransformGesture.DistanceToSegment(mouse, origin.Position + screenAxis * 0.18f, tip.Position));
                draw.AddLine(viewportOrigin + origin.Position, viewportOrigin + tip.Position, shade, (held ? 3 : 2) * Scale);
                var unit = Vector2.Normalize(screenAxis);
                var side = new Vector2(-unit.Y, unit.X);
                var end = viewportOrigin + tip.Position;
                if (operation == TransformTool.Move)
                    draw.AddTriangleFilled(end, end + (-unit * 11 + side * 4) * Scale, end + (-unit * 11 - side * 4) * Scale, shade);
                else draw.AddRectFilled(end - new Vector2(4 * Scale), end + new Vector2(4 * Scale), shade);
                draw.AddText(end + new Vector2(5, -9) * Scale, shade, label);
            }
        }

        // Unity's plane squares: between two arrows, on the side facing the camera, coloured by the axis they hold still.
        void DrawPlanes()
        {
            var toEye = _viewCamera.Projection == ProjectionMode.Orthographic ? -_viewCamera.Forward : _viewCamera.Position - pivot;
            Span<Vector2> corners = stackalloc Vector2[4];
            for (var index = 0; index < Axes.Length; index++)
            {
                var normal = Vector3.Transform(Axes[index].Direction, rotation);
                if (MathF.Abs(Vector3.Dot(Vector3.Normalize(toEye), normal)) < 0.15f) continue;
                var a = Vector3.Transform(Axes[(index + 1) % 3].Direction, rotation);
                var b = Vector3.Transform(Axes[(index + 2) % 3].Direction, rotation);
                a *= Vector3.Dot(a, toEye) >= 0 ? 1 : -1;
                b *= Vector3.Dot(b, toEye) >= 0 ? 1 : -1;
                var visible = true;
                for (var corner = 0; corner < 4; corner++)
                {
                    var (sa, sb) = corner switch { 0 => (0.2f, 0.2f), 1 => (0.45f, 0.2f), 2 => (0.45f, 0.45f), _ => (0.2f, 0.45f) };
                    var point = _viewCamera.WorldToScreenPoint(pivot + (a * sa + b * sb) * length, size);
                    visible &= point.InDepthRange;
                    corners[corner] = point.Position;
                }
                if (!visible) continue;
                var held = Held(GizmoHandle.Plane, normal);
                var color = Axes[index].Color;
                draw.AddQuadFilled(viewportOrigin + corners[0], viewportOrigin + corners[1], viewportOrigin + corners[2], viewportOrigin + corners[3],
                    Color(color with { W = held ? 0.75f : 0.3f }));
                draw.AddQuad(viewportOrigin + corners[0], viewportOrigin + corners[1], viewportOrigin + corners[2], viewportOrigin + corners[3],
                    Color(held ? Vector4.One : color), 1.5f * Scale);
                if (picking && TransformGesture.InsideQuad(mouse, corners))
                    Offer(new(GizmoHandle.Plane, TransformTool.Move, normal, Vector2.Zero), 1);
            }
        }

        void DrawUniform()
        {
            var held = dragging?.Handle == GizmoHandle.Uniform;
            var center = viewportOrigin + origin.Position;
            draw.AddRectFilled(center - new Vector2(5 * Scale), center + new Vector2(5 * Scale), Color(held ? Vector4.One : new Vector4(0.85f, 0.85f, 0.85f, 1)));
            var distance = Vector2.Distance(mouse, origin.Position);
            if (distance < 9 * Scale) Offer(new(GizmoHandle.Uniform, TransformTool.Scale, Vector3.Zero, Vector2.Zero), distance * 0.1f);
        }

        GizmoRect? DrawRect(Node[] nodes, Quaternion frame)
        {
            // A sprite of a few pixels keeps its own size in the 2D mode, and a node that draws nothing gets some to grab.
            var fitted = !View2D ? GizmoRect.Fit(RectPoints(nodes), frame, _viewCamera.Forward)
                : GizmoRect.Fit(flat is { } own ? Corners(nodes[0], own) : RectPoints(nodes), frame, _viewCamera.Forward, flat is null ? 40 * Scale * _viewCamera.OrthographicSize / size.Y : 1e-5f);
            Span<Vector2> corners = stackalloc Vector2[4];
            (int A, int B)[] cornerSides = [(-1, -1), (1, -1), (1, 1), (-1, 1)];
            for (var corner = 0; corner < 4; corner++)
            {
                var point = _viewCamera.WorldToScreenPoint(fitted.Point(fitted.Handle(cornerSides[corner].A, cornerSides[corner].B)), size);
                if (!point.InDepthRange) return null;
                corners[corner] = point.Position;
            }
            var outline = Color(new Vector4(1, 1, 1, 0.9f));
            draw.AddQuad(viewportOrigin + corners[0], viewportOrigin + corners[1], viewportOrigin + corners[2], viewportOrigin + corners[3], outline, 1.5f * Scale);
            if (picking && TransformGesture.InsideQuad(mouse, corners))
                Offer(new(GizmoHandle.Rect, TransformTool.Rect, fitted.Normal, Vector2.Zero), 7.9f * Scale);
            for (var a = -1; a <= 1; a++)
            for (var b = -1; b <= 1; b++)
            {
                if (a == 0 && b == 0) continue;
                var point = _viewCamera.WorldToScreenPoint(fitted.Point(fitted.Handle(a, b)), size).Position;
                var held = dragging is { Handle: GizmoHandle.Rect } d && d.RectA == a && d.RectB == b;
                var radius = (a != 0 && b != 0 ? 4.5f : 3.5f) * Scale;
                draw.AddCircleFilled(viewportOrigin + point, radius, Color(held ? Accent : Vector4.One));
                draw.AddCircle(viewportOrigin + point, radius, Color(new Vector4(0.1f, 0.12f, 0.16f, 1)));
                Offer(new(GizmoHandle.Rect, TransformTool.Rect, fitted.Normal, Vector2.Zero, a, b), Vector2.Distance(mouse, point));
            }
            if (View2D) DrawRectExtras(nodes, corners);
            return fitted;
        }

        // In the 2D mode: turn from just outside a corner, and move the pivot of a sprite.
        void DrawRectExtras(Node[] nodes, ReadOnlySpan<Vector2> corners)
        {
            if (!TransformGesture.InsideQuad(mouse, corners))
                foreach (var corner in corners)
                    if (Vector2.Distance(mouse, corner) <= 22 * Scale) Offer(new(GizmoHandle.Ring, TransformTool.Rotate, Vector3.UnitZ, Vector2.UnitX), 7.95f * Scale);
            if (picked is { Handle: GizmoHandle.Ring })
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                draw.AddCircle(viewportOrigin + mouse, 9 * Scale, Color(Accent), 0, 1.5f * Scale);
            }
            if (flat is null || MathF.Min(Vector2.Distance(corners[0], corners[1]), Vector2.Distance(corners[1], corners[2])) < 40 * Scale) return;
            var at = _viewCamera.WorldToScreenPoint(nodes[0].WorldMatrix.Translation, size).Position;
            var held = dragging?.Handle == GizmoHandle.Pivot;
            draw.AddCircle(viewportOrigin + at, 5 * Scale, Color(held ? Vector4.One : Accent), 0, 2 * Scale);
            draw.AddCircleFilled(viewportOrigin + at, 1.5f * Scale, Color(held ? Vector4.One : Accent));
            if (Vector2.Distance(mouse, at) <= 6 * Scale) Offer(new(GizmoHandle.Pivot, TransformTool.Rect, Vector3.UnitZ, Vector2.Zero), 0);
        }
    }

    /// <summary>The corners of the selection's mesh boxes, in world space, or the nodes' positions when none has a mesh.</summary>
    private static List<Vector3> RectPoints(IEnumerable<Node> roots)
    {
        var points = new List<Vector3>();
        foreach (var root in roots) Visit(root);
        if (points.Count == 0) points.AddRange(roots.Select(root => root.WorldMatrix.Translation));
        return points;

        void Visit(Node node)
        {
            if (!node.Visible) return;
            if (node.Runtime.SpriteRig is { Bounds: { IsEmpty: false } bones })
                foreach (var corner in new[] { bones.Min, bones.Max, new(bones.Min.X, bones.Max.Y, bones.Min.Z), new(bones.Max.X, bones.Min.Y, bones.Min.Z) }) points.Add(corner);
            if ((node.MeshRenderer?.Mesh?.LocalBox ?? node.Runtime.Sprite?.LocalBox ?? node.Runtime.Tilemap?.LocalBox) is { } box)
            {
                var world = node.WorldMatrix;
                for (var corner = 0; corner < 8; corner++)
                    points.Add(Vector3.Transform(new Vector3(corner & 1, (corner >> 1) & 1, corner >> 2) * box.Size + box.Min, world));
            }
            foreach (var child in node.Children) Visit(child);
        }
    }

    private static IEnumerable<Node> Subtree(Node node) => [node, .. node.Children.SelectMany(Subtree)];

    private void StartTransformDrag(GizmoPick pick, Node[] roots, Node active, Vector3 pivot, Quaternion rotation, float length,
        Vector2 mouse, Vector2 size, GizmoRect? rect, Vector3? grabbed = null, (Vector2 Min, Vector2 Size)? sprite = null, Guid? icon = null)
    {
        var ray = _viewCamera.ScreenPointToRay(mouse, size);
        var start = grabbed ?? pivot;
        if (pick.Handle is GizmoHandle.Plane or GizmoHandle.Rect)
        {
            var plane = pick.Handle == GizmoHandle.Rect ? rect!.Value.Plane : new Plane(pick.Axis, -Vector3.Dot(pick.Axis, pivot));
            if (!ray.Intersects(plane, out var t)) return;
            start = ray.GetPoint(t);
        }
        var axis = pick.Handle is GizmoHandle.Axis or GizmoHandle.Ring ? pick.Axis : Vector3.Zero;
        var operation = pick.Operation is TransformTool.Rect ? TransformTool.Move : pick.Operation;
        var gesture = sprite is { } box && (pick.Handle == GizmoHandle.Pivot || pick is { Handle: GizmoHandle.Rect } and not { RectA: 0, RectB: 0 }) ? new SpriteGesture(roots[0], box) : null;
        var (side, grab) = ((0, 0), Vector2.Zero);
        if (gesture is not null)
        {
            var handle = pick.Handle == GizmoHandle.Pivot ? roots[0].WorldMatrix.Translation : rect!.Value.Point(rect.Value.Handle(pick.RectA, pick.RectB));
            grab = new Vector2(handle.X, handle.Y) - SceneView2D.Point(_viewCamera, mouse, size);
            // A mirrored node has its left side on the right.
            if (Matrix4x4.Invert(roots[0].WorldMatrix, out var inverse) && Vector3.Transform(handle, inverse) is var local)
                side = (Side(local.X, sprite!.Value.Min.X, sprite.Value.Size.X), Side(local.Y, sprite.Value.Min.Y, sprite.Value.Size.Y));
        }
        var targets = gesture?.Nodes ?? roots;
        _transformDrag = new(new TransformGesture(roots, pivot, axis, operation), targets, SceneEditState.Capture(_editScene, targets), pick, pivot,
            rotation, length, mouse, start, Vector3.Transform(Vector3.UnitY, TransformGesture.WorldRotation(active)),
            roots.SelectMany(Subtree).ToHashSet())
        {
            LiveBefore = _play is null ? null : [.. targets.Select(LiveEditing.Save)],
            Linear = pick.Handle == GizmoHandle.Axis ? ColliderGizmoDrag.Start(ColliderGizmoHandle.MoveX, pivot, pick.Axis, ray) : null,
            Rect = rect ?? default,
            Sprite = gesture, Side = side, Grab = grab, Icon = icon,
            PreviousRadial = pick.Handle == GizmoHandle.Ring ? RotationRadial(pivot, pick.Axis, mouse, size) : null,
        };

        static int Side(float at, float min, float length) => (at - min) / length is var part && part < 0.25f ? -1 : part > 0.75f ? 1 : 0;
    }

    /// <summary>V held: the gizmo jumps to the selection's vertex nearest the cursor, and a drag from there snaps it onto other meshes' vertices. False without a vertex to take.</summary>
    private bool DrawVertexSnap(Node[] roots, Node active, Vector2 mouse, Vector2 viewportOrigin, Vector2 size, bool canStart, ImDrawListPtr draw)
    {
        if (TransformSnapping.NearestVertex(TransformSnapping.Meshes(roots), _viewCamera, size, mouse) is not { } vertex) return false;
        DrawVertexMarker(draw, viewportOrigin, size, vertex);
        if (canStart && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            Try(() => StartTransformDrag(new(GizmoHandle.Vertex, TransformTool.Move, Vector3.Zero, Vector2.Zero), roots, active,
                GizmoPivot(roots, active), Quaternion.Identity, 1, mouse, size, null, vertex));
        return true;
    }

    private void DrawVertexMarker(ImDrawListPtr draw, Vector2 viewportOrigin, Vector2 size, Vector3 vertex)
    {
        var point = _viewCamera.WorldToScreenPoint(vertex, size);
        if (!point.InDepthRange) return;
        var center = viewportOrigin + point.Position;
        draw.AddRectFilled(center - new Vector2(5 * Scale), center + new Vector2(5 * Scale), Color(Accent));
        draw.AddRect(center - new Vector2(5 * Scale), center + new Vector2(5 * Scale), Color(Vector4.One), 0, ImDrawFlags.None, 1.5f * Scale);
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
            if (drag.Sprite is { } sprite) sprite.Cancel();
            else drag.Gesture.Apply(0);
            FollowDrag(drag);
            _transformDrag = null;
            return;
        }

        var mouse = ImGui.GetIO().MousePos - origin;
        var ray = _viewCamera.ScreenPointToRay(mouse, size);
        if (View2D || drag.WaitsToMove)
        {
            drag.Moved |= Vector2.Distance(mouse, drag.Mouse) > 2 * Scale;
            if (!drag.Moved)
            {
                if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) return;
                _transformDrag = null;
                if (drag.Inside || drag.Pick.Handle == GizmoHandle.Pivot) SelectAt(mouse, size, drag.Icon, MouseSelectionMode());
                return;
            }
        }
        switch (drag.Pick.Handle)
        {
            case GizmoHandle.Axis:
                DragAxis(drag, mouse, ray);
                break;
            case GizmoHandle.Plane:
                if (SnapToSurface(drag, ray)) break;
                var plane = new Plane(drag.Pick.Axis, -Vector3.Dot(drag.Pick.Axis, drag.Start));
                if (ray.Intersects(plane, out var t)) drag.Gesture.Translate(SnapOffset(drag, ray.GetPoint(t) - drag.Start, drag.Pick.Axis));
                break;
            case GizmoHandle.Ring:
                var angle = Vector2.Dot(mouse - drag.Mouse, drag.Pick.ScreenAxis) / drag.Pick.ScreenAxis.LengthSquared();
                if (drag.PreviousRadial is { } previous)
                {
                    if (RotationRadial(drag.Pivot, drag.Pick.Axis, mouse, size) is { } next)
                    {
                        drag.Angle += TransformGesture.SignedAngle(previous, next, drag.Pick.Axis);
                        drag.PreviousRadial = next;
                    }
                    angle = drag.Angle;
                }
                if (SnapIncrements) angle = TransformSnapping.Increment(angle, _preferences.SnapRotate * (MathF.PI / 180));
                if (float.IsFinite(angle)) drag.Gesture.Apply(angle);
                break;
            case GizmoHandle.Uniform:
                var moved = mouse - drag.Mouse;
                var amount = (moved.X - moved.Y) / (100 * Scale);
                if (SnapIncrements) amount = TransformSnapping.Increment(amount, _preferences.SnapScale);
                drag.Gesture.Apply(amount);
                break;
            case GizmoHandle.Rect when drag.Sprite is { } resized:
                resized.Resize(drag.Side.A, drag.Side.B, SnapPoint(SceneView2D.Point(_viewCamera, mouse, size) + drag.Grab));
                break;
            case GizmoHandle.Pivot when drag.Sprite is { } moving:
                moving.SetPivot(moving.PivotTo(SnapPoint(SceneView2D.Point(_viewCamera, mouse, size) + drag.Grab)));
                break;
            case GizmoHandle.Rect:
                DragRect(drag, ray);
                break;
            case GizmoHandle.Vertex:
                drag.Current = VertexTarget(drag, ray, mouse, size);
                drag.Gesture.Translate(drag.Current - drag.Start);
                break;
        }
        FollowDrag(drag);
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) CommitTransformDrag();
    }

    private void DragAxis(TransformDrag drag, Vector2 mouse, Ray ray)
    {
        var amount = Vector2.Dot(mouse - drag.Mouse, drag.Pick.ScreenAxis) / drag.Pick.ScreenAxis.LengthSquared();
        if (drag.Linear is not null) amount = drag.Linear.TryDelta(ray, out var delta) ? delta / drag.Length : drag.LastAmount;
        drag.LastAmount = amount;
        if (drag.Pick.Operation == TransformTool.Move)
        {
            if (SnapToSurface(drag, ray)) return;
            amount *= drag.Length;
            if (SnapMoves && amount != 0) amount = SnapAmount(drag.Pick.Axis, Vector3.Dot(drag.Pivot, drag.Pick.Axis), amount);
        }
        else if (SnapIncrements) amount = TransformSnapping.Increment(amount, _preferences.SnapScale);
        if (float.IsFinite(amount)) drag.Gesture.Apply(amount);
    }

    /// <summary>
    /// With increment snapping, rounds a move on a plane along each gizmo axis in it: to the world grid with global axes,
    /// or to whole steps from the start with local ones.
    /// </summary>
    private Vector3 SnapOffset(TransformDrag drag, Vector3 offset, Vector3 normal)
    {
        if (!SnapMoves) return offset;
        foreach (var (direction, _, _) in Axes)
        {
            var axis = Vector3.Transform(direction, drag.Orientation);
            if (MathF.Abs(Vector3.Dot(axis, normal)) > 0.5f) continue;
            var value = Vector3.Dot(offset, axis);
            offset += axis * (SnapAmount(axis, Vector3.Dot(drag.Pivot, axis), value) - value);
        }
        return offset;
    }

    private void DragRect(TransformDrag drag, Ray ray)
    {
        var rect = drag.Rect;
        if (!ray.Intersects(rect.Plane, out var t)) return;
        var to = rect.Coordinates(ray.GetPoint(t));
        if (drag.Pick is { RectA: 0, RectB: 0 })
        {
            var moved = to - rect.Coordinates(drag.Start);
            if (_grid2D is { } grid && SnapMoves)
            {
                // The lower left corner of what moves lands on the grid.
                var corners = new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) }.Select(side => rect.Point(rect.Handle(side.Item1, side.Item2))).ToArray();
                var offset = rect.AxisA * moved.X + rect.AxisB * moved.Y;
                drag.Gesture.Translate(new(grid.SnapOffset(new(corners.Min(corner => corner.X), corners.Min(corner => corner.Y)), new(offset.X, offset.Y)), offset.Z));
                return;
            }
            if (SnapIncrements) moved = new(TransformSnapping.Increment(moved.X, _preferences.SnapMove), TransformSnapping.Increment(moved.Y, _preferences.SnapMove));
            drag.Gesture.Translate(rect.AxisA * moved.X + rect.AxisB * moved.Y);
            return;
        }
        if (_grid2D is not null && SnapMoves && rect.Point(to) is var at) to = rect.Coordinates(new(SnapPoint(new(at.X, at.Y)), at.Z));
        else if (SnapIncrements) to = new(TransformSnapping.Increment(to.X, _preferences.SnapMove), TransformSnapping.Increment(to.Y, _preferences.SnapMove));
        var (anchor, factorA, factorB) = rect.Resize(drag.Pick.RectA, drag.Pick.RectB, to);
        drag.Gesture.Stretch(anchor, rect.AxisA, factorA, rect.AxisB, factorB);
    }

    /// <summary>
    /// Ctrl+Shift while moving: the pivot goes onto the surface under the cursor, turned to its normal when the Snap popup
    /// asks. Over empty space the selection stays where it last landed.
    /// </summary>
    private bool SnapToSurface(TransformDrag drag, Ray ray)
    {
        if (ImGui.GetIO() is not { KeyCtrl: true, KeyShift: true }) return false;
        if (FirstHit(ray, drag.Moving) is not { } hit) return true;
        var normal = Vector3.Dot(hit.Normal, ray.Direction) > 0 ? -hit.Normal : hit.Normal;
        var (offset, rotation) = TransformSnapping.OnSurface(drag.Pivot, drag.Up, hit.Point, normal, _preferences.SnapAlignToNormal);
        drag.Gesture.Place(offset, rotation);
        return true;
    }

    /// <summary>The vertex of the mesh under the cursor nearest the cursor, or the cursor on the plane through the grabbed vertex.</summary>
    private Vector3 VertexTarget(TransformDrag drag, Ray ray, Vector2 mouse, Vector2 size)
    {
        if (FirstHit(ray, drag.Moving) is { } hit)
            return hit.Node.MeshRenderer?.Mesh?.Source is { } data
                ? TransformSnapping.NearestVertex([new SnapMesh(hit.Node, hit.Node.WorldMatrix, data)], _viewCamera, size, mouse) ?? hit.Point
                : hit.Point;
        var plane = new Plane(_viewCamera.Forward, -Vector3.Dot(_viewCamera.Forward, drag.Start));
        return ray.Intersects(plane, out var t) ? ray.GetPoint(t) : drag.Current;
    }

    /// <summary>The nearest hit under the cursor on a node outside <paramref name="excluded"/>.</summary>
    private SceneHit? FirstHit(Ray ray, IReadOnlySet<Node> excluded)
    {
        var limit = (_viewCamera.Far - _viewCamera.Near) / MathF.Max(1e-4f, Vector3.Dot(ray.Direction, _viewCamera.Forward));
        _editScene.RaycastAll(ray, _rayHits, limit);
        foreach (var hit in _rayHits)
            if (!excluded.Contains(hit.Node)) return hit;
        return null;
    }

    private void CommitTransformDrag()
    {
        if (_transformDrag is not { } drag) return;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        _transformDrag = null;
        if (_play is not null)
        {
            EndLiveDrag(drag);
            return;
        }
        var after = SceneEditState.Capture(_editScene, drag.Targets);
        var target = drag.Targets.Length == 1 || drag.Sprite is not null ? drag.Targets[0].Name : $"{drag.Targets.Length} objects";
        var action = drag.Pick switch
        {
            { Handle: GizmoHandle.Vertex } => "Snap",
            { Handle: GizmoHandle.Pivot } => "Move the pivot of",
            { Handle: GizmoHandle.Rect, RectA: 0, RectB: 0 } => "Move",
            { Handle: GizmoHandle.Rect } => "Resize",
            _ => drag.Pick.Operation.ToString(),
        };
        _history.EndGesture();
        _history.Record($"{action} {target}", drag.Before, after);
        RecordHistoryTime(start);
    }
}
