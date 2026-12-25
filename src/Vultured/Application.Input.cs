using System.Diagnostics;

namespace Vultured;

public abstract partial class Application
{
    /// <summary>Something above the game, such as the debug panel, takes the keys away from the input actions.</summary>
    internal virtual bool InputKeyboardBlocked => DebugUiWantsKeyboard;
    /// <summary>As <see cref="InputKeyboardBlocked"/>, for the mouse.</summary>
    internal virtual bool InputPointerBlocked => GuiPointerBlocked;

    /// <summary>Whether the debug panel or the editor has the keys that the input actions would read.</summary>
    internal bool ActionKeysBlocked => Session.Blocks(SessionBlocks.ActionKeyboard, InputKeyboardBlocked);
    internal bool ActionPointerBlocked => Session.Blocks(SessionBlocks.ActionPointer, InputPointerBlocked);

    /// <summary>The game holds the mouse cursor, so the player points with the middle of the screen.</summary>
    private bool CursorCaptured => ScriptInput.Mice is [{ Cursor.CursorMode: Silk.NET.Input.CursorMode.Raw or Silk.NET.Input.CursorMode.Disabled }, ..];

    private void RouteWorldUi()
    {
        var start = Stopwatch.GetTimestamp();
        WorldUi.Route(_guiInput, Canvas.Size, CursorCaptured, RenderCamera);
        _worldUiTicks = Stopwatch.GetTimestamp() - start;
    }

    private void UpdateWorldUi()
    {
        var start = Stopwatch.GetTimestamp();
        WorldUi.Update(GameTime.UnscaledDelta);
        _worldUiTicks += Stopwatch.GetTimestamp() - start;
    }

    /// <summary>Draws the World canvases that the frame's cameras see and that changed.</summary>
    private void DrawWorldUi(Camera camera)
    {
        if (WorldUi.Canvases.Count == 0) return;
        var start = Stopwatch.GetTimestamp();
        _worldCameras.Clear();
        _worldCameras.Add(camera);
        foreach (var view in RenderViews) _worldCameras.Add(view.Camera);
        WorldUi.Draw(_worldCameras, Canvas.Size);
        Renderer.Timings.Lap("World canvases (CPU)", start - _worldUiTicks);
        _worldUiTicks = 0;
    }

    private readonly List<Camera> _worldCameras = [];
    /// <summary>What input and layout of the canvases took this frame, to count with the drawing.</summary>
    private long _worldUiTicks;
}
