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

    private void UpdateSceneFlyCamera()
    {
        var before = (_viewCamera.Yaw, _viewCamera.Pitch);
        _fly?.Update(Time.Delta);
        if (before != (_viewCamera.Yaw, _viewCamera.Pitch)) _viewCamera.ViewBasis = null;
    }

    private bool DrawViewportControls(Vector2 min, Vector2 max)
    {
        var wrap = max.X - min.X < 325 * Scale;
        ImGui.SetNextWindowPos(min + new Vector2(8 * Scale));
        ImGui.SetNextWindowSize(new(MathF.Min(max.X - min.X - 8 * Scale, 315 * Scale), (wrap ? 69 : 39) * Scale));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(6 * Scale));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(5 * Scale, 4 * Scale));
        ImGui.Begin("##sceneControls", Panel | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.BeginDisabled(!Editing || _transformDrag is not null || _colliderEdit is not null || _marquee is not null);

        ImGui.SetNextItemWidth(86 * Scale);
        if (EditorWidgets.BeginCombo("##transformTool", _transformTool.ToString()))
        {
            foreach (var tool in Enum.GetValues<TransformTool>())
                if (EditorWidgets.SelectionRow(tool.ToString(), _transformTool == tool))
                {
                    _transformTool = tool;
                    _showColliderHandles = false;
                }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (EditorWidgets.Action(_localAxes ? "Local" : "World")) _localAxes = !_localAxes;
        ImGui.SameLine();
        EditorWidgets.Toggle("Snap", ref _snapTransforms);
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
            ImGui.SetNextItemWidth(95 * Scale);
            EditorWidgets.DragFloat("Grid step", ref _gridStep, 0.05f, 0.01f, 100, "%.2f", ImGuiSliderFlags.AlwaysClamp);
            ImGui.SetNextItemWidth(95 * Scale);
            EditorWidgets.DragFloat("Angle step (deg)", ref _angleStep, 1, 1, 180, "%.0f", ImGuiSliderFlags.AlwaysClamp);
            ImGui.SetNextItemWidth(95 * Scale);
            EditorWidgets.DragFloat("Scale step", ref _scaleStep, 0.01f, 0.01f, 1, "%.2f", ImGuiSliderFlags.AlwaysClamp);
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
        return hovered || popup;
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
