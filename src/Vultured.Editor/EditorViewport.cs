using System.Numerics;
using System.Runtime.CompilerServices;
using Vultured.Splines;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private sealed record Marquee(Vector2 Start, SelectionMode Mode);
    private Marquee? _marquee;
    private bool _grid = true;
    private readonly ConditionalWeakTable<PathSettings, Spline> _previewCurves = [];

    private void DrawSceneImage(Vector2 min, Vector2 size, bool overView)
    {
        var max = min + size;
        var mouse = ImGui.GetIO().MousePos;
        var localMouse = mouse - min;
        var selected = SelectedInView();
        var active = selected.FirstOrDefault(node => node.Id == _selection.Active);
        var single = selected is [var node] ? node : null;
        var draw = ImGui.GetWindowDrawList();
        _viewportControlsMax = min;
        var overControls = size.X >= (OptionGroupWidth + 2 * ControlsPadding + 16) * Scale
            && size.Y >= 80 * Scale && DrawViewportControls(min, max);
        overControls |= DrawCameraPreview(min, max);
        draw.PushClipRect(min, max, true);
        overView &= !overControls;
        var overAxes = DrawViewAxes(draw, min, max, mouse, overView && _marquee is null && _transformDrag is null);
        overView &= !overAxes;
        var navigating = UpdateSceneNavigation(size, overView);
        // Alt+click orbits and the right button flies: neither selects nor grabs the gizmo.
        overView &= !navigating && !ImGui.IsMouseDown(ImGuiMouseButton.Right) && !ImGui.GetIO().KeyAlt;
        DrawDebugViewLegend(draw, min, max);
        if (_grid && View2D) DrawGrid2D(draw, min, size);
        else if (_grid) DrawGrid();
        DrawPhysics2D(draw, min, size);
        if (Editing) DrawPhysicsProbe();
        if (_play is null) _editScene.SortingLayers = SpriteLayers;
        var canBrush = Editing && overView && _transformDrag is null && _marquee is null;
        var painting = HandlePlacementBrush(canBrush, localMouse, size) || HandleTileBrush(single, canBrush, localMouse, size) || HandleTextureBrush(single, canBrush, localMouse, size, min, draw)
            || HandleTerrainBrush(canBrush, localMouse, size, min, draw);
        UpdateTransformDrag(min, size);

        if (!Editing || !ImGui.IsMouseDown(ImGuiMouseButton.Left) || single?.Id != _colliderEdit?.Node
            || !(_showHitboxHandles && HasHitboxes(single)) && !(_showRagdollHandles && HasRagdoll(single)) && (single?.Components is not ({ Body: not null } or { Colliders: not null }) || !_showColliderHandles))
            _colliderEdit = null;
        if (!Editing || !ImGui.IsMouseDown(ImGuiMouseButton.Left) || single?.Id != _collider2DEdit?.Node
            || single?.Components?.RigidBody2D is null || !_showColliderHandles)
            _collider2DEdit = null;
        if (!Editing || !ImGui.IsMouseDown(ImGuiMouseButton.Left) || single?.Id != _outlineDrag?.Node || _outlineTool != _outlineDrag?.Component) _outlineDrag = null;

        CancelHandleDrag();

        var colliderMode = HasCollider(single) && _showColliderHandles && _transformDrag is null;
        var hitboxMode = Editing && HasHitboxes(single) && _showHitboxHandles && !colliderMode && _transformDrag is null;
        var ragdollMode = Editing && _showRagdollHandles && HasRagdoll(single) && !colliderMode && !hitboxMode && _transformDrag is null;
        var anchorMode = PaintsAnchors(single) && !painting;
        var outlineMode = Editing && single is not null && _transformDrag is null && _outlineTool is { } tool && Light2DEditing.Points(single, tool) is not null;
        var iconHit = DrawComponentGizmos(draw, min, size, mouse, colliderMode || hitboxMode || ragdollMode ? single : null);
        foreach (var target in selected)
        {
            DrawSpline(target);
            DrawElectricArc(target, _editScene);
            if (target.Components?.Decal is { } decal) DrawDecalBox(target.WorldMatrix, decal.Size);
            if (target.Projector is { } projector)
            {
                var image = _editScene.ResolveProjectorImage(target);
                if (ProjectorProjection.TryCreate(target.WorldMatrix, projector,
                    image is null ? 1 : (float)image.Width / image.Height, out var projection))
                    DebugDraw.Frustum(projection.ViewProjection, new Vector4(1, 0.75f, 0.25f, 1));
            }
            if (target.Runtime.Sprite is { } sprite) DrawSpriteOutline(target, sprite);
            if (target.Runtime.SpriteRig is { } rig) DrawRigOutline(target, rig);
            if (target.Components?.Camera2D is { } flat) DrawCamera2D(target, flat);
            if (target.Runtime.Tilemap?.LocalBox is { } tiles) DrawFlatBox(target, tiles, new Vector4(0.37f, 0.82f, 1, 0.95f));
            if (PosedMesh.Place(target) is { } mesh)
                DebugDraw.Box(mesh.Box.Transform(mesh.World), new Vector4(0.37f, 0.82f, 1, 0.95f));
        }

        // The gizmo also starts with Ctrl or Ctrl+Shift held, which snap; elsewhere those keys change the selection.
        var canGrab = CanInspect && overView && !painting && _marquee is null;
        var canStart = canGrab && MouseSelectionMode() == SelectionMode.Replace;
        var colliderCaptured = colliderMode && (DrawCollider(single!, localMouse, size, canStart, handles: true)
            | DrawColliders2D(single!, draw, min, localMouse, size, canGrab, handles: true))
            || hitboxMode && DrawHitboxHandles(single!, localMouse, size, canStart)
            || ragdollMode && DrawRagdollHandles(single!, localMouse, size, canStart)
            || anchorMode && DrawAnchorBrush(single!, localMouse, size, canStart);
        var outlineCaptured = outlineMode && DrawOutlineHandles(single!, draw, min, size, localMouse, canStart && !colliderCaptured);
        var cableCaptured = Editing && single?.Components?.Cable is not null && _transformDrag is null && !colliderCaptured
            && DrawCableHandles(single, draw, min, size, localMouse, canStart);
        var splineCaptured = Editing && single?.Components?.Path is not null && _transformDrag is null && !colliderCaptured && !cableCaptured
            && DrawSplineHandles(single, draw, min, size, localMouse, canGrab);
        // Under the pointer a handle of a cable or a spline comes before the gizmo; held, it stands alone.
        var holding = cableCaptured && _cableDrag is not null || splineCaptured && _splineDrag is not null;
        if (active is not null && !holding && !colliderMode && !hitboxMode && !ragdollMode && !anchorMode && !outlineMode && _transformTool != TransformTool.View)
            DrawTransformGizmo(selected, active, min, size, canGrab && !cableCaptured && !splineCaptured, draw, iconHit);

        if (CanInspect && !painting && !colliderCaptured && !outlineCaptured && !cableCaptured && !splineCaptured && _transformDrag is null)
            UpdateViewportSelection(draw, min, max, size, mouse, overView, iconHit);
        else _marquee = null;
        draw.PopClipRect();
        DrawDropStatus(min, size);
    }

    private static void DrawElectricArc(Node node, Scene scene)
    {
        if (node.ElectricArc is null || scene.PrepareElectricArc(node, 0) is not { } arc
            || arc.State.Segments.Count == 0) return;
        var color = new Vector4(arc.Settings.Color, 1);
        foreach (var segment in arc.State.Segments) DebugDraw.Line(segment.Start, segment.End, color);
        DebugDraw.Point(arc.State.Segments[0].Start, size: 0.16f, color: color);
        DebugDraw.Point(arc.State.End, size: 0.16f, color: color);
    }

    private static void DrawDecalBox(Matrix4x4 world, Vector3 size)
    {
        var box = Matrix4x4.CreateScale(size) * world;
        Span<Vector3> corners = stackalloc Vector3[8];
        for (var i = 0; i < corners.Length; i++)
            corners[i] = Vector3.Transform(new Vector3((i & 1) - 0.5f, ((i >> 1) & 1) - 0.5f, (i >> 2) - 0.5f), box);
        var color = new Vector4(0.25f, 0.92f, 0.8f, 1);
        for (var i = 0; i < corners.Length; i++)
        for (var bit = 1; bit <= 4; bit <<= 1)
            if ((i & bit) == 0) DebugDraw.Line(corners[i], corners[i | bit], color);
        DebugDraw.Line(Vector3.Transform(new Vector3(0, 0, 0.5f), box),
            Vector3.Transform(new Vector3(0, 0, -0.5f), box), color);
    }

    private void UpdateViewportSelection(ImDrawListPtr draw, Vector2 min, Vector2 max, Vector2 size,
        Vector2 mouse, bool overView, Guid? iconHit)
    {
        if (overView && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _marquee = new(mouse, MouseSelectionMode());
        if (_marquee is not { } marquee) return;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, repeat: false))
        {
            _marquee = null;
            return;
        }
        var end = Vector2.Clamp(mouse, min, max);
        var lo = Vector2.Min(marquee.Start, end);
        var hi = Vector2.Max(marquee.Start, end);
        var box = Vector2.DistanceSquared(marquee.Start, end) >= 25 * Scale * Scale;
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            if (box)
            {
                draw.AddRectFilled(lo, hi, Color(Accent with { W = 0.15f }));
                draw.AddRect(lo, hi, Color(Accent));
            }
            return;
        }

        _marquee = null;
        if (box) _selection.Apply(PickRectangle(lo - min, hi - min, size), marquee.Mode);
        else if (overView) SelectAt(mouse - min, size, iconHit, marquee.Mode);
    }

    private HashSet<Guid> PickRectangle(Vector2 min, Vector2 max, Vector2 size)
    {
        var found = new HashSet<Guid>();
        var (low, high) = (SceneView2D.Point(_viewCamera, new(min.X, max.Y), size), SceneView2D.Point(_viewCamera, new(max.X, min.Y), size));
        Visit(_editScene.Root, _editScene.Root);
        return found;

        void Visit(Node node, Node owner)
        {
            if (!node.Visible) return;
            if (!node.Transient) owner = node;
            else if (_overlays.Any(overlay => ReferenceEquals(overlay.Root, node))) return;
            // In 2D a tilemap lies behind everything, and a layer that is hidden or locked is not there.
            var passed = View2D && node.MeshRenderer is null && (node.Components?.Tilemap is not null || node.Components?.Sprite is { } sprite
                && _sceneViewState.Skips(SpriteLayers.Contains(sprite.SortingLayer) ? sprite.SortingLayer : SortingLayers.Default));
            passed |= View2D && node.Components?.Sprite is not null && SpriteEditing.Rectangle(_editScene, node) is { } box && SpriteEditing.Surrounds(node, box, low, high);
            passed |= View2D && node.Components?.SpriteRig is { } drawn && _sceneViewState.Skips(SpriteLayers.Contains(drawn.SortingLayer) ? drawn.SortingLayer : SortingLayers.Default);
            if (!passed && owner.Parent is not null && DrawnBoxes(node).DefaultIfEmpty((Box: new Aabb(Vector3.Zero, Vector3.Zero), World: node.WorldMatrix))
                .Any(drawn => ViewportSelection.Intersects(_viewCamera, size, min, max, drawn.Box, drawn.World)))
                found.Add(owner.Id);
            foreach (var child in node.Children) Visit(child, owner);
        }
    }

    private static Node AuthoredOwner(Node node)
    {
        while (node.Transient && node.Parent is { } parent) node = parent;
        return node;
    }

    private static SelectionMode MouseSelectionMode()
    {
        var io = ImGui.GetIO();
        return io.KeyCtrl ? SelectionMode.Toggle : io.KeyShift ? SelectionMode.Add : SelectionMode.Replace;
    }

    private void DrawSpline(Node node)
    {
        if (node.Components?.Path is not { } settings) return;
        var curve = PreviewCurve(settings);
        var matrix = node.WorldMatrix;
        var count = Math.Clamp(curve.SegmentCount * 12, 12, 512);
        var previous = Vector3.Transform(curve.GetPosition(0), matrix);
        for (var index = 1; index <= count; index++)
        {
            var sample = Vector3.Transform(curve.GetPosition(curve.MaxParameter * index / count), matrix);
            DebugDraw.Line(previous, sample, Accent);
            previous = sample;
        }
        foreach (var point in settings.Points)
            DebugDraw.Point(Vector3.Transform(point.Position, matrix), size: 0.12f, color: Accent);
    }

    /// <summary>The curve of a path, kept as long as its settings are.</summary>
    private Spline PreviewCurve(PathSettings settings) => _previewCurves.GetValue(settings, static path => ScenePaths.Curve(path));

    private readonly List<GridSegment> _gridSegments = [];

    /// <summary>The ground grid around the camera, in steps of the move increment, fading out with distance.</summary>
    private void DrawGrid()
    {
        var minor = new Vector4(0.25f, 0.38f, 0.46f, 0.37f);
        var major = new Vector4(0.35f, 0.54f, 0.65f, 0.56f);
        SceneGrid.Build(SceneGrid.Eye(_viewCamera, _viewPivot), _viewPivot, _preferences.SnapMove, _gridSegments);
        foreach (var segment in _gridSegments)
        {
            var color = segment.Major ? major : minor;
            DebugDraw.Line(segment.From, segment.To, color with { W = color.W * segment.Alpha });
        }
    }

    private static uint Color(Vector4 color) => ImGui.ColorConvertFloat4ToU32(color);
}
