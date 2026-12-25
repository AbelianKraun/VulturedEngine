using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// One test scene of the Sandbox. The host (<see cref="Sandbox"/>) empties the scene, gives the camera back its
/// defaults and calls <see cref="Load"/>; on a switch it calls <see cref="Unload"/>, which disposes everything the scene
/// registered with <see cref="Own{T}"/>. A scene therefore creates only what it shows: no physics world, terrain or
/// sound unless it uses them.
/// </summary>
internal abstract class DemoScene
{
    private readonly List<IDisposable> _owned = [];

    /// <summary>Name for <c>--scene</c> and the scene list.</summary>
    public abstract string Name { get; }

    /// <summary>One line on what the scene shows, for the scene list.</summary>
    public abstract string Description { get; }

    /// <summary>False keeps the fly camera still, e.g. while a test drives the camera itself.</summary>
    public virtual bool FreeCamera => true;

    /// <summary>The scripts' services of what the scene runs, for a session to compare. A scene that records none leaves it empty.</summary>
    public virtual IReadOnlyList<AppServices> SessionScenes => [];

    protected Sandbox App { get; private set; } = null!;
    protected Scene Scene => App.Scene;
    protected Renderer Renderer => App.Renderer;
    protected GraphicsDevice Device => App.Device;
    protected Time Time => App.Time;
    protected SharedAssets Shared => App.Shared;
    protected SandboxOptions Options => App.Options;

    public void Load(Sandbox app)
    {
        App = app;
        OnLoad();
    }

    protected abstract void OnLoad();

    /// <summary>Called every frame after the fly camera moved.</summary>
    public virtual void Update(float deltaSeconds) { }

    /// <summary>A key went down while the debug UI did not want the keyboard.</summary>
    public virtual void KeyDown(Key key) { }

    public virtual void DrawStats() { }

    /// <summary>Disposes what the scene owns, newest first. The host has already emptied the scene.</summary>
    public void Unload()
    {
        OnUnload();
        for (var i = _owned.Count - 1; i >= 0; i--) _owned[i].Dispose();
        _owned.Clear();
    }

    protected virtual void OnUnload() { }

    protected Vector2 FramebufferSize => new(App.Window.FramebufferSize.X, App.Window.FramebufferSize.Y);

    protected bool TryPointerRay(out Ray ray)
    {
        ray = default;
        var framebuffer = FramebufferSize;
        var window = App.Canvas.Size;
        if (window.X <= 0 || window.Y <= 0 || framebuffer.X <= 0 || framebuffer.Y <= 0) return false;
        var pointer = Options.Deterministic ? window / 2 : App.Input.Mice.FirstOrDefault()?.Position;
        if (pointer is not { } position || (!Options.Deterministic && (App.Ui.WantsMouse || App.Gui.WantsPointer)))
            return false;
        var pixel = Camera.WindowToFramebuffer(position, window, framebuffer);
        if (!Scene.MainCamera.ContainsScreenPoint(pixel, framebuffer)) return false;
        ray = Scene.MainCamera.ScreenPointToRay(pixel, framebuffer);
        return true;
    }

    /// <summary>A line of keys at the bottom of the window, <paramref name="line"/> lines up from the last one.</summary>
    protected void DrawHint(string text, int line = 0)
    {
        var canvas = App.Canvas;
        var size = canvas.MeasureText(text, 17);
        var position = new Vector2(18, canvas.Size.Y - 16 - size.Y - line * (size.Y + 14));
        canvas.DrawRect(position - new Vector2(8, 5), size + new Vector2(16, 10), new(0.035f, 0.055f, 0.08f, 0.88f));
        canvas.DrawText(text, position, 17, new(0.95f, 0.98f, 1, 1));
    }

    protected void DrawWorldLabel(string text, Vector3 world, int fontSize = 15)
    {
        var framebuffer = FramebufferSize;
        if (framebuffer.X <= 0 || framebuffer.Y <= 0) return;
        var point = Scene.MainCamera.WorldToScreenPoint(world, framebuffer);
        if (point.Behind || !point.InDepthRange) return;
        var canvas = App.Canvas;
        var position = point.Position * canvas.Size / framebuffer;
        var size = canvas.MeasureText(text, fontSize);
        canvas.DrawRect(position - new Vector2(size.X / 2 + 5, 2), size + new Vector2(10, 4), new(0.025f, 0.04f, 0.065f, 0.86f));
        canvas.DrawText(text, position, fontSize, Vector4.One, TextAlign.Center);
    }

