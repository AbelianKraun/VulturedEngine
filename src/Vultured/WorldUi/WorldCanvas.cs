using System.Numerics;
using System.Runtime.InteropServices;
using Vultured.Ui;

namespace Vultured;

/// <summary>
/// The runtime half of the World canvas component, from <c>App.GetWorldCanvas(node)</c>: a <see cref="Gui"/> of its own that
/// is drawn on the node's quad or mesh. Fill it as the screen's GUI: <c>canvas.Gui.Root.Add(new Button("Open", Open))</c>. The
/// player's pointer and keys reach it through <see cref="WorldUi"/>, and a script can point at it with any ray.
/// </summary>
public sealed class WorldCanvas
{
    private readonly ScriptEvent<WorldCanvas> _entered = new(), _left = new(), _lockChanged = new();
    private readonly ScriptEvent<Vector2> _pressed = new();
    private readonly List<CanvasVertex> _drawnVertices = [];
    private readonly List<CanvasBatch> _drawnBatches = [];
    private CanvasGeometry? _geometry;
    private (Vector4 Background, Vector2 Pixels, long Images) _drawn;
    private bool _stale = true;
    private bool _down;
    private (float, float, float) _quadShape;
    private Mesh? _quad;
    private WorldCanvasSettings? _checked;
    private bool _valid;
    private Func<Gui, SettingsMenu>? _createMenu;
    private SettingsMenu? _menu;

    internal WorldCanvas(Node node)
    {
        Node = node;
        // The host gives it the font of the screen's canvas before anything lays it out.
        Gui = new Gui(null!);
    }

    public Node Node { get; }

    /// <summary>The component's serialized settings on the owning node.</summary>
    public WorldCanvasSettings Settings
    {
        get => Node.Components?.WorldCanvas ?? new();
        set
        {
            value.Validate();
            Node.Components = (Node.Components ?? new()) with { WorldCanvas = value };
        }
    }

    /// <summary>The widgets, focus and dialogs of this canvas, apart from the screen's.</summary>
    public Gui Gui { get; }

    /// <summary>Size of the canvas in GUI units.</summary>
    public Vector2 Size => new Vector2(Settings.PixelWidth, Settings.PixelHeight) / Settings.Scale;

    /// <summary>
    /// The settings menu of the game on this canvas: <c>canvas.SettingsMenu.Open()</c>. It changes the same options as
    /// <c>App.SettingsMenu</c>, starts with the engine's own pages, and leaves the mouse cursor alone.
    /// </summary>
    /// <exception cref="InvalidOperationException">The canvas is in no running scene.</exception>
    public SettingsMenu SettingsMenu => _menu ??= (_createMenu ?? throw new InvalidOperationException("The world canvas is in no running scene."))(Gui);

    /// <summary>Events the canvas reads at its next update, after those of the player: <c>canvas.Input.Text("1").Key(GuiKey.Accept)</c>.</summary>
    public GuiInput Input { get; } = new();
    private readonly GuiInput _routed = new();

    /// <summary>Where the pointer is on the canvas, in GUI units, or null when nothing points at it.</summary>
    public Vector2? Pointer { get; private set; }

    /// <summary>The canvas has the player's keys and gamepad.</summary>
    public bool IsLocked { get; private set; }

    /// <summary>The camera sees it within <see cref="WorldCanvasSettings.UpdateDistance"/>, or the player uses it. Otherwise it keeps its last picture.</summary>
    public bool IsUpdating { get; internal set; }

    /// <summary>How often the texture was drawn. It stands still while the GUI does.</summary>
    public long Redraws { get; private set; }

    /// <summary>A pointer came onto the canvas. A handler that a behaviour adds goes away with it, here and in the other events.</summary>
    public event Action<WorldCanvas> PointerEntered { add => _entered.Add(value); remove => _entered.Remove(value); }
    /// <summary>The pointer left the canvas.</summary>
    public event Action<WorldCanvas> PointerLeft { add => _left.Add(value); remove => _left.Remove(value); }
    /// <summary>A pointer pressed the canvas at this place in GUI units, on a widget or beside them.</summary>
    public event Action<Vector2> Pressed { add => _pressed.Add(value); remove => _pressed.Remove(value); }
    /// <summary><see cref="IsLocked"/> changed.</summary>
    public event Action<WorldCanvas> LockChanged { add => _lockChanged.Add(value); remove => _lockChanged.Remove(value); }

