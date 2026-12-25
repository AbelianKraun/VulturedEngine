using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>The scene view's debug view menu, its legend, and the camera preview in the corner.</summary>
internal sealed partial class EditorApp
{
    private static readonly (string? Heading, DebugView View, string Label, string Legend)[] DebugViewMenu =
    [
        (null, DebugView.Lit, "Lit", ""),
        (null, DebugView.Unlit, "Unlit", "Base colour and emission"),
        (null, DebugView.LightingOnly, "Lighting only", "Light on neutral grey"),
        ("Geometry", DebugView.Wireframe, "Wireframe", "Triangle edges"),
        (null, DebugView.LitWireframe, "Lit wireframe", "Triangle edges over the lit scene"),
        (null, DebugView.Normals, "World normals", "Red X, green Y, blue Z"),
        (null, DebugView.Depth, "Depth", "Black near, white far"),
        (null, DebugView.MotionVectors, "Motion vectors", "Hue is direction, full brightness at 32 pixels per frame"),
        ("Material", DebugView.Roughness, "Roughness", "Black 0, white 1"),
        (null, DebugView.Metallic, "Metallic", "Black 0, white 1"),
        (null, DebugView.AmbientOcclusion, "Ambient occlusion", "Black closed, white open"),
        (null, DebugView.GroundMarks, "Ground marks", "Depth of marks in soft ground: blue shallow, red 15 cm, white raised rims"),
        ("Cost and resolution", DebugView.Overdraw, "Overdraw", "Brighter pixels are shaded more times"),
        (null, DebugView.MeshLod, "Mesh level of detail", "Blue full mesh, cyan 1, green 2, yellow 3, red 4 or more, grey no levels"),
        (null, DebugView.LightComplexity, "Light complexity", "Lights per pixel: dark 0, blue 1, red 8 or more"),
        (null, DebugView.ShadowCascades, "Shadow cascades", "Red, green, blue, yellow from near to far; grey without shadows"),
        (null, DebugView.MipLevel, "Mip level", "Blue 0, red 8 or more, grey no texture or a custom shader"),
        (null, DebugView.TexelDensity, "Texel density", "Texels per metre: blue 16, green 256, red 4096, grey no texture or a custom shader"),
        (null, DebugView.TextureStreaming, "Texture streaming", "Loaded mip level against the one in view: green equal, yellow and red blurred, blue finer than seen, grey always whole"),
        (null, DebugView.LightmapDensity, "Lightmap density", "Texels per metre: blue 1, red 128, grey no lightmap"),
    ];

    private SceneViewFile _sceneViewFile = null!;
    private SceneViewState _sceneViewState = new();
    private DateTime _sceneViewStamp;
    private double _nextSceneViewSync;
    private ViewTexture _previewTexture = null!;
    private View _previewView = null!;
    private nint _previewImage;
    private Node? _previewCamera;
    private float? _previewDrag;
    private Vector2 _previewCorner;

    private void OpenSceneViewState()
    {
        _sceneViewFile = new SceneViewFile(_project);
        _sceneViewStamp = _sceneViewFile.Stamp;
        _sceneViewState = SceneViewState.AtStart(_sceneViewFile, _automated, _startupDebugView);
        _previewTexture = Own(Renderer.CreateViewTexture(1, 1, "Editor camera preview"));
        _previewView = new View(new Camera()) { Target = _previewTexture, ShowDebugLines = false };
        _previewImage = Ui.RegisterViewTexture(_previewTexture);
    }

    /// <summary>Takes over what the command line wrote.</summary>
    private void SyncSceneViewState()
    {
        if (_automated || Time.UnscaledTotal < _nextSceneViewSync) return;
        _nextSceneViewSync = Time.UnscaledTotal + .25;
        var stamp = _sceneViewFile.Stamp;
        if (stamp == _sceneViewStamp) return;
        _sceneViewStamp = stamp;
        _sceneViewState = _sceneViewFile.Read();
        _startupDebugView = null;
        Log.Info($"Scene view: {_sceneViewState.DebugView}.");
    }

    private void SetSceneView(SceneViewState state)
    {
        if (state == _sceneViewState) return;
        _sceneViewState = state;
        if (state.DebugView != _startupDebugView) _startupDebugView = null;
        if (_automated) return;
        Try(() => _sceneViewFile.Save(state, _startupDebugView));
        _sceneViewStamp = _sceneViewFile.Stamp;
    }

    private bool DrawDebugViewMenu()
    {
        var current = DebugViewMenu.First(item => item.View == _sceneViewState.DebugView);
        if (EditorWidgets.Segment("##debugView", EditorIcon.Palette, $"Debug view: {current.Label}",
            selected: current.View != DebugView.Lit, menu: true)) ImGui.OpenPopup("##debugViews");
        ImGui.SetNextWindowPos(new(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y + 8 * Scale), ImGuiCond.Appearing);
        if (!EditorWidgets.BeginPopup("##debugViews")) return false;
        foreach (var (heading, view, label, legend) in DebugViewMenu)
        {
            if (heading is not null) EditorWidgets.MenuHeading(heading);
            if (EditorWidgets.SelectionRow(label, view == current.View)) SetSceneView(_sceneViewState with { DebugView = view });
            if (legend.Length > 0 && ImGui.IsItemHovered()) EditorWidgets.SetTooltip(legend);
        }
        ImGui.EndPopup();
        return true;
    }

