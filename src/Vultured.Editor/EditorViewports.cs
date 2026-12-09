using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private ViewTexture _sceneTexture = null!;
    private ViewTexture _gameTexture = null!;
    private View _sceneView = null!;
    private View _gameView = null!;
    private nint _sceneImage;
    private nint _gameImage;
    private readonly List<View> _views = [];
    private readonly List<View> _gameViews = [];
    private Vector2 _gameOrigin;
    private bool _sceneHovered;
    private bool _gameHovered;

    internal override ReadOnlySpan<View> RenderViews => CollectionsMarshal.AsSpan(_views);
    internal override bool GuiPointerBlocked => !_gameHovered && _playInput?.Captured != true;
    internal override bool GuiKeyboardBlocked => _playInput?.GameFocused != true || ImGui.GetIO().WantTextInput;
    internal override Vector2 GuiPointerOrigin => _gameOrigin / Canvas.Scale;

    private void CreateViewports()
    {
        _sceneTexture = Own(Renderer.CreateViewTexture(1, 1, "Editor scene view"));
        _gameTexture = Own(new ViewTexture(Device, Renderer.OutputFormat, 1, 1, "Editor game view", copySource: true));
        _sceneView = new View(_viewCamera) { Target = _sceneTexture };
        _gameView = new View(_editScene.MainCamera) { Target = _gameTexture, CaptureMirrors = true, ShowDebugLines = false, ShowCanvas = true };
        _sceneImage = Ui.RegisterViewTexture(_sceneTexture);
        _gameImage = Ui.RegisterViewTexture(_gameTexture);
        Renderer.CanvasInViewOnly = true;
    }

    private void DrawViewport()
    {
        _sceneHovered = _gameHovered = false;
        // While the game holds the cursor, the editor UI ignores the mouse, so clicks stay in the game.
        var io = ImGui.GetIO();
        if (_playInput?.Captured == true) io.ConfigFlags |= ImGuiConfigFlags.NoMouse;
        else io.ConfigFlags &= ~ImGuiConfigFlags.NoMouse;
        _sceneViewFocused = false;
        if (!_viewportOpen)
        {
            _playInput?.ReleaseCursor();
            UpdateSceneFlyCamera();
            return;
        }
        ImGui.PushStyleColor(ImGuiCol.WindowBg, EditorPalette.Color(Palette.Canvas));
        var visible = EditorWidgets.BeginPanel(EditorDock.Viewport, ref _viewportOpen, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse, minimumWidth: 320);
        ImGui.PopStyleColor();
        if (visible)
        {
            _sceneViewFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
            var available = ImGui.GetContentRegionAvail();
            if (_play is null)
            {
                if (available.X >= 1 && available.Y >= 1) DrawSceneViewport(available);
            }
            else if (available.X >= 40 && available.Y > ImGui.GetTextLineHeightWithSpacing() + 1)
            {
                var min = ImGui.GetCursorScreenPos();
                var gap = MathF.Max(6, ImGui.GetStyle().ItemSpacing.X);
                var width = MathF.Floor(available.X - gap);
                var left = MathF.Round(width * _preferences.SceneFraction);
                ImGui.TextUnformatted("Scene");
                ImGui.SameLine();
                ImGui.SetCursorScreenPos(min + new Vector2(left + gap, 0));
                ImGui.TextUnformatted("App");
                var top = ImGui.GetCursorScreenPos().Y;
                var height = MathF.Max(1, MathF.Floor(min.Y + available.Y - top));
                DrawSceneViewport(new(left, height));

                ImGui.SetCursorScreenPos(new(min.X + left, top));
                ImGui.InvisibleButton("##viewSplitter", new(gap, height));
                if (ImGui.IsItemHovered() || ImGui.IsItemActive()) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEW);
                if (ImGui.IsItemActive())
                    _preferences.SceneFraction = Math.Clamp((ImGui.GetIO().MousePos.X - min.X) / width, .2f, .8f);
                if (ImGui.IsItemDeactivated()) SaveEditorSettings();

                ImGui.SetCursorScreenPos(new(min.X + left + gap, top));
                _gameOrigin = ImGui.GetCursorScreenPos();
                var gameSize = new Vector2(width - left, height);
                ResizeView(_gameTexture, gameSize);
                ImGui.Image(_gameImage, gameSize);
                _gameHovered = ImGui.IsItemHovered();
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                {
                    _playInput?.Click(_gameHovered);
                    // ImGui focuses a clicked window only at the end of the frame; the game needs it now.
                    if (_gameHovered) ImGui.SetWindowFocus();
                }
            }
        }
        // A captured cursor's clicks belong to the game, even when they land on another window: keep this one focused.
        if (_playInput?.Captured == true) ImGui.SetWindowFocus();
        else if (!ImGui.IsWindowFocused() || ImGui.IsWindowCollapsed()
            || ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel))
            _playInput?.ReleaseCursor();
        EditorWidgets.EndPanel();
        UpdateSceneFlyCamera();
    }

    private void DrawSceneViewport(Vector2 available)
    {
        var min = ImGui.GetCursorScreenPos();
        var size = new Vector2(MathF.Floor(available.X), MathF.Floor(available.Y));
        ResizeView(_sceneTexture, size);
        ImGui.Image(_sceneImage, size);
        _sceneHovered = ImGui.IsItemHovered();
        _sceneViewSize = size;
        // Any button focuses the Scene View, so its keys (tools, F, arrows) work after a right-click or middle-click too.
        if (_sceneHovered && (ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsMouseClicked(ImGuiMouseButton.Right)
            || ImGui.IsMouseClicked(ImGuiMouseButton.Middle))) ImGui.SetWindowFocus();
        AcceptSceneDrop(min, size);
        DrawSceneImage(min, size, _sceneHovered);
    }

    private static void ResizeView(ViewTexture texture, Vector2 size) =>
        texture.Resize(Math.Max(1, (int)size.X), Math.Max(1, (int)size.Y));

    private void PrepareViews()
    {
        _views.Clear();
        _sceneView.CaptureMirrors = _play is null;

        var gameIndex = 0;
        var lastWindowView = (View?)null;
        foreach (var view in Scene.Views)
        {
            if (view.Target is not null)
            {
                _views.Add(view);
                continue;
            }
            if (_play is null) continue;
            if (gameIndex == _gameViews.Count) _gameViews.Add(new View(view.Camera));
            var copy = _gameViews[gameIndex++];
            view.CopyTo(copy, _gameTexture);
            copy.ShowDebugLines = false;
            _views.Add(copy);
            if (lastWindowView is null || lastWindowView.Order <= copy.Order) lastWindowView = copy;
        }
        if (_play is not null)
        {
            if (lastWindowView is null)
            {
                _gameView.Camera = Scene.MainCamera;
                _views.Add(_gameView);
            }
            else
            {
                lastWindowView.CaptureMirrors = true;
                lastWindowView.ShowCanvas = true;
            }
        }
        _views.Add(_sceneView);
    }
}