    /// <summary>Puts <paramref name="ui"/> on the canvas in place of all it had. Null empties it.</summary>
    public void Show(Widget? ui)
    {
        Gui.Root.Clear();
        if (ui is not null) Gui.Root.Add(ui);
    }

    /// <summary>Draws the texture at the next frame that shows the canvas, also when the GUI looks the same.</summary>
    public void Refresh() => _stale = true;

    /// <summary>
    /// Gives the canvas the player's keys and gamepad: arrows, D-pad and stick move the focus, A and Enter press, Escape
    /// or B leaves. The game's input actions rest meanwhile. Another canvas that was locked is released. False when the
    /// canvas is not interactive or not shown.
    /// </summary>
    public bool Lock()
    {
        if (Host is null || !CanTakeInput) return false;
        if (IsLocked) return true;
        Host.SetLocked(this);
        // The keys need a widget to start from.
        if (Gui.Focused is null && !_down) Input.Key(GuiKey.Next);
        return true;
    }

    /// <summary>Gives the keys and the gamepad back to the game.</summary>
    public void Release()
    {
        if (IsLocked) Host!.SetLocked(null);
    }

    /// <summary>
    /// Points at the canvas along <paramref name="ray"/>, from a hand, a tool or anything else, for this frame. Call it every
    /// frame: a frame without it takes the pointer away and lets go of what it held. The player's own pointer stays off the
    /// canvas meanwhile. False when the ray misses the canvas or <paramref name="reach"/> is too short.
    /// <see cref="WorldUi.Point"/> finds the canvas for a ray and minds what is in between.
    /// </summary>
    /// <param name="pressed">The pointer is held down. A press, a drag and a release come from its changes.</param>
    /// <param name="scroll">Wheel notches, positive away from the user.</param>
    /// <param name="reach">Metres from the ray's origin; null takes <see cref="WorldCanvasSettings.Reach"/>.</param>
    public bool Point(Ray ray, bool pressed = false, float scroll = 0, float? reach = null)
    {
        if (!CanTakeInput) return false;
        var hit = Hit(ray, reach ?? Settings.Reach, out var position, out _) ? position
            : _down && pressed ? Follow(ray) ?? Pointer : null;
        if (hit is not { } at) return false;
        PointedByScript = PointedThisFrame = true;
        MoveTo(at);
        if (pressed != _down)
        {
            if (pressed) Press(at);
            else Lift();
        }
        if (scroll != 0) Input.Wheel(scroll);
        return true;
    }

    /// <summary>Where <paramref name="ray"/> meets the front of the canvas, in GUI units, or null.</summary>
    /// <param name="distance">Metres along the ray it may reach.</param>
    public Vector2? PositionAt(Ray ray, float distance = float.PositiveInfinity) => Hit(ray, distance, out var position, out _) ? position : null;

    /// <summary>The point in the world of a place on the canvas in GUI units, such as the middle of a widget's <see cref="Widget.Bounds"/>. Null when the mesh's UVs do not reach it.</summary>
    public Vector3? WorldPosition(Vector2 position)
    {
        if (Shape is not { } shape) return null;
        var uv = position / Size;
        for (var index = 0; index + 2 < shape.Indices.Count; index += 3)
        {
            var (a, b, c) = (shape.Vertices[(int)shape.Indices[index]], shape.Vertices[(int)shape.Indices[index + 1]], shape.Vertices[(int)shape.Indices[index + 2]]);
            var (ab, ac, at) = (b.TexCoord - a.TexCoord, c.TexCoord - a.TexCoord, uv - a.TexCoord);
            var area = ab.X * ac.Y - ab.Y * ac.X;
            if (MathF.Abs(area) < 1e-12f) continue;
            var v = (at.X * ac.Y - at.Y * ac.X) / area;
            var w = (ab.X * at.Y - ab.Y * at.X) / area;
            if (v < -1e-4f || w < -1e-4f || v + w > 1 + 1e-4f) continue;
            return Vector3.Transform(a.Position + (b.Position - a.Position) * v + (c.Position - a.Position) * w, Node.WorldMatrix);
        }
        return null;
    }

