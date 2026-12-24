using System.Numerics;
using Vultured.Ui;

namespace Vultured;

/// <summary>Draws the triangles of a <see cref="WorldCanvas"/> into its texture; each player has its own.</summary>
internal interface IWorldCanvasPainter
{
    void Paint(WorldCanvas canvas);
}

/// <summary>
/// The World canvases of the running scenes and the player's pointer on them, as <c>App.WorldUi</c>. The pointer is the mouse
/// cursor or a finger, or the middle of the screen while the cursor is captured. The first of these that wants an event gets it:
/// the screen's GUI, then the canvas that holds a press, then the nearest canvas under the pointer within its reach with
/// nothing in between. Keys go to the screen's GUI while it wants them, then to the locked canvas, then to a canvas whose
/// text field has the focus. The game's input actions rest while a canvas has the device.
/// </summary>
public sealed class WorldUi
{
    private readonly List<(Scene Scene, AppServices? Services)> _scenes = [];
    /// <summary>Replaced and never changed, since the handlers of events look at it too.</summary>
    private List<WorldCanvas> _canvases = [];
    /// <summary>The nodes with the component, shown or not, as they were at <see cref="Node.Edits"/>.</summary>
    private readonly List<(Node Node, Scene Scene, AppServices? Services)> _nodes = [];
    private long _nodesAt = -1;
    /// <summary>All that hold something of this host, shown or not, with their scene.</summary>
    private readonly Dictionary<WorldCanvas, Scene> _connected = [];
    private readonly GuiInput _kept = new();
    private readonly Func<BakedFont> _screenFont;
    private WorldCanvas? _held, _typing;
    private Vector2 _cursor;
    private bool _cursorInside, _heldByAction;
    private Vector2 _screenSize;
    private Camera? _camera;

    /// <param name="screen">The screen's GUI, which goes first; null for a host without one.</param>
    /// <param name="font">The font of the screen's canvas, which the canvases share.</param>
    internal WorldUi(Gui? screen, Func<BakedFont> font) => (Screen, _screenFont) = (screen, font);

    internal Gui? Screen { get; }
    internal BakedFont Font() => _screenFont();
    /// <summary>Null draws nothing, for a host without graphics.</summary>
    internal IWorldCanvasPainter? Painter { get; set; }

    /// <summary>The World canvases of all running scenes that are shown.</summary>
    public IReadOnlyList<WorldCanvas> Canvases
    {
        get
        {
            Collect();
            return _canvases;
        }
    }

    /// <summary>The canvas the player's pointer is on, to change the crosshair for instance. Null while the screen's GUI has the pointer.</summary>
    public WorldCanvas? Hovered { get; private set; }

    /// <summary>The canvas that has the player's keys and gamepad; see <see cref="WorldCanvas.Lock"/>.</summary>
    public WorldCanvas? Locked { get; private set; }

    /// <summary>Off, the player's own pointer passes the canvases by. Rays of scripts still work.</summary>
    public bool PlayerPointer { get; set; } = true;

    /// <summary>
    /// Where the player points, in the units of Canvas2D, in place of the cursor or the middle of the screen: a cursor that a
    /// script moves with a gamepad's stick. A canvas is pressed there by its <see cref="WorldCanvasSettings.PressAction"/>.
    /// Null, the default, gives the pointer back.
    /// </summary>
    public Vector2? PointerPosition { get; set; }

    /// <summary>
    /// Points along <paramref name="ray"/> at the nearest canvas, from a hand, a tool or a pad's crosshair, with the reach
    /// and what is in between counted as for the player. Call it every frame while it points. Returns the canvas, or null.
    /// </summary>
    /// <inheritdoc cref="WorldCanvas.Point"/>
    public WorldCanvas? Point(Ray ray, bool pressed = false, float scroll = 0, float? reach = null)
    {
        Collect();
        // A drag stays on the canvas it began on.
        var target = _canvases.Find(canvas => canvas.PointedByScript && canvas.HoldsPress && pressed) ?? Find(ray, reach, out _);
        return target is not null && target.Point(ray, pressed, scroll, reach) ? target : null;
    }

    /// <summary>The nearest interactive canvas along <paramref name="ray"/> within its reach and in sight, and the place on it, without pointing at it.</summary>
    public WorldCanvas? CanvasAt(Ray ray, out Vector2 position, float? reach = null)
    {
        Collect();
        return Find(ray, reach, out position);
    }

    // ---- The side of the host -------------------------------------------------------------------------------------

    /// <param name="main">The scene is not one that loads beside others, so what scripts of the one before set is over.</param>
    internal void Add(Scene scene, AppServices? services, bool main = false)
    {
        _scenes.Add((scene, services));
        _nodesAt = -1;
        if (main) FreePointer();
    }

