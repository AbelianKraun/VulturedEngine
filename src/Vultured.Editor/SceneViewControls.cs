using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private Vector3 _viewPivot;
    private SceneViewBookmark?[] _bookmarks = new SceneViewBookmark?[SceneViewBookmarks.Slots];

    private void LoadViewBookmarks()
    {
        _bookmarks = new SceneViewBookmark?[SceneViewBookmarks.Slots];
        Try(() => _bookmarks = SceneViewBookmarks.Read(_project, _sceneName));
    }

    private static readonly Dictionary<TransformTool, EditorIcon> ToolIcons = new()
    {
        [TransformTool.View] = EditorIcon.Hand, [TransformTool.Move] = EditorIcon.Move,
        [TransformTool.Rotate] = EditorIcon.Rotate3d, [TransformTool.Scale] = EditorIcon.Scale3d,
        [TransformTool.Rect] = EditorIcon.VectorSquare, [TransformTool.Transform] = EditorIcon.Move3d,
    };

    /// <summary>The overlay toolbar's widths in points: the tool group, and the pivot, axes, projection, snap, view, 2D and debug view groups after it.</summary>
    private const float ToolGroupWidth = 6 * (float)EditorDensity.Compact + 5 * EditorWidgets.SegmentGap;
    private const float OptionGroupWidth = 3 * (float)EditorDensity.Compact + 2 * EditorWidgets.SegmentGap
        + EditorWidgets.SegmentSeparatorWidth + (float)EditorDensity.Compact + EditorWidgets.SegmentChevronWidth
        + 2 * (EditorWidgets.SegmentGap + EditorWidgets.SegmentMenuWidth)
        + EditorWidgets.SegmentGap + (float)EditorDensity.Compact + EditorWidgets.SegmentChevronWidth;
    private const float ControlsPadding = 4;

    /// <summary>Where the overlay toolbar ended last frame, so the view axes move below it when they would overlap.</summary>
    private Vector2 _viewportControlsMax;

    /// <summary>
    /// The Scene View's overlay toolbar: a translucent pill with the transform tools as one segmented group, then the
    /// gizmo pivot, gizmo axes and projection toggles, the snap toggle with its settings, the View menu, the 2D mode and the debug view menu. It wraps
    /// onto two rows when the view is too narrow for one.
    /// </summary>
    private bool DrawViewportControls(Vector2 min, Vector2 max)
    {
        var oneRow = ToolGroupWidth + EditorWidgets.SegmentSeparatorWidth + OptionGroupWidth + 2 * ControlsPadding;
        var wrap = max.X - min.X < (oneRow + 16) * Scale;
        ImGui.SetNextWindowPos(min + new Vector2(8 * Scale));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(ControlsPadding * Scale));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(EditorWidgets.SegmentGap, 4) * Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, ((float)EditorDensity.Compact / 2 + ControlsPadding) * Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, EditorPalette.Color(Palette.Card) with { W = 0.86f });
        ImGui.PushStyleColor(ImGuiCol.Border, EditorPalette.Color(Palette.Border) with { W = 0.7f });
        ImGui.Begin("##sceneControls", Panel | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoScrollbar
            | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.AlwaysAutoResize);
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(4);
        if (ImGui.IsWindowFocused()) _sceneViewFocused = true;
        ImGui.BeginDisabled(!CanInspect || _transformDrag is not null || _colliderEdit is not null || _collider2DEdit is not null || _outlineDrag is not null || _marquee is not null);

        for (var index = 0; index < ToolCommands.Length; index++)
        {
            var (command, tool) = ToolCommands[index];
            if (index > 0) EditorWidgets.NextSegment();
            if (EditorWidgets.Segment($"##{tool}", ToolIcons[tool], $"{EditorCommands.Info(command).Label} ({ShortcutLabel(command)})",
                selected: _transformTool == tool)) SelectTool(tool);
        }
        if (!wrap)
        {
            EditorWidgets.NextSegment(0);
            EditorWidgets.SegmentSeparator();
            EditorWidgets.NextSegment(0);
        }

        var pivot = _pivotMode == PivotMode.Pivot;
        if (EditorWidgets.Segment("##pivot", pivot ? EditorIcon.LocateFixed : EditorIcon.SquareDot, pivot
            ? $"Pivot: the gizmo sits on the active object's origin. Click for Center ({ShortcutLabel(EditorCommand.TogglePivot)})"
            : $"Center: the gizmo sits at the centre of the selection. Click for Pivot ({ShortcutLabel(EditorCommand.TogglePivot)})"))
            _pivotMode = pivot ? PivotMode.Center : PivotMode.Pivot;
        EditorWidgets.NextSegment();
        if (EditorWidgets.Segment("##axes", _localAxes ? EditorIcon.Box : EditorIcon.Globe, _localAxes
            ? $"Local: gizmo axes follow the active object. Click for Global ({ShortcutLabel(EditorCommand.ToggleSpace)})"
            : $"Global: gizmo axes follow the scene. Click for Local ({ShortcutLabel(EditorCommand.ToggleSpace)})"))
            _localAxes = !_localAxes;
        EditorWidgets.NextSegment();
        var orthographic = _viewCamera.Projection == ProjectionMode.Orthographic;
        ImGui.BeginDisabled(View2D);
        if (EditorWidgets.Segment("##projection", orthographic ? EditorIcon.Square : EditorIcon.Pyramid, orthographic
            ? "Orthographic view. Click for perspective"
            : "Perspective view. Click for orthographic"))
            ToggleViewProjection();
        ImGui.EndDisabled();
        EditorWidgets.NextSegment(0);
        EditorWidgets.SegmentSeparator();
        EditorWidgets.NextSegment(0);
        var snapOpen = DrawSnapSettings();

        EditorWidgets.NextSegment();
        if (EditorWidgets.Segment("##view", EditorIcon.Eye, $"View options: grid ({ShortcutLabel(EditorCommand.Grid)}), overlays, camera bookmarks",
            menu: true)) ImGui.OpenPopup("##viewOptions");
        ImGui.SetNextWindowPos(new(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y + 8 * Scale), ImGuiCond.Appearing);
        var popup = EditorWidgets.BeginPopup("##viewOptions");
        if (popup)
        {
            EditorWidgets.CheckProperty("Grid", ref _grid);
            EditorWidgets.CheckProperty("Component overlays", ref _showComponentGizmos);
            EditorWidgets.CheckProperty("Collider handles", ref _showColliderHandles);
            if (_viewCamera.Projection == ProjectionMode.Orthographic && !View2D)
            {
                ImGui.SetNextItemWidth(95 * Scale);
                var zoom = _viewCamera.OrthographicSize;
                if (EditorWidgets.DragFloat("Ortho half height", ref zoom, 0.05f, 0.05f, 10000, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                    _viewCamera.OrthographicSize = zoom;
            }
            var app = _sceneViewState.AppView;
            if (EditorWidgets.CheckProperty("App view while editing", ref app)) SetSceneView(_sceneViewState with { AppView = app });
            if (ImGui.IsItemHovered()) EditorWidgets.SetTooltip("Shows the main camera's picture beside the scene view, as in Play");
            var preview = _sceneViewState.CameraPreview;
            if (EditorWidgets.CheckProperty("Camera preview", ref preview)) SetSceneView(_sceneViewState with { CameraPreview = preview });
            if (ImGui.IsItemHovered()) EditorWidgets.SetTooltip("Shows what the selected camera sees in the corner of the scene view");
            EditorWidgets.Section(EditorIcon.Camera, "Camera bookmarks");
            for (var index = 0; index < _bookmarks.Length; index++) DrawBookmark(index);
            ImGui.EndPopup();
        }

        ImGui.EndDisabled();
        // Also in Play, where the scene view shows the running scene.
        EditorWidgets.NextSegment();
        popup |= DrawView2DMenu();
        EditorWidgets.NextSegment();
        popup |= DrawDebugViewMenu();
        var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        _viewportControlsMax = ImGui.GetWindowPos() + ImGui.GetWindowSize();
        ImGui.End();
        return hovered || popup || snapOpen;
    }

    /// <summary>The snap toggle (always snap) and its popup: the increments Ctrl-drag uses and surface alignment.</summary>
    private bool _snapSettingsChanged;

    private bool DrawSnapSettings()
    {
        var increments = FormattableString.Invariant(
            $"Move {_preferences.SnapMove:0.###} m, rotate {_preferences.SnapRotate:0.###}°, scale {_preferences.SnapScale:0.###}");
        if (EditorWidgets.Segment("##snap", EditorIcon.Magnet, $"Always snap: {(_snapTransforms ? "on" : "off")} ({increments})\n"
            + "Without it, hold Ctrl while dragging to snap, V for vertex snap, Ctrl+Shift to snap onto surfaces.",
            selected: _snapTransforms)) _snapTransforms = !_snapTransforms;
        EditorWidgets.NextSegment(0);
        if (EditorWidgets.SegmentChevron("##snapIncrements", "Snap increments")) ImGui.OpenPopup("##snapSettings");
        ImGui.SetNextWindowPos(new(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y + 8 * Scale), ImGuiCond.Appearing);
        if (!EditorWidgets.BeginPopup("##snapSettings")) return false;
        var changed = false;
        var move = _preferences.SnapMove;
        ImGui.SetNextItemWidth(95 * Scale);
        changed |= EditorWidgets.DragFloat("Move (m)", ref move, 0.05f, 0.001f, 1000, "%.3g", ImGuiSliderFlags.AlwaysClamp);
        var rotate = _preferences.SnapRotate;
        ImGui.SetNextItemWidth(95 * Scale);
        changed |= EditorWidgets.DragFloat("Rotate (°)", ref rotate, 1, 0.1f, 180, "%.3g", ImGuiSliderFlags.AlwaysClamp);
        var scale = _preferences.SnapScale;
        ImGui.SetNextItemWidth(95 * Scale);
        changed |= EditorWidgets.DragFloat("Scale", ref scale, 0.01f, 0.001f, 10, "%.3g", ImGuiSliderFlags.AlwaysClamp);
        var align = _preferences.SnapAlignToNormal;
        changed |= EditorWidgets.CheckProperty("Align to surface normal", ref align);
        if (ImGui.IsItemHovered()) EditorWidgets.SetTooltip("Ctrl+Shift while moving puts the selection on the surface under the cursor; this also turns its up axis to the surface.");
        if (changed)
        {
            (_preferences.SnapMove, _preferences.SnapRotate, _preferences.SnapScale, _preferences.SnapAlignToNormal) = (move, rotate, scale, align);
            _snapSettingsChanged = true;
        }
        // Saved when a drag ends, not on every frame of it.
        if (_snapSettingsChanged && !ImGui.IsAnyItemActive())
        {
            _snapSettingsChanged = false;
            SaveEditorSettings();
        }
        ImGui.Separator();
        ImGui.BeginDisabled(_selection.Ids.Count == 0);
        if (EditorWidgets.Action($"Snap selection to grid ({ShortcutLabel(EditorCommand.SnapToGrid)})")) SnapSelectionToGrid();
        ImGui.EndDisabled();
        ImGui.EndPopup();
        return true;
    }

    private void DrawBookmark(int index)
    {
        ImGui.PushID(index);
        var bookmark = _bookmarks[index];
        ImGui.TextUnformatted($"{index + 1}");
        ImGui.SameLine();
        ImGui.BeginDisabled(bookmark is null);
        if (EditorWidgets.Action("Recall") && bookmark is not null)
        {
            bookmark.Camera.Apply(_viewCamera);
            _viewPivot = bookmark.Pivot;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (EditorWidgets.Action("Save"))
            Try(() => _bookmarks = SceneViewBookmarks.Update(_project, _sceneName, index,
                new(SceneViewPose.Read(_viewCamera), _viewPivot)));
        ImGui.SameLine();
        ImGui.BeginDisabled(bookmark is null);
        if (EditorWidgets.Action("Clear"))
            Try(() => _bookmarks = SceneViewBookmarks.Update(_project, _sceneName, index, null));
        ImGui.EndDisabled();
        ImGui.PopID();
    }

    private void ToggleViewProjection()
    {
        var distance = MathF.Max(_viewCamera.Near * 2, Vector3.Dot(_viewPivot - _viewCamera.Position, _viewCamera.Forward));
        if (_viewCamera.Projection == ProjectionMode.Perspective)
        {
            _viewCamera.OrthographicSize = MathF.Max(0.05f, _viewCamera.FrustumHeightAt(distance) * 0.5f);
            _viewCamera.Projection = ProjectionMode.Orthographic;
        }
        else
        {
            var equivalent = _viewCamera.OrthographicSize / MathF.Tan(_viewCamera.FieldOfView * 0.5f);
            _viewCamera.Position += _viewCamera.Forward * (distance - equivalent);
            _viewCamera.Projection = ProjectionMode.Perspective;
        }
    }

    private bool DrawViewAxes(ImDrawListPtr draw, Vector2 min, Vector2 max, Vector2 mouse, bool canClick)
    {
        if (View2D || max.X - min.X < 190 * Scale || max.Y - min.Y < 170 * Scale) return false;
        var center = new Vector2(max.X - 53 * Scale, min.Y + 54 * Scale);
        // Below the overlay toolbar when a narrow view puts the two side by side.
        if (_viewportControlsMax.X + 8 * Scale > center.X - 45 * Scale)
            center.Y = MathF.Max(center.Y, _viewportControlsMax.Y + 53 * Scale);
        if (center.X - 45 * Scale < min.X || center.Y + 45 * Scale > max.Y) return false;
        var inside = Vector2.DistanceSquared(mouse, center) <= 45 * Scale * (45 * Scale);
        draw.AddCircleFilled(center, 43 * Scale, Color(new(0.06f, 0.09f, 0.13f, 0.9f)));
        var endpoints = Axes.SelectMany(axis => new[]
        {
            (Axis: axis.Direction, axis.Color, Label: "+" + axis.Label),
            (Axis: -axis.Direction, Color: axis.Color with { W = 0.64f }, Label: "-" + axis.Label),
        }).OrderBy(axis => Vector3.Dot(axis.Axis, -_viewCamera.Forward));
        Vector3? hovered = null;
        var best = 11 * Scale;
        foreach (var (axis, color, label) in endpoints)
        {
            var direction = new Vector2(Vector3.Dot(axis, _viewCamera.Right), -Vector3.Dot(axis, _viewCamera.Up));
            var endpoint = center + (direction.LengthSquared() < 0.12f
                ? new Vector2(Vector3.Dot(axis, -_viewCamera.Forward) * 11 * Scale, 0)
                : direction * (32 * Scale));
            var distance = Vector2.Distance(mouse, endpoint);
            if (canClick && distance <= best)
            {
                hovered = axis;
                best = distance;
            }
            draw.AddLine(center, endpoint, Color(color), 1.5f * Scale);
            draw.AddCircleFilled(endpoint, 9.5f * Scale, Color(new(0.09f, 0.13f, 0.19f, 1)));
            draw.AddText(endpoint - ImGui.CalcTextSize(label) * 0.5f, Color(color), label);
        }
        if (Editing && hovered is { } view && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            SceneViewPose.Align(_viewCamera, view, _viewPivot);
        return inside;
    }
}