    // ---- The side of the host -------------------------------------------------------------------------------------

    internal WorldUi? Host { get; private set; }

    internal bool CanTakeInput => Settings.Interactive && Node.VisibleInHierarchy && Valid;

    /// <summary>A script points at the canvas, and it did since the last frame began.</summary>
    internal bool PointedByScript { get; private set; }
    private bool PointedThisFrame { get; set; }

    internal bool HoldsPress => _down;

    /// <summary>Where a pointer that holds something is on the canvas, also past the edges of a flat quad. Null when the ray does not say.</summary>
    internal Vector2? Follow(Ray ray)
    {
        if (Hit(ray, float.PositiveInfinity, out var position, out _)) return position;
        if (Settings is not { Surface: WorldCanvasSurface.Quad, Curvature: 0 } settings || !Matrix4x4.Invert(Node.WorldMatrix, out var inverse)) return null;
        var local = ray.Transform(inverse);
        if (!(local.Direction.Z < -1e-6f) || local.Origin.Z <= 0) return null;
        var point = local.GetPoint(-local.Origin.Z / local.Direction.Z);
        return new Vector2(point.X / settings.Width + 0.5f, 0.5f - point.Y / settings.Height) * Size;
    }

    /// <summary>A text field has the keys, also while the canvas is not locked.</summary>
    internal bool IsTyping => Gui.Focused is TextInput;
    internal bool HasInput => Input.Events.Count > 0 || _down || IsLocked || Pointer is not null;

    /// <summary>Whether the settings can be drawn. Ones that cannot are reported once and draw nothing.</summary>
    internal bool Valid
    {
        get
        {
            var settings = Settings;
            if (ReferenceEquals(settings, _checked)) return _valid;
            _checked = settings;
            try { settings.Validate(); }
            catch (ArgumentException error)
            {
                Log.Write(LogLevel.Warning, $"World canvas on '{Node.Name}': {error.Message}", new(LogTopic.Game, Node));
                return _valid = false;
            }
            return _valid = true;
        }
    }

    internal void Connect(WorldUi host, Func<Gui, SettingsMenu>? menu, Theme theme)
    {
        if (Host == host) return;
        (Host, _createMenu) = (host, menu);
        Gui.Font = host.Font();
        Gui.Theme = theme;
        if (host.Screen is not { } screen) return;
        (Gui.Clipboard, Gui.RoundedMaskTexture) = (screen.Clipboard, screen.RoundedMaskTexture);
    }

    /// <summary>The node left its scene or lost the component. What the GUI holds stays, for a node that comes back.</summary>
    internal void Disconnect()
    {
        Host?.Forget(this);
        Leave();
        _menu?.Detach();
        (Host, _menu, _createMenu) = (null, null, null);
        _quad?.Dispose();
        _quad = null;
        ReleaseTexture();
        _stale = true;
    }

    internal void ApplyLock(bool locked)
    {
        if (IsLocked == locked) return;
        IsLocked = Gui.GamepadNavigation = locked;
        if (!locked) Gui.SetFocus(null);
        _lockChanged.Raise(this);
    }

    /// <summary>Starts a frame: a script that stopped pointing lets go.</summary>
    internal void BeginFrame()
    {
        if (PointedByScript && !PointedThisFrame) Leave();
        PointedThisFrame = false;
    }

    internal void MoveTo(Vector2 position)
    {
        var entered = Pointer is null;
        if (Pointer != position) Input.PointerMove(position);
        Pointer = position;
        if (entered) _entered.Raise(this);
    }

    internal void Press(Vector2 position)
    {
        _down = true;
        MoveTo(position);
        Input.PointerDown(position);
        if (Settings.LockOnPress) Lock();
        _pressed.Raise(position);
    }

    internal void Lift()
    {
        if (!_down) return;
        _down = false;
        Input.PointerUp(Pointer ?? default);
    }