    private void FreePointer() => (PlayerPointer, PointerPosition) = (true, null);

    internal void Remove(Scene scene)
    {
        _scenes.RemoveAll(entry => entry.Scene == scene);
        _nodesAt = -1;
        if (_scenes.Count == 0) FreePointer();
        foreach (var (canvas, owner) in _connected.ToArray())
            if (owner == scene) canvas.Disconnect();
    }

    /// <summary>The canvas of <paramref name="node"/>, ready for scripts, or null without the component.</summary>
    internal WorldCanvas? Get(Node node, Scene scene, AppServices? services)
    {
        if (node.Runtime.WorldCanvas is not { } canvas) return null;
        if (canvas.Host == this) return canvas;
        _connected[canvas] = scene;
        canvas.Connect(this, services is null ? null : services.SettingsMenu.On, scene.LightUiTheme ? Theme.Light() : Theme.Dark());
        return canvas;
    }

    /// <summary>The canvas <paramref name="node"/> is on: its own or that of the nearest node above.</summary>
    internal WorldCanvas? CanvasOf(Node node, Scene scene, AppServices? services)
    {
        for (var current = node; current is not null; current = current.Parent)
            if (Get(current, scene, services) is { } canvas) return canvas;
        return null;
    }

    internal void Forget(WorldCanvas canvas)
    {
        if (Locked == canvas) SetLocked(null);
        if (_held == canvas) _held = null;
        if (_typing == canvas) _typing = null;
        if (Hovered == canvas) Hovered = null;
        _connected.Remove(canvas);
        _canvases = [.. _canvases.Where(other => other != canvas)];
        Claim();
    }

    internal void SetLocked(WorldCanvas? canvas)
    {
        if (Locked == canvas) return;
        var previous = Locked;
        Locked = canvas;
        previous?.ApplyLock(false);
        canvas?.ApplyLock(true);
        Claim();
    }

    /// <summary>Whether a press at a point of the screen would go to a canvas, so a finger there does not play the game.</summary>
    internal bool Covers(Vector2 point) => Under(point, captured: false) is not null;

    /// <summary>
    /// Takes the events that are for the canvases out of <paramref name="input"/>, before the screen's GUI reads the rest.
    /// </summary>
    /// <param name="screenSize">Size of the screen in the units of the events.</param>
    /// <param name="captured">The mouse cursor is captured, so the player points with the middle of the screen.</param>
    /// <param name="camera">What the player sees through.</param>
    internal void Route(GuiInput input, Vector2 screenSize, bool captured, Camera camera)
    {
        (_screenSize, _camera) = (screenSize, camera);
        Collect();
        foreach (var canvas in _canvases) canvas.BeginFrame();
        if (_held is { CanTakeInput: false }) Drop();
        if (Locked is { CanTakeInput: false }) SetLocked(null);
        if (_canvases.Count == 0)
        {
            foreach (var e in input.Events) Follow(e);
            if (Hovered is { PointedByScript: false } last) last.Leave();
            Hovered = null;
            Claim();
            return;
        }

        _kept.Clear();
        foreach (var e in input.Events)
        {
            Follow(e);
            switch (e.Kind)
            {
                case GuiEventKind.PointerDown when Under(Aim(captured, e.Position), captured) is var (canvas, at):
                    Press(canvas, at, byAction: false);
                    break;
                case GuiEventKind.PointerDown:
                    Blur(null);
                    _kept.Add(e);
                    break;
                case GuiEventKind.PointerUp when _held is { } held && !_heldByAction:
                    if (!captured && PointerPosition is null) Drag(held, e.Position);
                    held.Lift();
                    _held = null;
                    break;
                case GuiEventKind.Wheel when Position(captured) is { } point && Under(point, captured) is var (canvas, at):
                    canvas.MoveTo(at);
                    canvas.Input.Wheel(e.Wheel);
                    break;
                case GuiEventKind.Text or GuiEventKind.Key when KeyTarget is { } target:
                    var leaves = e is { Kind: GuiEventKind.Key, Key: GuiKey.Cancel } && target.IsLocked;
                    // The keys before it in this frame come first: they may open a list that this one closes, or move the focus.
                    if (leaves && target.Input.Events.Count > 0) target.Update(0);
                    if (leaves && !target.Gui.HoldsPointer) SetLocked(null);
                    else target.Input.Add(e);
                    break;
                default:
                    _kept.Add(e);
                    break;
            }
        }
        input.Clear();
        input.Events.AddRange(_kept.Events);

        MovePointer(captured);
        PressByAction(captured);
        Claim();
    }