    /// <summary>Disposes <paramref name="resource"/> when the scene unloads.</summary>
    protected T Own<T>(T resource) where T : IDisposable
    {
        _owned.Add(resource);
        return resource;
    }

    /// <summary>A material owned by the scene, on <paramref name="albedo"/> or plain white.</summary>
    protected Material Paint(Vector4 color, float metallic = 0f, float roughness = 0.5f, Texture? albedo = null)
    {
        var material = Own(Renderer.CreateMaterial(albedo ?? Shared.White, color));
        material.Metallic = metallic;
        material.Roughness = roughness;
        return material;
    }

    /// <summary>Adds a node under the root at <paramref name="position"/>.</summary>
    protected Node Add(string name, Mesh mesh, Material material, Vector3 position, Vector3? scale = null)
    {
        var node = Scene.Root.Add(new Node(name, mesh, material));
        node.Transform.Position = position;
        if (scale is { } s) node.Transform.Scale = s;
        return node;
    }

    /// <summary>The 20 m floor at y = 0 most scenes stand on.</summary>
    protected Node AddGround(Vector4? tint = null, bool checkered = true)
    {
        var material = Paint(tint ?? new Vector4(0.55f, 0.6f, 0.65f, 1), roughness: 0.9f, albedo: checkered ? Shared.Checker : Shared.White);
        return Add("Ground", Shared.Ground, material, Vector3.Zero);
    }

    /// <summary>Puts the camera at <paramref name="position"/> looking at <paramref name="target"/>.</summary>
    protected void PlaceCamera(Vector3 position, Vector3 target)
    {
        Scene.MainCamera.Position = position;
        Scene.MainCamera.LookAt(target);
    }

    /// <summary>The "Sun" node the host gives every scene: its Directional light lights the scene from far away.</summary>
    protected Node Sun => Scene.SunNode!;

    /// <summary>Where the sun's light travels, from the sun towards the scene.</summary>
    protected Vector3 SunDirection => Sun.Runtime.Light!.Direction;

    /// <summary>Aims the sun along <paramref name="direction"/> and, when given, sets its linear RGB <paramref name="color"/>.</summary>
    protected void SetSun(Vector3? direction = null, Vector3? color = null)
    {
        if (direction is { } towards) Sun.PointAlong(towards);
        if (color is { } rgb) Sun.Components = Sun.Components! with { DirectionalLight = new() { Color = rgb, Intensity = 1 } };
    }

    /// <summary>Adds a Point light node under the root, with the colour as given and intensity 1.</summary>
    protected Node AddPointLight(Vector3 position, Vector3 color, float range, string name = "Point light") =>
        Scene.CreatePointLight(name, position, new() { Color = color, Range = range });

    /// <summary>Adds a Spot light node under the root, shining along <paramref name="direction"/>.</summary>
    protected Node AddSpotLight(Vector3 position, Vector3 direction, Vector3 color, float range, float innerAngle, float outerAngle,
        string name = "Spot light") =>
        Scene.CreateSpotLight(name, position, direction, new() { Color = color, Range = range, InnerAngle = innerAngle, OuterAngle = outerAngle });

    /// <summary>
    /// Adds an Area light node under the root: a rectangle centred on <paramref name="position"/> with half extents
    /// <paramref name="right"/> and <paramref name="up"/>, emitting along <c>cross(right, up)</c> like the renderer's rect lights.
    /// </summary>
    protected Node AddAreaLight(Vector3 position, Vector3 right, Vector3 up, Vector3 color, float intensity, float range,
        bool twoSided = false, Texture? image = null, string name = "Area light")
    {
        var node = Scene.CreateAreaLight(name, position, AreaRotation(right, up), new()
        {
            Color = color, Intensity = intensity, Range = range, Size = new(2 * right.Length(), 2 * up.Length()), TwoSided = twoSided,
        });
        if (image is not null) node.Runtime.Light!.Cookie = image;
        return node;
    }

    /// <summary>The rotation that lays an Area light's width along <paramref name="right"/> and its height along <paramref name="up"/>.</summary>
    protected static Quaternion AreaRotation(Vector3 right, Vector3 up)
    {
        // The width runs along local -X and the height along local +Y, so the light faces local -Z.
        var x = -Vector3.Normalize(right);
        var y = Vector3.Normalize(up - Vector3.Dot(up, x) * x);
        var z = Vector3.Cross(x, y);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));
    }
}
