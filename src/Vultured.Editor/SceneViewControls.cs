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

    private bool DrawViewportControls(Vector2 min, Vector2 max)
    {
        var wrap = max.X - min.X < 370 * Scale;
        ImGui.SetNextWindowPos(min + new Vector2(8 * Scale));
        ImGui.SetNextWindowSize(new(MathF.Min(max.X - min.X - 8 * Scale, 360 * Scale), (wrap ? 69 : 39) * Scale));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(6 * Scale));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(5 * Scale, 4 * Scale));
        ImGui.Begin("##sceneControls", Panel | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (ImGui.IsWindowFocused()) _sceneViewFocused = true;
        ImGui.BeginDisabled(!Editing || _transformDrag is not null || _colliderEdit is not null || _marquee is not null);

        ImGui.SetNextItemWidth(86 * Scale);
        if (EditorWidgets.BeginCombo("##transformTool", _transformTool.ToString()))
        {
            foreach (var (command, tool) in ToolCommands)
                if (EditorWidgets.SelectionRow($"{tool}  ({ShortcutLabel(command)})", _transformTool == tool)) SelectTool(tool);
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (EditorWidgets.Action(_pivotMode == PivotMode.Pivot ? "Pivot" : "Center")) _pivotMode = _pivotMode == PivotMode.Pivot ? PivotMode.Center : PivotMode.Pivot;
        Hint($"Gizmo on the active object's pivot or the selection's centre ({ShortcutLabel(EditorCommand.TogglePivot)})");
        ImGui.SameLine();
        if (EditorWidgets.Action(_localAxes ? "Local" : "Global")) _localAxes = !_localAxes;
        Hint($"Gizmo axes ({ShortcutLabel(EditorCommand.ToggleSpace)})");
        ImGui.SameLine();
        var snapOpen = DrawSnapSettings();
        if (!wrap) ImGui.SameLine();
        if (EditorWidgets.Action(_viewCamera.Projection == ProjectionMode.Orthographic ? "Ortho" : "Persp"))
            ToggleViewProjection();

        ImGui.SameLine();
        if (EditorWidgets.Action("View")) ImGui.OpenPopup("##viewOptions");
        var popup = EditorWidgets.BeginPopup("##viewOptions");
        if (popup)
        {
            EditorWidgets.CheckProperty("Grid", ref _grid);
            EditorWidgets.CheckProperty("Component overlays", ref _showComponentGizmos);
            EditorWidgets.CheckProperty("Collider handles", ref _showColliderHandles);
            if (_viewCamera.Projection == ProjectionMode.Orthographic)
            {
                ImGui.SetNextItemWidth(95 * Scale);
                var zoom = _viewCamera.OrthographicSize;
                if (EditorWidgets.DragFloat("Ortho half height", ref zoom, 0.05f, 0.05f, 10000, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                    _viewCamera.OrthographicSize = zoom;
            }
            EditorWidgets.Section(EditorIcon.Camera, "Camera bookmarks");
            for (var index = 0; index < _bookmarks.Length; index++) DrawBookmark(index);
            ImGui.EndPopup();
        }

        ImGui.EndDisabled();
        var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        ImGui.End();
        ImGui.PopStyleVar(2);
        return hovered || popup || snapOpen;
    }

    private static void Hint(string text)
    {
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort | ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip(text);
    }

    /// <summary>The Snap button and its popup: the increments Ctrl-drag uses, always-on grid snapping and surface alignment.</summary>
    private bool _snapSettingsChanged;

    private bool DrawSnapSettings()
    {
        if (EditorWidgets.Action(_snapTransforms ? "Snap: on" : "Snap")) ImGui.OpenPopup("##snapSettings");
        Hint("Snap increments. Hold Ctrl while dragging to snap, V for vertex snap, Ctrl+Shift to snap onto surfaces.");
        if (!EditorWidgets.BeginPopup("##snapSettings")) return false;
        EditorWidgets.CheckProperty("Always snap", ref _snapTransforms);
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
        var offset = max.X - min.X < 430 * Scale ? 124 : 54;
        var center = new Vector2(max.X - 53 * Scale, min.Y + offset * Scale);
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