    internal void Leave()
    {
        Lift();
        PointedByScript = false;
        if (Pointer is null) return;
        Pointer = null;
        Input.PointerLeave();
        _left.Raise(this);
    }

    /// <summary>The player pressed something else: the text field and the list of this canvas are done.</summary>
    internal void Blur()
    {
        Gui.ClosePopup();
        Gui.SetFocus(null);
    }

    internal void Update(float seconds)
    {
        Gui.Font = Host!.Font();
        // What a widget calls may add to the input, as when a button removes the canvas it is on.
        _routed.Clear();
        _routed.Events.AddRange(Input.Events);
        Input.Clear();
        Gui.Update(_routed, Size, seconds);
        Input.SticksTaken = _routed.SticksTaken;
    }

    /// <summary>The triangles of the surface in the node's space: those of the quad or of the node's mesh.</summary>
    internal MeshData? Shape => Settings.Surface == WorldCanvasSurface.Mesh ? Node.MeshRenderer?.Mesh?.Source : Quad?.Source;

    /// <summary>The rectangle that is drawn, or null on a mesh.</summary>
    internal Mesh? Quad
    {
        get
        {
            if (!Valid || Settings is not { Surface: WorldCanvasSurface.Quad } settings) return null;
            var shape = (settings.Width, settings.Height, settings.Curvature);
            if (_quad is not null && shape == _quadShape) return _quad;
            _quad?.Dispose();
            _quadShape = shape;
            var data = WorldCanvasQuad.Create(settings.Width, settings.Height, settings.Curvature);
            return _quad = Mesh.CreateHosted(CollectionsMarshal.AsSpan(data.Vertices), CollectionsMarshal.AsSpan(data.Indices), MeshUsage.Static);
        }
    }

    internal BoundingSphere? Bounds =>
        (Settings.Surface == WorldCanvasSurface.Mesh ? Node.MeshRenderer?.Mesh : Quad)?.Bounds.Transform(Node.WorldMatrix);

    internal bool Hit(Ray ray, float reach, out Vector2 position, out float distance)
    {
        (position, distance) = (default, 0);
        var length = ray.Direction.Length();
        if (!(length > 1e-9f) || !Valid || Shape is not { Indices.Count: > 0 } shape) return false;
        ray = new(ray.Origin, ray.Direction / length);
        if (Bounds is not { } sphere || !ray.Intersects(sphere, out var near) || near > reach) return false;
        // The direction keeps its length in the node's space, so the distance is the same there as in the world.
        if (!Matrix4x4.Invert(Node.WorldMatrix, out var inverse)
            || !shape.Raycast(ray.Transform(inverse), reach, cullBackFaces: true, out var hit)) return false;
        distance = hit.Distance;
        position = Vector2.Clamp(hit.TexCoord, Vector2.Zero, Vector2.One) * Size;
        return true;
    }