    /// <summary>Names the debug view and what its colours mean, at the bottom left of the scene view or above the camera preview.</summary>
    private void DrawDebugViewLegend(ImDrawListPtr draw, Vector2 min, Vector2 max)
    {
        if (_sceneViewState.DebugView == DebugView.Lit) return;
        var (_, _, label, legend) = DebugViewMenu.First(item => item.View == _sceneViewState.DebugView);
        var text = $"{label}: {legend}";
        var room = max.X - min.X - 36 * Scale;
        if (room < 60 * Scale) return;
        var size = ImGui.CalcTextSize(text, room) + new Vector2(20, 10) * Scale;
        var corner = new Vector2(min.X + 8 * Scale, max.Y - 8 * Scale - size.Y);
        if (_previewCamera is not null && corner.X + size.X > _previewCorner.X) corner.Y = _previewCorner.Y - 8 * Scale - size.Y;
        draw.AddRectFilled(corner, corner + size, ImGui.GetColorU32(EditorPalette.Color(Palette.Card) with { W = 0.86f }), 6 * Scale);
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), corner + new Vector2(10, 5) * Scale, ImGui.GetColorU32(ImGuiCol.Text), text, room);
    }

    /// <summary>
    /// The live picture of the selected or pinned camera, at the bottom right of the scene view. Its top left corner
    /// resizes it. Returns whether the pointer is over it.
    /// </summary>
    private bool DrawCameraPreview(Vector2 min, Vector2 max)
    {
        _previewCamera = _sceneViewState.PreviewNode(Scene.Root, _selection.Active);
        if (_previewCamera is not { Runtime.Camera: { } camera, Components.Camera: { } settings } node) return false;
        var view = max - min;
        var frame = new Vector2(2, 24) * Scale;
        if (view.X < 220 * Scale || view.Y < 160 * Scale)
        {
            _previewCamera = null;
            return false;
        }
        var window = _projectHeader.Window ?? new();
        var aspect = settings.OutputWidth > 0 && settings.OutputHeight > 0 ? (float)settings.OutputWidth / settings.OutputHeight
            : window.Width * settings.Viewport.Z / MathF.Max(1, window.Height * settings.Viewport.W);
        aspect = Math.Clamp(aspect, 0.25f, 4);
        var size = SceneViewState.PreviewSize((_previewDrag ?? _sceneViewState.PreviewWidth) * Scale, aspect, view);
        ResizeView(_previewTexture, size);
        _previewView.Camera = camera;
        _previewView.LayerMask = settings.LayerMask;

        var corner = _previewCorner = max - new Vector2(8 * Scale) - size - frame;
        ImGui.SetNextWindowPos(corner);
        ImGui.SetNextWindowSize(size + frame);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(1, 1) * Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, EditorPalette.Color(Palette.Card));
        ImGui.Begin("##cameraPreview", Panel | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
        if (ImGui.IsWindowFocused()) _sceneViewFocused = true;
        var draw = ImGui.GetWindowDrawList();

        var pinned = _sceneViewState.PinnedCamera == node.Id;
        var button = new Vector2(22 * Scale);
        ImGui.SetCursorScreenPos(corner);
        ImGui.InvisibleButton("##resize", button);
        var resizing = ImGui.IsItemActive();
        if (resizing || ImGui.IsItemHovered())
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNWSE);
            if (!resizing) EditorWidgets.SetTooltip("Drag to resize the camera preview");
        }
        if (resizing)
            _previewDrag = Math.Clamp((max.X - 8 * Scale - ImGui.GetIO().MousePos.X) / Scale,
                SceneViewState.MinimumPreviewWidth, SceneViewState.MaximumPreviewWidth);
        else if (_previewDrag is { } width)
        {
            _previewDrag = null;
            SetSceneView(_sceneViewState with { PreviewWidth = width });
        }
        var grip = ImGui.GetColorU32(ImGuiCol.TextDisabled);
        draw.AddLine(corner + new Vector2(6, 16) * Scale, corner + new Vector2(16, 6) * Scale, grip, 1.5f * Scale);
        draw.AddLine(corner + new Vector2(6, 11) * Scale, corner + new Vector2(11, 6) * Scale, grip, 1.5f * Scale);

        draw.PushClipRect(corner, corner + new Vector2(size.X - button.X, 24 * Scale), true);
        draw.AddText(corner + new Vector2(24 * Scale, (24 * Scale - ImGui.GetTextLineHeight()) / 2), ImGui.GetColorU32(ImGuiCol.Text), node.Name);
        draw.PopClipRect();
        ImGui.SetCursorScreenPos(corner + new Vector2(size.X - button.X, Scale));
        if (ImGui.InvisibleButton("##pin", button)) SetSceneView(_sceneViewState with { PinnedCamera = pinned ? null : node.Id });
        var hovered = ImGui.IsItemHovered();
        if (hovered) EditorWidgets.SetTooltip(pinned ? "Unpin: the preview follows the selection" : "Pin: keep showing this camera");
        var glyph = EditorWidgets.Glyph(EditorIcon.Pin);
        draw.AddText(ImGui.GetItemRectMin() + (button - ImGui.CalcTextSize(glyph)) / 2,
            pinned ? Color(Accent) : ImGui.GetColorU32(hovered ? ImGuiCol.Text : ImGuiCol.TextDisabled), glyph);

        ImGui.SetCursorScreenPos(corner + new Vector2(Scale, 23 * Scale));
        ImGui.Image(_previewImage, size);
        var over = resizing || ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        ImGui.End();
        return over;
    }
}
