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
    private bool _showGame;
    private readonly GameFullscreen _gameFullscreen = new();
    private double _fullscreenSince;

    internal override ReadOnlySpan<View> RenderViews => CollectionsMarshal.AsSpan(_views);
    internal override bool GuiPointerBlocked => _freeCamera is not null || !_gameHovered && _playInput?.Captured != true;
    internal override bool GuiKeyboardBlocked => _playInput?.GameFocused != true || ImGui.GetIO().WantTextInput;
    // Keys reach the game's scripts before a click on the App view, so they reach its actions too, except those typed into a field.
    internal override bool InputKeyboardBlocked => ImGui.GetIO().WantTextInput;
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
        OpenSceneViewState();
    }

    private void DrawViewport()
    {
        _sceneHovered = _gameHovered = false;
        _previewCamera = null;
        _showGame = _play is not null || _sceneViewState.AppView;
        // While the game holds the cursor, the editor UI ignores the mouse, so clicks stay in the game.
        var io = ImGui.GetIO();
        if (_playInput?.Captured == true) io.ConfigFlags |= ImGuiConfigFlags.NoMouse;
        else io.ConfigFlags &= ~ImGuiConfigFlags.NoMouse;
        _sceneViewFocused = false;
        if (_gameFullscreen.Active)
        {
            DrawFullscreenGame();
            UpdateSceneFlyCamera();
            UpdateFreeCamera();
            return;
        }
        if (!_viewportOpen)
        {
            _playInput?.ReleaseCursor();
            UpdateSceneFlyCamera();
            return;
        }
        if (_focusViewport)
        {
            ImGui.SetNextWindowFocus();
            _focusViewport = false;
        }
        ImGui.PushStyleColor(ImGuiCol.WindowBg, EditorPalette.Color(Palette.Canvas));
        if (!_showGame) ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        var visible = EditorWidgets.BeginPanel(EditorDock.Viewport, ref _viewportOpen, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse, minimumWidth: 320);
        if (!_showGame) ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        if (visible)
        {
            _sceneViewFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
            if (EditingPrefab) DrawPrefabBar();
            var available = ImGui.GetContentRegionAvail();
            if (!_showGame)
            {
                if (available.X >= 1 && available.Y >= 1) DrawSceneViewport(available);
            }
            else if (available.X >= 40 && available.Y > ImGui.GetTextLineHeightWithSpacing() + 1)
            {
                var min = ImGui.GetCursorScreenPos();
                var gap = MathF.Max(6, ImGui.GetStyle().ItemSpacing.X);
                var width = MathF.Floor(available.X - gap);
                var left = MathF.Round(width * _preferences.SceneFraction);
                if (_play is not null) ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted("Scene");
                ImGui.SameLine();
                ImGui.SetCursorScreenPos(min + new Vector2(left + gap, 0));
                if (_play is not null) ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted("App");
                if (_play is not null) DrawPlayControls(width - left);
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
                DrawGameImage(new(width - left, height));
                ClickGame();
            }
        }
        KeepGameFocus();
        EditorWidgets.EndPanel();
        UpdateSceneFlyCamera();
        UpdateFreeCamera();
    }

    private void DrawGameImage(Vector2 size)
    {
        _gameOrigin = ImGui.GetCursorScreenPos();
        if (_playInput is not null) _playInput.PointerOrigin = _gameOrigin;
        if (Session.Tape is SessionReader)
        {
            // The picture of a replay has the size of its recording, whatever the panel has.
            var picture = GameSize;
            ResizeView(_gameTexture, picture);
            var shown = picture * MathF.Min(size.X / picture.X, size.Y / picture.Y);
            ImGui.SetCursorScreenPos(_gameOrigin + (size - shown) / 2);
            ImGui.Image(_gameImage, shown);
        }
        else
        {
            ResizeView(_gameTexture, size);
            ImGui.Image(_gameImage, size);
        }
        _gameHovered = _play is not null && ImGui.IsItemHovered();
    }

    private void ClickGame()
    {
        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left)) return;
        // The free camera keeps the game from the mouse and the keys.
        _playInput?.Click(_gameHovered && _freeCamera is null);
        // ImGui focuses a clicked window only at the end of the frame; the game needs it now.
        if (_gameHovered) ImGui.SetWindowFocus();
    }

    /// <summary>Run inside the window that shows the game, after it is drawn.</summary>
    private void KeepGameFocus()
    {
        // A captured cursor's clicks belong to the game, even when they land on another window: keep this one focused.
        if (_playInput?.Captured == true) ImGui.SetWindowFocus();
        else if (!ImGui.IsWindowFocused() || ImGui.IsWindowCollapsed()
            || ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel))
            _playInput?.ReleaseCursor();
    }

    /// <summary>
    /// The App view over the whole editor window, for <see cref="GameFullscreen"/>. The panels behind it still draw but
    /// get no input, and the Scene View does not render. A hint names the keys for a few seconds, and an exit button
    /// shows at the top right while the pointer is free and near the top.
    /// </summary>
    private void DrawFullscreenGame()
    {
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(Vector2.Zero);
        ImGui.SetNextWindowSize(display);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(0, 0, 0, 1));
        ImGui.Begin("##gameFullscreen", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoMove
            | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoNav);
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(3);
        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetWindowFocus();
            _fullscreenSince = ImGui.GetTime();
        }
        DrawGameImage(display);

        var free = _playInput?.Captured != true;
        var exit = new Vector2(display.X - ((float)EditorDensity.Compact + 12) * Scale, 12 * Scale);
        var hint = ImGui.GetTime() - _fullscreenSince < 3;
        if (free && (hint || ImGui.GetIO().MousePos.Y < 64 * Scale && _gameHovered))
        {
            ImGui.GetWindowDrawList().AddRectFilled(exit - new Vector2(4 * Scale), exit + new Vector2(((float)EditorDensity.Compact + 4) * Scale),
                ImGui.GetColorU32(EditorPalette.Color(Palette.Card) with { W = 0.9f }), 8 * Scale);
            ImGui.SetCursorScreenPos(exit);
            if (EditorWidgets.IconButton(EditorIcon.Minimize, $"Exit fullscreen ({ShortcutLabel(EditorCommand.GameFullscreen)})"))
                _gameFullscreen.Toggle(_play is not null);
            _gameHovered &= !ImGui.IsItemHovered();
        }
        if (hint)
        {
            var text = $"{ShortcutLabel(EditorCommand.GameFullscreen)} exits fullscreen. "
                + $"{ShortcutLabel(EditorCommand.ReleaseCursor)} releases the cursor.";
            var size = ImGui.CalcTextSize(text) + new Vector2(28, 14) * Scale;
            var min = new Vector2(MathF.Round((display.X - size.X) / 2), 12 * Scale);
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(min, min + size, ImGui.GetColorU32(EditorPalette.Color(Palette.Card) with { W = 0.9f }), size.Y / 2);
            draw.AddText(min + new Vector2(14, 7) * Scale, ImGui.GetColorU32(ImGuiCol.Text), text);
        }
        ClickGame();
        KeepGameFocus();
        ImGui.End();
    }

    private void DrawSceneViewport(Vector2 available)
    {
        var min = ImGui.GetCursorScreenPos();
        var size = new Vector2(MathF.Floor(available.X), MathF.Floor(available.Y));
        ResizeView(_sceneTexture, size);
        ImGui.Image(_sceneImage, size);
        _sceneHovered = ImGui.IsItemHovered();
        (_sceneViewMin, _sceneViewSize) = (min, size);
        FramePrefab();
        UpdateView2D(min, size);
        SceneNavigation.FitClipPlanes(_viewCamera, _viewPivot, Scene.MainCamera);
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
        _sceneView.DebugView = _sceneViewState.DebugView;
        _sceneView.HiddenSortingLayers = HiddenSortingLayers();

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
            if (view.Camera == Scene.MainCamera) copy.Camera = PlayCamera;
            copy.ShowDebugLines = false;
            _views.Add(copy);
            if (lastWindowView is null || lastWindowView.Order <= copy.Order) lastWindowView = copy;
        }
        if (_play is not null)
        {
            if (lastWindowView is null)
            {
                _gameView.Camera = PlayCamera;
                _gameView.LayerMask = uint.MaxValue;
                _gameView.CaptureMirrors = true;
                _views.Add(_gameView);
            }
            else
            {
                lastWindowView.CaptureMirrors = true;
                lastWindowView.ShowCanvas = true;
            }
        }
        else if (_showGame)
        {
            _gameView.Camera = Scene.MainCamera;
            _gameView.LayerMask = Scene.MainCameraNode?.Components?.Camera?.LayerMask ?? uint.MaxValue;
            _gameView.CaptureMirrors = false;
            _views.Add(_gameView);
        }
        if (_play is not null && _gameFullscreen.Active) return;
        if (_previewCamera?.Runtime.Camera == _previewView.Camera) _views.Add(_previewView);
        _views.Add(_sceneView);
    }
}