    /// <summary>Runs the GUIs of the canvases that are used or in sight, after the screen's.</summary>
    internal void Update(float seconds)
    {
        foreach (var canvas in _canvases)
        {
            if (canvas.Host != this) continue;
            if (_scenes.Find(entry => entry.Scene.Root == Root(canvas.Node)).Services is { } services) canvas.Gui.HighContrast = services.Options.HighContrast;
            // A finger drags a page here as it does on the screen. A ray or a button is no finger.
            canvas.Gui.PointerIsFinger = Screen is { PointerIsFinger: true } && !canvas.PointedByScript && !_heldByAction;
            if (canvas.IsUpdating || canvas.HasInput) canvas.Update(seconds);
        }
        if (_typing is { IsTyping: false }) _typing = null;
        Claim();
    }

    /// <summary>Draws the textures of the canvases that <paramref name="cameras"/> see and whose picture changed. Returns how many.</summary>
    /// <param name="cameras">Null draws them all, for a preview.</param>
    internal int Draw(IReadOnlyList<Camera>? cameras, Vector2 screenSize)
    {
        Collect();
        var redrawn = 0;
        foreach (var canvas in _canvases)
        {
            if (canvas.Host != this) continue;
            var updating = canvas.Valid && (canvas.IsLocked || canvas.Pointer is not null || cameras is null || Sees(cameras, canvas, screenSize));
            // The first picture is due even out of sight: a mirror or a probe may show it.
            if ((updating || canvas.NeverDrawn) && canvas.Valid && canvas.Compose())
            {
                Painter?.Paint(canvas);
                redrawn++;
            }
            canvas.IsUpdating = updating;
        }
        return redrawn;
    }

    /// <summary>Lets go of the textures of all canvases, before the device goes.</summary>
    internal void Close()
    {
        _scenes.Clear();
        foreach (var canvas in _connected.Keys.ToArray()) canvas.Disconnect();
    }

    /// <summary>The GPU lost the textures.</summary>
    internal void Invalidate()
    {
        foreach (var canvas in Canvases) canvas.Refresh();
    }

    private static bool Sees(IReadOnlyList<Camera> cameras, WorldCanvas canvas, Vector2 screenSize)
    {
        if (canvas.Bounds is not { } bounds) return false;
        var limit = canvas.Settings.UpdateDistance;
        foreach (var camera in cameras)
            if ((limit <= 0 || Vector3.Distance(camera.Position, bounds.Center) - bounds.Radius <= limit)
                && camera.GetFrustum(screenSize).Intersects(bounds)) return true;
        return false;
    }

    private void Collect()
    {
        if (_nodesAt != Node.Edits)
        {
            _nodesAt = Node.Edits;
            _nodes.Clear();
            foreach (var (scene, services) in _scenes) Visit(scene.Root, scene, services);
        }
        // Showing and hiding a node is no edit.
        var count = 0;
        var same = true;
        foreach (var (node, scene, services) in _nodes)
        {
            if (!node.VisibleInHierarchy) continue;
            same = same && count < _canvases.Count && _canvases[count] == Get(node, scene, services);
            count++;
        }
        if (same && count == _canvases.Count) return;
        var found = new List<WorldCanvas>(count);
        foreach (var (node, scene, services) in _nodes)
            if (node.VisibleInHierarchy) found.Add(Get(node, scene, services)!);
        _canvases = found;

        void Visit(Node node, Scene scene, AppServices? services)
        {
            if (node.Components?.WorldCanvas is not null) _nodes.Add((node, scene, services));
            var children = node.Children;
            for (var index = 0; index < children.Count; index++) Visit(children[index], scene, services);
        }
    }

    private void Follow(in GuiEvent e)
    {
        if (e.Kind == GuiEventKind.PointerLeave) _cursorInside = false;
        else if (e.Kind is GuiEventKind.PointerMove or GuiEventKind.PointerDown or GuiEventKind.PointerUp) (_cursor, _cursorInside) = (e.Position, true);
    }

    private Vector2 Aim(bool captured, Vector2 cursor) => PointerPosition ?? (captured ? _screenSize / 2 : cursor);
    private Vector2? Position(bool captured) => captured || PointerPosition is not null || _cursorInside ? Aim(captured, _cursor) : null;

    /// <summary>The canvas a press at a point of the screen is for, and the place on it.</summary>
    private (WorldCanvas Canvas, Vector2 Position)? Under(Vector2 point, bool captured)
    {
        if (!PlayerPointer || _camera is null || _canvases.Count == 0) return null;
        // The middle of the screen is no cursor, so only what takes every press goes before it.
        if (Screen is { } screen && (captured && PointerPosition is null ? screen.HoldsPointer : screen.Covers(point))) return null;
        return Find(_camera.ScreenPointToRay(point, _screenSize), null, out var at) is { PointedByScript: false } canvas ? (canvas, at) : null;
    }