    /// <summary>
    /// Lays the GUI out as triangles and compares them with those in the texture. True when the texture has to be drawn,
    /// which <see cref="Geometry"/> then holds the triangles for.
    /// </summary>
    internal bool Compose()
    {
        // A GUI that was only just filled has no layout yet.
        if (_stale || !IsUpdating) Update(0);
        // What was queued for it may have removed it.
        if (Host is null) return false;
        var settings = Settings;
        var pixels = new Vector2(settings.PixelWidth, settings.PixelHeight);
        _geometry ??= new(Host!.Font());
        _geometry.BeginFrame(pixels, settings.Scale, Host!.Font());
        Gui.Draw(_geometry);
        if (settings.ShowPointer && Pointer is { } pointer) DrawPointer(pointer);

        long images = 0;
        var moving = false;
        foreach (var batch in _geometry.Batches)
        {
            if (batch.Image is DynamicTexture painted) images += painted.Version;
#if VULTURED_BROWSER
            else moving |= batch.Image is VideoTexture or ViewImage;
#else
            else moving |= batch.Image is VideoTexture or RenderTexture;
#endif
        }
        var drawn = (settings.Background, pixels, images);
        if (!_stale && !moving && drawn == _drawn
            && CollectionsMarshal.AsSpan(_drawnBatches).SequenceEqual(_geometry.BatchSpan)
            && MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_drawnVertices)).SequenceEqual(MemoryMarshal.AsBytes(_geometry.VertexSpan))) return false;
        _drawnVertices.Clear();
        _drawnVertices.AddRange(_geometry.VertexSpan);
        _drawnBatches.Clear();
        _drawnBatches.AddRange(_geometry.BatchSpan);
        (_drawn, _stale) = (drawn, false);
        Redraws++;
        return true;
    }

    /// <summary>The triangles of the GUI as it is now, which leaves the texture and what it was drawn with alone.</summary>
    internal CanvasGeometry Layout()
    {
        if (_stale) Update(0);
        var settings = Settings;
        var geometry = new CanvasGeometry(Gui.Font as BakedFont ?? Host!.Font());
        geometry.BeginFrame(new(settings.PixelWidth, settings.PixelHeight), settings.Scale, geometry.Font);
        Gui.Draw(geometry);
        return geometry;
    }

    internal bool NeverDrawn => _stale;
    internal CanvasGeometry Geometry => _geometry!;
    internal bool IsTranslucent => Settings.Background.W < 1;

    private void DrawPointer(Vector2 position)
    {
        var radius = Gui.ActiveTheme.FontSize * 0.35f;
        Gui.DrawBox(_geometry!, new(position.X - radius, position.Y - radius, 2 * radius, 2 * radius), Gui.ActiveTheme.Text, Gui.ActiveTheme.Accent, radius);
    }

    // ---- What the renderer draws ----------------------------------------------------------------------------------

    internal CanvasTexture? Texture { get; private set; }
    private Material? _material;

    /// <summary>The material with the texture, or null before the first picture.</summary>
    internal Material? Material
    {
        get
        {
            if (_material is not { } material || !Valid) return null;
            var settings = Settings;
            var emissive = settings.Shading == WorldCanvasShading.Emissive;
            // The texture is both maps: the albedo has the transparency too, so an emissive canvas only blackens its colour.
            var color = emissive ? new Vector4(0, 0, 0, 1) : Vector4.One;
            var glow = emissive ? new Vector3(settings.Brightness) : Vector3.Zero;
            var blending = IsTranslucent ? AlphaMode.Blend : AlphaMode.Opaque;
            if (material.BaseColor != color) material.BaseColor = color;
            if (material.EmissiveColor != glow) material.EmissiveColor = glow;
            if (material.Roughness != settings.Roughness) material.Roughness = settings.Roughness;
            if (material.AlphaMode != blending) material.AlphaMode = blending;
            return material;
        }
    }

    /// <summary>The material of the node's mesh while the canvas is on it.</summary>
    internal Material? MeshMaterial => Settings.Surface == WorldCanvasSurface.Mesh ? Material : null;

    /// <summary>The texture at the resolution of the settings.</summary>
    /// <param name="create">Makes the texture and the material that shows it.</param>
    internal CanvasTexture Prepare(Func<int, int, (CanvasTexture, Material)> create)
    {
        var settings = Settings;
        if (Texture is { } current && current.Width == settings.PixelWidth && current.Height == settings.PixelHeight) return current;
        ReleaseTexture();
        (Texture, _material) = create(settings.PixelWidth, settings.PixelHeight);
        return Texture;
    }

    private void ReleaseTexture()
    {
#if !VULTURED_BROWSER
        _material?.Dispose();
#endif
        Texture?.Dispose();
        (Texture, _material) = (null, null);
    }
}

public sealed partial class Scene
{
    /// <summary>
    /// Adds a node with a World canvas under <see cref="Root"/>. <c>App.GetWorldCanvas(node)</c> has the GUI to fill. Turn
    /// the node so that its +Z axis points at the viewer.
    /// </summary>
    public Node CreateWorldCanvas(string name, Vector3 position, WorldCanvasSettings settings, Quaternion? rotation = null)
    {
        settings.Validate();
        return Root.Add(Placed(name, position, rotation ?? Quaternion.Identity, new() { WorldCanvas = settings }));
    }
}