    private WorldCanvas? Find(Ray ray, float? reach, out Vector2 position)
    {
        position = default;
        WorldCanvas? nearest = null;
        var distance = float.PositiveInfinity;
        foreach (var canvas in _canvases)
        {
            if (!canvas.CanTakeInput || !canvas.Hit(ray, MathF.Min(reach ?? canvas.Settings.Reach, distance), out var at, out var along)) continue;
            (nearest, distance, position) = (canvas, along, at);
        }
        return nearest is null || Blocked(ray, nearest, distance) ? null : nearest;
    }

    private bool Blocked(Ray ray, WorldCanvas canvas, float distance)
    {
        var mask = canvas.Settings.BlockedBy;
        // A screen lies on its housing, which rounding must not put in front.
        var limit = distance - MathF.Max(0.002f, distance * 1e-3f);
        if (mask == 0 || limit <= 0) return false;
        foreach (var (scene, _) in _scenes)
            if (SceneQueries.RaycastWith(scene.Root, Geometry, ray, out _, limit, RaycastPrecision.Triangles, cullBackFaces: true)) return true;
        return false;

        SceneQueries.RayGeometry? Geometry(Node node)
        {
            if (node == canvas.Node || (node.LayerMask & mask) == 0) return null;
            // Another canvas in between hides this one as a mesh does, also one that takes no input.
            var shape = SceneQueries.MeshGeometry(node)
                ?? (node.Components?.WorldCanvas is not null && node.Runtime.WorldCanvas!.Quad is { } quad ? new(quad.Bounds, quad.LocalBox, quad.Source) : null);
            return shape is { Source.Indices.Count: > 0 } ? shape : null;
        }
    }

    private WorldCanvas? KeyTarget => Screen is { } screen && (screen.OwnsKeyboard || screen.KeysTaken) ? null : Locked ?? (_typing is { IsTyping: true } typing ? typing : null);

    private void MovePointer(bool captured)
    {
        var point = Position(captured);
        if (_held is { } held)
        {
            if (point is { } at) Drag(held, at);
            Hovered = held;
            return;
        }
        var under = point is { } place ? Under(place, captured) : null;
        if (Hovered is { } last && last != under?.Canvas && !last.PointedByScript) last.Leave();
        Hovered = under?.Canvas;
        if (under is { } found) found.Canvas.MoveTo(found.Position);
    }

    private void PressByAction(bool captured)
    {
        // The actions are read after the GUI, so this is the button of the frame before.
        if (_held is { } held && _heldByAction)
        {
            if (Action(held) is { Held: true }) return;
            // The pointer stays where it is; only the button is up.
            held.Lift();
            _held = null;
            return;
        }
        if (_held is null && Hovered is { } canvas && Action(canvas) is { Pressed: true }
            && Position(captured) is { } point && Under(point, captured) is var (_, at)) Press(canvas, at, byAction: true);
    }

    private InputAction? Action(WorldCanvas canvas) => canvas.Settings.PressAction is { Length: > 0 } name
        ? _scenes.Find(entry => entry.Scene.Root == Root(canvas.Node)).Services?.Input.Find(name) : null;

    private static Node Root(Node node)
    {
        while (node.Parent is { } parent) node = parent;
        return node;
    }

    private void Press(WorldCanvas canvas, Vector2 at, bool byAction)
    {
        Blur(canvas);
        // The screen's text field gives the keys up, as on a press beside it.
        Screen?.SetFocus(null);
        // A finger comes down on this canvas without having moved off the last one.
        foreach (var other in (ReadOnlySpan<WorldCanvas?>)[_held, Hovered])
            if (other is not null && other != canvas && !other.PointedByScript) other.Leave();
        (_held, _heldByAction, _typing, Hovered) = (canvas, byAction, canvas, canvas);
        canvas.Press(at);
    }

    /// <summary>A press outside a canvas takes the focus from it, unless it is locked.</summary>
    private void Blur(WorldCanvas? pressed)
    {
        if (_typing is { } typing && typing != pressed && !typing.IsLocked) typing.Blur();
        _typing = null;
        if (pressed is not null && Locked is { } locked && locked != pressed) SetLocked(null);
    }

    private void Drag(WorldCanvas canvas, Vector2 point)
    {
        if (_camera is { } camera && canvas.Follow(camera.ScreenPointToRay(point, _screenSize)) is { } at) canvas.MoveTo(at);
    }

    private void Drop()
    {
        _held?.Leave();
        (_held, Hovered) = (null, null);
    }

    private void Claim()
    {
        if (Screen is not { } screen) return;
        // The keys of a pad and a keyboard work only a canvas that asked for them, or a text field.
        screen.WorldClaims = (_held is not null || Hovered is not null || Locked is not null, Locked is not null || _typing is { IsTyping: true }, Locked is not null);
    }
}
