using System.Diagnostics;
using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;
using Vultured.Physics;
using Vultured.Player;
using Vultured.Ui;
using Silk.NET.Input;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("browser")]

namespace Vultured.Web;

public static partial class BrowserPlayer
{
    private static BrowserSession? _session;
    private static DeviceTraits _device;

    public static void Main() { }

    [JSExport]
    public static string Load(byte[] pack, string manifest, byte[] font, bool blockCompression)
    {
        WebGpuRenderer.BlockCompression = blockCompression;
        var settings = JsonSerializer.Deserialize(manifest, PlayerJson.Default.PlayerSettings)
            ?? throw new InvalidDataException("Missing player settings.");
        EndSession();
        var play = _play;
        play.Stage = new Stage();
        _create = () => new BrowserSession(pack, settings, font, _device, play);
        Begin();
        return _session!.Window.Title;
    }

    [JSExport]
    public static void Frame(double seconds, int width, int height, float scale) => RunFrame(seconds, width, height, scale);

    /// <summary>A picture or clip of the game went to the downloads, or an error says why not.</summary>
    [JSExport]
    public static void Captured(int id, string path, double bytes, double seconds, int frames, string error) =>
        _session?.CaptureHost.Answer(id, path, bytes, seconds, frames, error);

    /// <summary>The canvas entered or left the browser's fullscreen.</summary>
    [JSExport]
    public static void FullscreenChanged(bool active) => _session?.FullscreenChanged(active);

    /// <summary>Whether a script captured the mouse (raw or disabled cursor): the page then holds a pointer lock on the canvas.</summary>
    [JSExport]
    public static bool WantsPointerLock() =>
        _play.State != PlaySessionState.Replaying && _session?.Input.Mice[0].Cursor.CursorMode is CursorMode.Raw or CursorMode.Disabled;

    /// <summary>The page captured or released the pointer: scripts see the mouse cursor as raw or normal.</summary>
    [JSExport]
    public static void PointerLocked(bool locked) =>
        _session!.Input.Apply(new InputStep.CursorChange(locked ? CursorMode.Raw : CursorMode.Normal));

    [JSExport]
    public static void Keyboard(string name, bool down)
    {
        if (Enum.TryParse<Key>(name, out var key) && Enum.IsDefined(key))
            _session!.Input.SetKey(key, down);
    }

    [JSExport]
    public static void MousePosition(float x, float y) => _session!.Input.MoveMouse(new(x, y));

    [JSExport]
    public static void MouseButton(int button, bool down)
    {
        var mapped = button switch { 0 => Silk.NET.Input.MouseButton.Left, 1 => Silk.NET.Input.MouseButton.Middle,
            2 => Silk.NET.Input.MouseButton.Right, 3 => Silk.NET.Input.MouseButton.Button4,
            4 => Silk.NET.Input.MouseButton.Button5, _ => (Silk.NET.Input.MouseButton)(-1) };
        if ((int)mapped >= 0) _session!.Input.SetMouseButton(mapped, down);
    }

    /// <summary>Wheel notches, positive away from the user, as Silk.NET reports them on desktop.</summary>
    [JSExport]
    public static void MouseWheel(float notches) => _session!.Input.ScrollMouse(notches);

    /// <summary>Characters a key press typed, for text fields.</summary>
    [JSExport]
    public static void TypeText(string text) => _session!.Input.TypeText(text);

    /// <summary>A finger on the canvas, in framebuffer pixels: 0 down, 1 moved, 2 up.</summary>
    [JSExport]
    public static void Touch(int finger, int phase, float x, float y) => _session!.Input.Touch(finger, (TouchPhase)phase, new(x, y));

    /// <summary>What the page found out about the device. It says so before Load, for the scripts' Start.</summary>
    /// <param name="touch">It has a touch screen.</param>
    /// <param name="handheld">It is a phone or a tablet.</param>
    /// <param name="mobile">The export's mobile preset applies.</param>
    [JSExport]
    public static void Device(bool touch, bool handheld, bool mobile) => _device = new(touch, handheld, mobile);

    /// <summary>The notch or the system bars moved: how far they reach into the canvas, in CSS pixels.</summary>
    [JSExport]
    public static void SafeArea(float left, float top, float right, float bottom) => _session!.SetSafeArea(new(left, top, right, bottom));

    /// <summary>The page went out of sight, maybe for good.</summary>
    [JSExport]
    public static void Suspend() => _session?.Suspend();

    /// <param name="motors">Whether the browser can shake this pad.</param>
    [JSExport]
    public static void GamepadConnected(int index, string name, bool motors)
    {
        _pads[index] = (name, motors);
        _session!.Input.ConnectGamepad(index, name, (low, high) => BrowserSession.Rumble(index, low, high), motors);
    }

    [JSExport]
    public static void GamepadDisconnected(int index)
    {
        _pads.Remove(index);
        _session!.Input.DisconnectGamepad(index);
    }

    /// <summary>A pad with the standard mapping: its buttons, held ones as bits in the order of the Gamepad API, sticks and triggers.</summary>
    [JSExport]
    public static void GamepadState(int index, int buttons, float leftX, float leftY, float rightX, float rightY, float leftTrigger, float rightTrigger)
    {
        Span<(ButtonName, bool)> states = stackalloc (ButtonName, bool)[StandardButtons.Length];
        for (var button = 0; button < StandardButtons.Length; button++)
            states[button] = (StandardButtons[button].Name, (buttons & 1 << StandardButtons[button].Bit) != 0);
        _session!.Input.SetGamepad(index, states, new(leftX, leftY), new(rightX, rightY), leftTrigger, rightTrigger);
    }

    // Bits 6 and 7 are the triggers, which come as numbers.
    private static readonly (int Bit, ButtonName Name)[] StandardButtons =
    [
        (0, ButtonName.A), (1, ButtonName.B), (2, ButtonName.X), (3, ButtonName.Y), (4, ButtonName.LeftBumper), (5, ButtonName.RightBumper),
        (8, ButtonName.Back), (9, ButtonName.Start), (10, ButtonName.LeftStick), (11, ButtonName.RightStick),
        (12, ButtonName.DPadUp), (13, ButtonName.DPadDown), (14, ButtonName.DPadLeft), (15, ButtonName.DPadRight), (16, ButtonName.Home),
    ];

    [JSExport]
    public static void ResetInput() => _session?.Input.ResetPointerAndKeys();

    [JSExport]
    public static void ResetGpu() => _session?.ResetGpu();

    [JSExport]
    public static void Unload()
    {
        EndSession();
        _pads.Clear();
        _create = null;
        _session?.Dispose();
        _session = null;
    }
}

internal readonly record struct DeviceTraits(bool Touch, bool Handheld, bool Mobile);

internal sealed partial class BrowserSession : IDisposable
{
    private sealed class RunningScene(Scene scene, PackedAssets project, SceneAudio sounds) : IDisposable
    {
        internal readonly Scene Scene = scene;
        internal readonly WebGpuRenderer Renderer = new(project);
        /// <summary>The voices of the scene's Audio source components.</summary>
        internal readonly SceneAudio Sounds = sounds;
        internal readonly VideoService Videos = new(new WebVideo(), key => project.Contains(key) ? project.Open(key) : null);
        internal readonly WebRipples Ripples = new();
        internal readonly WebTerrain Terrain = new(project, scene);
        internal readonly AuthoredEmitters Particles = new();
        internal readonly AuthoredTrails Trails = new();
        /// <summary>The view of each Camera component that is not the main camera, which follows its node.</summary>
        internal readonly Dictionary<Node, View> CameraViews = [];
        /// <summary>The nodes that show a camera's picture, with that camera and the material they had.</summary>
        internal readonly Dictionary<Node, (Node Camera, Material? Original, Material View)> Monitors = [];
        internal readonly List<IDisposable> Owned = [];
        /// <summary>The shared read-only meshes and built-in or glTF materials of the Mesh Renderer keys, one per key.</summary>
        internal readonly Dictionary<string, Mesh> KeyMeshes = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, Material> KeyMaterials = new(StringComparer.Ordinal);
        internal AppServices App = null!;
        internal ScriptSession? Scripts;
        /// <summary>Paces FixedUpdate and the collision callbacks at the desktop's physics rate.</summary>
        internal readonly FixedTimestep Steps = new();
        internal readonly WebContacts Contacts = new();

        public void Dispose()
        {
            Scripts?.Dispose();
            // As the desktop player isolates a scene's widgets: its components' widgets leave the GUI with it.
            if (App is not null)
                foreach (var widget in App.ComponentWidgets.Values)
                    if (widget.Parent is Container parent) parent.Remove(widget);
            foreach (var view in CameraViews.Values) view.Target?.Dispose();
            App?.Surfaces.Dispose();
            Sounds.Dispose();
            Videos.Dispose();
            Renderer.Dispose();
            for (var index = Owned.Count - 1; index >= 0; index--) Owned[index].Dispose();
            Scene.Clear();
        }
    }

    private readonly AssetPack _pack;
    private readonly PackedAssets _project;
    private readonly AudioDevice _audio = new(new WebAudio());
    private readonly Dictionary<string, SoundBuffer> _sounds = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, BuildAssetKind), Texture?> _images = [];
    private readonly Dictionary<string, CubeTexture?> _cubes = new(StringComparer.Ordinal);
    private Func<string, LightProfile>? _profiles;
    private Func<string, AnimatorController>? _controllers;
    private Func<string, SpriteRigAsset>? _spriteRigs;
    private readonly Canvas2D _canvas;
    private readonly Gui _gui;
    private readonly WorldUi _worldUi;
    private readonly SilkGuiInput _guiDevices;
    private readonly GuiInput _guiInput = new();
    private readonly SceneLoading _loading;
    private readonly SaveGames _saves;
    /// <summary>One list for every scene of the session, as on desktop.</summary>
    private readonly SortingLayers _sorting;
    private readonly CollisionMatrix _collisions;
    private readonly WebPhysics _physics;
    private readonly Dictionary<string, Tileset> _tilesets = new(StringComparer.Ordinal);
    private readonly InputBindings _bindings;
    private readonly ProblemReports _problems = new();
    private readonly InputActions _actions;
    private readonly PlayerOptions _options = new();
    private readonly SettingsMenu _menu;
    private readonly Localization _localization = new();
    private readonly Captures _captures;
    private readonly PhotoMode _photo;
    internal WebCaptures CaptureHost { get; }
    private readonly BrowserWindow _browserWindow;
    /// <summary>The window the scripts of every scene drive.</summary>
    internal GameWindow Window { get; }
    private float _guiScale = 1;
    private readonly Dictionary<string, RunningScene> _running = new(StringComparer.Ordinal);
    private readonly Time _time = new();
    private readonly CameraShakes _shakes = new();
    private readonly Vultured.Audio.WeatherThunder _thunder;
    private readonly byte[] _font;
    private WorldTextFont? _worldFont;
    private string? _loadingName;
    /// <summary>The scene being loaded, which its scripts' Start already sees before it joins the running scenes.</summary>
    private RunningScene? _activating;
    internal ScriptedInput Input { get; }

    internal BrowserSession(byte[] pack, PlayerSettings settings, byte[] font, DeviceTraits device, PlaySession play)
    {
        (_play, _settings) = (play, settings);
        var tape = play.Tape;
        Input = play.Input ?? new() { HasTouch = device.Touch };
        var web = settings.Web ?? new();
        _pack = new AssetPack(new MemoryStream(pack, writable: false));
        _project = new PackedAssets(_pack);
        _font = font;
        _canvas = new Canvas2D(new CanvasGeometry(font));
        _guiDevices = new SilkGuiInput(Input);
        _gui = new Gui(_canvas.Font, Theme.Dark(), _guiDevices)
        {
            RoundedMaskTexture = new Texture(GraphicsDevice.Browser, RoundedMask.Size, RoundedMask.Size, RoundedMask.Generate(),
                srgb: false, name: "GUI rounded mask"),
        };
        _worldUi = new WorldUi(_gui, () => _canvas.Geometry.Font) { Painter = new WebWorldCanvasPainter(_project, _canvas.Geometry) };
        _thunder = new Vultured.Audio.WeatherThunder(_audio);
        MeshRenderer.ResolveMesh = KeyMesh;
        MeshRenderer.ResolveMaterial = KeyMaterial;
        Material.ResolveShader = key => (_activating ?? _running.Values.First()).Renderer.ShaderAsset(key);
        Material.ResolveShaderTexture = key => PackageImage(key, _project.ColorKind(key));
        _loading = new SceneLoading(settings.Scenes, Read, Activate, Remove) { Session = play };
        _sorting = (settings.Layers ?? ProjectLayers.Default).Sorting();
        _collisions = (settings.Layers ?? ProjectLayers.Default).Matrix();
        GltfExport.Download = DownloadFile;
        SaveFiles = new WebSaveStorage(settings.Company, settings.Name);
        _saves = new SaveGames(tape?.Storage ?? SaveFiles, _loading) { Now = () => play.Tape?.Now ?? DateTimeOffset.UtcNow };
        _time.FixedStep = tape?.Start.FixedStep;
        _ = _saves.Settings; // Read now, so damaged settings are reported at startup.
        _physics = new WebPhysics(() => _running.Values.Select(item => item.Scene)) {
            Surfaces = { Resolve = PackageSurfaceType }, Decompose = _project.SplitConvex,
            Terrain = () => _loading.Active is { } name && _running.TryGetValue(name, out var item) && item.Scene.Landscape is { Collision: true }
                && item.Terrain.Current() is { } terrain ? new(item.Scene.Root, terrain.Heightfield, terrain.SurfaceAt) : null,
        };
        _audio.AddObstacles(_physics.BlocksSound);
        _audio.Start(settings.Audio, () => _saves.Settings);
        _audio.SendBuses(); // The videos of the first scene name their bus as it loads.
        _bindings = new InputBindings(Input.Keyboards[0].IsKeyPressed);
        _actions = new InputActions(Input, settings.InputActions, () => _saves.Settings, new()
        {
            KeyboardBlocked = () => _gui.WantsKeyboard,
            PointerBlocked = () => _gui.WantsPointer,
            Gui = _gui,
            ToGui = position => position / _guiScale,
            WorldUi = _worldUi,
        });
        _browserWindow = new BrowserWindow(settings.Name, device.Handheld, _gui);
        // The size and mode of the project are the desktop window's; here the canvas fills the page until a script says otherwise.
        Window = new GameWindow(tape is SessionReader ? new SessionWindow(play, _browserWindow) : _browserWindow, web.Over(_browserWindow.Request, device.Handheld, device.Mobile) with { FrameRateCap = settings.Window?.FrameRateCap ?? 0 }, () => _saves.Settings);
        _browserWindow.Begin(Window.Saved);
        Window.Settle();
        _options.Attach(_gui);
        _options.Start(web.Over(settings.Options ?? new(), settings.QualityTiers, device.Mobile), tape?.Start.PlayerSettings == false ? null : () => _saves.Settings, settings.QualityTiers);
        _actions.Options = _options;
        FontFallbacks.Shared.Start(settings.Localization?.Fonts, _project.Open);
        _localization.Start(settings.Localization, _project.Open, tape?.Start.PlayerSettings == false ? null : () => _saves.Settings, tape is null ? BrowserLanguage() : tape.Start.Language);
        _localization.Changed += ShowLanguage;
        _menu = new SettingsMenu(_gui, _options, Window, _audio.Mixer, _actions, () => _saves.Settings, browser: true, _localization);
        CaptureHost = new WebCaptures(settings.Name);
        _captures = new Captures(CaptureHost);
        _photo = new PhotoMode(_gui, _captures, _actions, browser: true);
        // Light images and fog history keyed by the previous session's assets must not leak into this one.
        WebGpuRenderer.ResetSharedGpu();
        WebGpuRenderer.Options = _options;
        foreach (var (name, key) in settings.Input ?? []) _bindings.Set(name, key);
        try
        {
            if (tape is not null) StartScenes(tape.Start.Scene, tape.Start.Additive, tape.Start.State);
            else StartScenes(settings.Scene, settings.Additive ?? [], null);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private Scene Read(string name)
    {
        using var entry = _pack.Open(PlayerPackage.SceneEntry(name));
        return SceneDocument.ReadCooked(entry);
    }

    /// <summary>The running scene <paramref name="node"/> belongs to; the active one for a node outside every scene.</summary>
    private RunningScene SceneOf(Node node)
    {
        var root = node;
        while (root.Parent is { } parent) root = parent;
        if (_activating?.Scene.Root == root) return _activating;
        foreach (var item in _running.Values)
            if (item.Scene.Root == root) return item;
        return _activating ?? _running[_loading.Active!];
    }

    /// <summary>The shared read-only mesh of a Mesh Renderer key in the node's scene, as the desktop's asset manager shares it.</summary>
    private Mesh KeyMesh(Node node, string key)
    {
        var item = SceneOf(node);
        if (!item.KeyMeshes.TryGetValue(key, out var mesh)) item.KeyMeshes[key] = mesh = Mesh.FromKey(key, item.Renderer.FindMesh(key), item.Renderer.FindMorphWeights(key));
        return mesh;
    }

    /// <summary>
    /// The material of a Mesh Renderer key in the node's scene: a material asset or a registered material, as
    /// <c>App.Materials</c> returns it, or one shared material per built-in or glTF material key.
    /// </summary>
    private Material KeyMaterial(Node node, string key)
    {
        var item = SceneOf(node);
        if (item.App?.Materials.Resolve(key) is { } shared) return shared;
        if (item.Renderer.PartAsset(key) is { } asset && item.App?.Materials.Get(asset) is { } replaced) return replaced;
        if (!item.KeyMaterials.TryGetValue(key, out var material))
            item.KeyMaterials[key] = material = new Material(item.Renderer.KeySurface(key)) { Key = key };
        return material;
    }

    private void Activate(string name, Scene scene, SceneLoadMode mode)
    {
        var item = new RunningScene(scene, _project, new SceneAudio(_audio, Sound, OpenAudioStream));
        _activating = item;
        try
        {
            var assets = new AssetManager();
            assets.BindImportedAssets(_project.LoadImported, _project.LoadImported);
            item.Owned.Add(assets);
            // Light components resolve their cookie and image keys through these, so a script reads them from Light, and
            // Decal components their albedo and normal maps.
            scene.ResolveSceneTexture = (key, normal) => PackageImage(key, normal ? BuildAssetKind.Normal : BuildAssetKind.Color);
            scene.ResolveShaderTexture = Material.ResolveShaderTexture;
            scene.ResolveSceneCube = PackageCube;
            scene.ResolveSceneProfile = _profiles ??= LightProfile.Cached(_project.Open);
            scene.ResolveTileset = PackageTileset;
            scene.ResolveWeatherProfile = PackageWeatherProfile;
            scene.ResolveFracture = PackageFracture;
            scene.ResolveRagdoll = PackageRagdoll;
            scene.ResolveAnimatorController = _controllers ??= AnimatorController.Cached(_project.Open);
            scene.ResolveAnimationModel = item.Renderer.Model;
            scene.ResolveAvatar = PackageAvatar;
            scene.ResolveSpriteRig = _spriteRigs ??= SpriteRigAsset.Cached(_project.Open);
            WebGpuRenderer.LoadReflections(scene, key => _pack.Open(PlayerPackage.BakeEntry(key)));
            scene.SortingLayers = _sorting;
            item.App = new AppServices(scene, assets, item.Owned.Add, () => item.Scripts!, _audio, _canvas, _gui,
                item.Renderer.MaterialAsset, _project.Open, _project.OpenTexture)
            {
                Session = _play, Window = Window, Options = _options, SettingsMenu = _menu, Localization = _localization, WorldUi = _worldUi, Captures = _captures, PhotoMode = _photo,
                FrameRequests = WebGpuRenderer.RequestFrame,
                InputBindings = _bindings, Input = _actions, Problems = _problems, Scenes = _loading, Physics = _physics, Ground = _physics.ProbeGround, Clearance = _physics.CameraRoom, Shakes = _shakes, Videos = item.Videos, Nodes = new(nodes => AddNodes(item, nodes), nodes => RemoveNodes(item, nodes), ReadPrefab), Time = _time, SaveStore = _saves,
                SceneAudio = item.Sounds, OpenStream = OpenAudioStream, SharedSurfaces = _physics.Surfaces, SurfaceProbe = _physics.ProbeSurface,
                TerrainGround = item.Terrain.Current, ApplyLandscape = () => item.Terrain.Current(),
                HeightmapReader = key =>
                {
                    var heights = _project.ReadHeightmap(key, out var samples);
                    return new(heights, samples);
                },
                CollisionMatrix2D = _collisions, ModelReader = item.Renderer.Model,
            };
            item.App.AttachGroundMarks(point => item.Renderer.Sheltered(scene, point));
            _worldUi.Add(scene, item.App, main: mode == SceneLoadMode.Replace);
            scene.Cables.ConnectToNodes(item.App);
            if (mode == SceneLoadMode.Replace) _photo.Attach(item.App);
            AddNodes(item, Scene.AuthoredNodes(scene.Root).ToArray());
            item.Scripts = ScriptSession.FromCompiled(scene, Input, item.App, BehaviourRegistry.Create, BehaviourRegistry.CreateLogic);
            scene.Breakables.Notify = item.Scripts.Dispatch;
            scene.Breakables.Connect(item.App, new LooseFragments(_physics));
            // No rigid bodies here, so characters keep to their clips.
            scene.Ragdolls.Connect(item.App.Animators, null, item.App.CharacterOver);
            _saves.Start(new(_saves, name, mode == SceneLoadMode.Additive), scene, item.App, item.Scripts);
        }
        catch
        {
            _worldUi.Remove(scene);
            if (item.App is not null) _photo.Detach(item.App);
            item.Dispose();
            _saves.Remove(scene);
            throw;
        }
        finally
        {
            _activating = null;
        }
        if (mode == SceneLoadMode.Replace)
        {
            _saves.Replace(() =>
            {
                foreach (var key in _running.Keys.ToArray()) Remove(key);
            });
            _gui.Theme = scene.LightUiTheme ? Theme.Light() : Theme.Dark();
        }
        _running.Add(name, item);
    }

    /// <summary>
    /// The scene's Widget components, as SceneRuntime creates them: each joins the widget of its nearest container
    /// ancestor, else the GUI's root.
    /// </summary>
    private void AddWidgets(RunningScene item, IReadOnlyList<Node> nodes)
    {
        foreach (var node in nodes)
            if (node.Components?.Widget is { } settings)
            {
                // A canvas in the world opens a menu of its own, on itself.
                var canvas = _worldUi.CanvasOf(node, item.Scene, item.App);
                var menu = canvas is null || settings.Kind != WidgetKind.SettingsButton ? _menu : canvas.SettingsMenu;
                SceneWidgets.Attach(node, SceneWidgets.Create(node, settings, key => PackageImage(key), menu, _localization), _gui.Root, item.App.ComponentWidgets);
            }
    }

    /// <summary>The scene's Video components, each a player bound to its node's mesh, as SceneRuntime creates them.</summary>
    private static void AddVideos(RunningScene item, IReadOnlyList<Node> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.Components?.Video is not { File: { Length: > 0 } file } settings) continue;
            VideoPlayer player;
            try { player = item.Videos.Open(file); }
            catch (FileNotFoundException)
            {
                Log.Warning($"Video on '{node.Name}': file '{file}' is not in the game package.");
                continue;
            }
            player.Loop = settings.Loop;
            player.Volume = settings.Volume;
            player.Bus = settings.Bus;
            player.BindMaterial(node);
            if (item.App.ComponentWidgets.GetValueOrDefault(node) is Image image) player.BindImage(image);
            if (settings.Autoplay) player.Play();
            item.App.ComponentVideos[node] = player;
        }
    }

    /// <summary>
    /// The scene's Camera components that are not the main camera, as SceneRuntime creates them: each draws into a view
    /// of its own, rendered into a texture of its output size, and a monitor node shows that texture. The browser draws
    /// only views with a texture, so a camera without an output size draws nothing.
    /// </summary>
    private static void AddCameras(RunningScene item, IReadOnlyList<Node> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.Components?.Camera is not { Main: false } camera) continue;
            var view = camera.CreateView();
            view.Owner = node;
            if (camera.OutputWidth > 0) view.Target = new ViewTexture(camera.OutputWidth, camera.OutputHeight, node.Name);
            else Log.Warning($"Camera '{node.Name}' draws into the window, which the browser leaves to the main camera: give it an output size.");
            item.CameraViews.Add(node, view);
            CameraSettings.Follow(view.Camera, node);
            item.Scene.Views.Add(view);
        }
        foreach (var node in nodes)
        {
            if (node.Components?.Camera?.MonitorNode is not { } target || !item.CameraViews.TryGetValue(node, out var view)
                || view.Target is not { } texture) continue;
            var id = Guid.Parse(target);
            var monitor = Scene.AuthoredNodes(item.Scene.Root).FirstOrDefault(candidate => candidate.Id == id && candidate.MeshRenderer?.Mesh is not null)
                ?? throw new ArgumentException($"Camera '{node.Name}' needs a monitor node with a mesh.");
            var material = item.App.CreateViewMaterial(texture);
            item.Monitors[monitor] = (node, monitor.MeshRenderer!.Material, material);
            monitor.MeshRenderer.Material = material;
        }
    }

    /// <summary>
    /// The scene's World Text components, as SceneRuntime creates them. The page's Inter Regular stands in for the desktop's
    /// system font; its signed distance atlas is baked once per session, when a scene first needs it.
    /// </summary>
    private void AddWorldText(Scene scene, IReadOnlyList<Node> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.Components?.WorldText is not { } settings) continue;
            var text = settings.Create(node, _worldFont ??= new WorldTextFont(_font));
            scene.WorldTexts.Add(text);
            if (settings.TextKey is not { } key) continue;
            text.Text = _localization.Text(key);
            text.Key = key;
        }
    }

    /// <summary>The language of the game changed: the components with keys show their texts in it.</summary>
    private void ShowLanguage(Localization texts)
    {
        // A script can choose the language while its scene is still starting.
        foreach (var item in _activating is { App: not null } starting ? _running.Values.Append(starting) : _running.Values)
        {
            foreach (var (node, widget) in item.App.ComponentWidgets)
                if (node.Components?.Widget is { HasKeys: true } settings) SceneWidgets.Localize(widget, settings, key => PackageImage(key), texts);
            foreach (var text in item.Scene.WorldTexts)
                if (text.Key is { } key) text.Text = texts.Text(key);
        }
    }

    /// <summary>The language the browser is set to.</summary>
    private static string? BrowserLanguage()
    {
        using var navigator = System.Runtime.InteropServices.JavaScript.JSHost.GlobalThis.GetPropertyAsJSObject("navigator");
        return navigator?.GetPropertyAsString("language");
    }

    /// <summary>
    /// The scene's Particle emitter components, created when the scene loads as SceneRuntime creates them. Emitters that
    /// name the same texture share one <see cref="Texture"/> for the session, so they share its upload and their draws.
    /// </summary>
    private void AddParticles(RunningScene item, IReadOnlyList<Node> nodes)
    {
        foreach (var node in nodes)
            if (node.Components?.Particles is { } settings)
                item.Particles.Add(item.Scene, node, settings).Texture = settings.Texture is { } key ? PackageImage(key) : null;
    }

    /// <summary>The scene's Trail components, created when the scene loads as SceneRuntime creates them.</summary>
    private void AddTrails(RunningScene item, IReadOnlyList<Node> nodes)
    {
        foreach (var node in nodes)
            if (node.Components?.Trail is { } settings)
                item.Trails.Add(item.Scene, node, settings, settings.Texture is { } key ? PackageImage(key) : null);
    }

    /// <summary>The tileset a Tilemap names, read once per session.</summary>
    private Tileset PackageTileset(string key)
    {
        if (_tilesets.TryGetValue(key, out var tileset)) return tileset;
        using var reader = new StreamReader(_project.Open(key));
        return _tilesets[key] = Tileset.Parse(reader.ReadToEnd());
    }

    private FractureData PackageFracture(string key)
    {
        using var stream = _project.Open(key);
        return FractureData.Read(stream);
    }

    private RagdollProfile PackageRagdoll(string key)
    {
        using var reader = new StreamReader(_project.Open(key));
        return RagdollProfile.Parse(reader.ReadToEnd());
    }

    private HumanoidAvatar PackageAvatar(string key)
    {
        using var reader = new StreamReader(_project.Open(key));
        return HumanoidAvatar.Parse(reader.ReadToEnd());
    }

    private WeatherProfile PackageWeatherProfile(string key)
    {
        using var reader = new StreamReader(_project.Open(key));
        return WeatherProfile.Parse(reader.ReadToEnd());
    }

    private SurfaceType PackageSurfaceType(string key)
    {
        using var reader = new StreamReader(_project.Open(key));
        return SurfaceType.Parse(reader.ReadToEnd());
    }

    /// <summary>
    /// The image a component names (a particle sprite, a trail image, a light cookie or image, a decal's maps), loaded
    /// once per session so its users share one upload; null, with a warning, when it is not in the package.
    /// </summary>
    private Texture? PackageImage(string key, BuildAssetKind kind = BuildAssetKind.Color)
    {
        if (_images.TryGetValue((key, kind), out var image)) return image;
        using var stream = _project.OpenTexture(key, kind);
        if (stream is null) Log.Warning($"The image '{key}' is not in the game package: its component draws without it.");
        return _images[(key, kind)] = stream is null ? null : Texture.FromPackage(key, kind, stream, open: () => _project.OpenTexture(key, kind));
    }

    /// <summary>A point light's cube cookie from its six face images, loaded once per session; null, with a warning, when one is missing.</summary>
    private CubeTexture? PackageCube(string key)
    {
        if (_cubes.TryGetValue(key, out var cube)) return cube;
        try
        {
            cube = CubeTexture.FromImages(key.Split(';'), face => _project.OpenTexture(face, BuildAssetKind.Pixels)
                ?? throw new FileNotFoundException($"The cube face '{face}' is not in the game package."));
            cube.Key = key;
        }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidDataException)
        {
            Log.Warning($"A point light shines without its cookie: {error.Message}");
        }
        return _cubes[key] = cube;
    }

    private void Remove(string name)
    {
        if (!_running.Remove(name, out var item)) return;
        _worldUi.Remove(item.Scene);
        _photo.Detach(item.App);
        item.Dispose();
        _saves.Remove(item.Scene);
    }

    /// <summary>A component clip, decoded once per session and shared by every source that plays it.</summary>
    private SoundBuffer Sound(string key)
    {
        if (!_sounds.TryGetValue(key, out var sound)) _sounds[key] = sound = new SoundBuffer(_audio, _project.ReadAudio(key));
        return sound;
    }

    private AudioStream OpenAudioStream(string key)
    {
        if (!_project.Contains(key)) throw new FileNotFoundException(
            $"The sound '{key}' is not in the game package. Name it in a script string literal or a scene, or list it in build.extraAssets.", key);
        if (_project.IsDecodedAudio(key)) return new(_audio, _project.ReadAudio(key));
        using var file = _project.Open(key);
        using var bytes = new MemoryStream();
        file.CopyTo(bytes);
        return new(_audio, key, bytes.ToArray());
    }

    /// <summary>Seconds the last frame spent in C# and in recording its draws.</summary>
    private float _frameWork;
    private readonly List<View> _seenViews = [];

    /// <param name="draw">False for a frame of a replay that nobody has to see.</param>
    internal void Frame(double seconds, int width, int height, float scale, bool draw = true)
    {
        var started = Stopwatch.GetTimestamp();
        seconds = _play.BeginFrame(Math.Clamp(seconds, 0, 0.1), SessionBlocks.None, Math.Max(1, width), Math.Max(1, height)) ?? Math.Clamp(seconds, 0, 0.1);
        if (_play.Resumed) _actions.Skip();
        // The game of a replay has the size of its recording. The page shows it as large as the canvas is.
        var (pictureWidth, pictureHeight) = (Math.Max(1, width), Math.Max(1, height));
        if (_play.Tape is SessionReader tape) (width, height, scale) = (tape.Width, tape.Height, tape.Start.Scale);
        // The browser does not say when the graphics card finished, so a frame's time comes from its interval. The work of the
        // previous frame here tells the automatic quality when the scripts are what is slow.
        if (_play.Tape is null) _options.Graphics.Advance(new((float)seconds, _frameWork, null), hold: _loading.HasPending);
        _canvas.Geometry.BeginFrame(new(Math.Max(1, width), Math.Max(1, height)), scale);
        _loading.Update();
        if (_loadingName != _loading.Loading)
        {
            _loadingName = _loading.Loading;
            LoadingStatus(_loadingName ?? "");
        }
        _time.Advance(seconds);
        UpdateGui(scale);
        _actions.Update(_time.UnscaledDelta);
        _browserWindow.Size = new(Math.Max(1, width), Math.Max(1, height));
        Window.Update();
        foreach (var item in _running.Values) item.App.RestoreSprings();
        _saves.Update(_time);
        var active = _running[_loading.Active!].Scene;
        active.Wind.Advance(_time.Delta);
        active.GroundMarks.Advance((float)_time.Delta);
        foreach (var item in _running.Values)
        {
            item.Scene.Cameras.Restore();
            item.App.ViewportSize = new(Math.Max(1, width), Math.Max(1, height));
            // Animators advance before the scripts, as on desktop, so a script reads and overrides this frame's pose.
            item.App.AdvanceAnimators(_time.Delta, item.Scripts!);
            item.Scripts!.Update(_time);
            item.Ripples.Update(item.Scene, _time.Total);
            UpdateCharacters(item);
            item.App.Splines.Update();
            item.App.Terrain.Update();
            item.Scene.Navigation.Update(item.Scene.Root, _time.Delta);
            item.App.Systems.Update(item.App.Entities, _time.Delta);
            item.App.Tweens.Update(_time);
            item.App.Scene2D.ReadKeys(_gui.WantsKeyboard ? null : Input.Keyboards[0]);
            item.Scene.Breakables.Update((float)_time.Delta);
            item.Scene.Ragdolls.Update((float)_time.Delta);
            for (var steps = item.Steps.Advance(_time.Delta); steps > 0; steps--)
            {
                item.Scripts!.FixedUpdate(item.Steps.StepSeconds);
                item.Scene.Cables.Step(item.Steps.StepSeconds);
                LooseFragments.Step(item.Scene.Breakables, item.Steps.StepSeconds);
                item.App.Scene2D.Step(item.Steps.StepSeconds, item.Scripts);
                item.Contacts.Step(Characters(item), item.Scripts);
                item.App.Recorders.Step(item.Steps.StepSeconds);
            }
            item.App.Scene2D.Present(item.Steps.Alpha);
            item.Scene.Cables.Alpha = item.Steps.Alpha;
            item.App.Surfaces.Update((float)_time.Delta);
            item.App.Recorders.Update(_time);
        }
        // LateUpdate runs once every scene has updated; whatever follows a node then reads its final pose.
        foreach (var item in _running.Values)
        {
            item.App.SolveConstraints(_time.Delta);
            WalkGroundMarks(item);
            item.Scripts!.LateUpdate(_time);
            item.App.FollowCameras2D(_time.Delta);
            item.App.UpdateCameras(_time);
            item.App.FrameCameras2D();
            item.Sounds.Update(item.Scene);
            item.Videos.Update();
            // Authored emitters and trails follow their nodes after the scripts, and every emitter steps, as on desktop.
            item.Particles.Follow();
            item.Scene.UpdateEmitters(_time.Delta);
            item.Trails.Follow(_time.Delta);
            foreach (var (node, view) in item.CameraViews) CameraSettings.Follow(view.Camera, node);
            item.Scene.Decals.Update(_time.Delta);
            foreach (var (node, widget) in item.App.ComponentWidgets) widget.Visible = node.VisibleInHierarchy;
        }
        if (_gui.OnlyDialogs) _canvas.Geometry.BeginFrame(_canvas.Size, _canvas.Scale);
        _gui.Draw(_canvas);
        var (drawnWidth, drawnHeight) = draw ? CaptureHost.Begin(pictureWidth, pictureHeight) : (pictureWidth, pictureHeight);
        if (draw) CaptureHost.Draw(_canvas);
        var camera = active.MainCamera;
        CameraUnderwater.Update([.. _running.Values.Select(item => item.Scene)], camera.Position);
        active.Weather?.RaiseEvents();
        _audio.SetListener(camera.Position, camera.Forward, camera.Up);
        // Music and mixer fades keep their pace while Time.Scale slows or pauses the game, as on desktop.
        _audio.Update(_running.Values.Select(item => item.Scene), _time.UnscaledDelta);
        _audio.Flush(_time.UnscaledDelta);
        // The active scene's weather advances on the simulation clock after the scripts, as Application does.
        active.Weather?.Advance(_time.Delta, camera.Position);
        _thunder.Update(active.Weather, camera.Position, _time.Total);
        (camera, var sceneWidth, var sceneHeight) = WebGpuRenderer.FitPicture(camera, drawnWidth, drawnHeight, CaptureHost.IsPhoto);
        WebSceneRendering.TargetViews(active.Views, _seenViews);
        SceneAnimation.Look([active, .. _running.Values.Select(item => item.Scene).Where(scene => scene != active)], camera,
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_seenViews), (float)sceneWidth / sceneHeight, _options.Graphics.Active, picture: true);
        SceneLods.Choose([active, .. _running.Values.Select(item => item.Scene).Where(scene => scene != active)], camera,
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_seenViews), _options.Graphics.Active, picture: true);
        if (!draw)
        {
            _time.CountFrame();
            return;
        }
        WebGpuRenderer.BeginFrame(_project, active, _running.Values.Select(item => item.Scene), camera, sceneWidth,
            sceneHeight, _time.Total);
        _worldUi.Draw([camera, .. _running.Values.SelectMany(item => item.Scene.Views).Select(view => view.Camera)], _canvas.Size);
        var shelter = _running[_loading.Active!].Renderer;
        foreach (var item in _running.Values)
        {
            item.Renderer.DrawTerrain(item.Scene == active ? item.Terrain.Current() : null, camera, (float)sceneWidth / sceneHeight);
            item.Renderer.DrawScene(item.Scene, camera, item.Videos);
            item.Renderer.DrawWater(item.Scene, camera, _time.Delta, active.Weather, point => shelter.Sheltered(active, point));
        }
        WebGpuRenderer.DrawDecals(_project, camera, _running.Values.Select(item => item.Scene), sceneWidth, sceneHeight);
        WebGpuRenderer.DrawSprites(_project, camera, _options.Reduce(active.Rendering), _running.Values.Select(item => item.Scene), sceneWidth, sceneHeight);
        WebGpuRenderer.DrawTrails(_project, camera, _running.Values.Select(item => item.Scene));
        WebGpuRenderer.DrawParticles(_project, camera, _running.Values.Select(item => item.Scene));
        WebGpuRenderer.DrawWorldText(_project, active, _running.Values.Select(item => item.Scene), camera, sceneHeight);
        WebGpuRenderer.DrawViews(_project, active);
        WebGpuRenderer.DrawCanvas(_project, _canvas.Geometry, active.Rendering.PostProcessing);
        WebGpuRenderer.EndFrame();
        CaptureHost.End();
        _time.CountFrame();
        _frameWork = (float)Stopwatch.GetElapsedTime(started).TotalSeconds;
    }

    /// <summary>
    /// Routes the frame's mouse, wheel and key events to the GUI before the scripts run, as Application does. The page
    /// reports the pointer in framebuffer pixels and the GUI works in the canvas's logical units. Under a pointer lock
    /// the cursor is hidden, so the screen's GUI sees no pointer and the World canvases have the middle of the screen.
    /// </summary>
    private void UpdateGui(float scale)
    {
        scale = scale > 0 && float.IsFinite(scale) ? scale : 1;
        _guiScale = scale;
        _gui.Font = _canvas.Font;
        _gui.PointerIsFinger = Input.HasFinger;
        _guiDevices.PollGamepads(_gui.WantsGamepad, _time.UnscaledDelta);
        _guiDevices.Drain(_guiInput, pointerBlocked: false, keyboardBlocked: false);
        var events = _guiInput.Events;
        for (var index = 0; index < events.Count; index++)
            if (events[index].Kind is GuiEventKind.PointerMove or GuiEventKind.PointerDown or GuiEventKind.PointerUp)
                events[index] = events[index] with { Position = events[index].Position / scale };
        var captured = Input.Mice[0].Cursor.CursorMode is CursorMode.Raw or CursorMode.Disabled;
        _worldUi.Route(_guiInput, _canvas.Size, captured, _running[_loading.Active!].Scene.MainCamera);
        if (captured)
        {
            events.RemoveAll(static e => e.Kind is GuiEventKind.PointerMove or GuiEventKind.PointerDown or GuiEventKind.Wheel);
            _guiInput.PointerLeave();
        }
        // Menus keep their pace while Time.Scale slows or pauses the game.
        _gui.Update(_guiInput, _canvas.Size, _time.UnscaledDelta);
        _guiInput.Clear();
        _worldUi.Update(_time.UnscaledDelta);
    }

    private static IEnumerable<WebCharacter> Characters(RunningScene item)
    {
        foreach (var node in WebPhysics.Nodes(item.Scene.Root))
            if (node.Components?.Character is not null && item.App.GetCharacter(node) is { IsDestroyed: false } character)
                yield return character.Capsule;
    }

    // Characters print their steps as on desktop. The browser simulates no vehicles or bodies that could leave marks.
    private void WalkGroundMarks(RunningScene item)
    {
        if (!item.Scene.GroundMarks.TakesCharacters || !(_time.Delta > 0)) return;
        foreach (var node in WebPhysics.Nodes(item.Scene.Root))
            if (node.Components?.Character is not null && item.App.GetCharacter(node) is { IsDestroyed: false } character)
                item.App.WalkGroundMarks(character, node, node.WorldMatrix.Translation, character.IsGrounded);
        item.App.EndGroundWalks();
    }

    private void UpdateCharacters(RunningScene item)
    {
        var keyboard = Input.Keyboards[0];
        foreach (var node in WebPhysics.Nodes(item.Scene.Root))
        {
            if (node.Components?.Character is not { Keyboard: true } config ||
                item.App.GetCharacter(node) is not { IsDestroyed: false } character) continue;
            var forward = item.Scene.MainCamera.Forward;
            forward.Y = 0;
            forward = forward.LengthSquared() < 1e-6f ? -System.Numerics.Vector3.UnitZ : System.Numerics.Vector3.Normalize(forward);
            var right = System.Numerics.Vector3.Cross(forward, System.Numerics.Vector3.UnitY);
            var motion = forward * (Down(Key.W) - Down(Key.S)) + right * (Down(Key.D) - Down(Key.A));
            if (motion.LengthSquared() > 0) motion = System.Numerics.Vector3.Normalize(motion) * config.MoveSpeed;
            if (Down(Key.Space) > 0) character.Jump();
            character.Move(motion, _time.Delta);
            if (config.FollowCamera) item.Scene.MainCamera.Position = node.WorldMatrix.Translation + config.CameraOffset;
        }
        int Down(Key key) => keyboard.IsKeyPressed(key) ? 1 : 0;
    }

    internal void SetSafeArea(Thickness area) => _browserWindow.SafeArea = area;

    /// <summary>Lets go of every key and finger, whose release the page will not hear, and writes changed settings.</summary>
    internal void Suspend()
    {
        Input.ResetPointerAndKeys();
        _saves.Flush();
    }

    internal void FullscreenChanged(bool active) => _browserWindow.FullscreenChanged(active);

    internal void ResetGpu()
    {
        foreach (var item in _running.Values) item.Renderer.ResetGpu();
        WebGpuRenderer.ResetSharedGpu();
        WebGpuRenderer.ForgetCanvasAtlas();
        _worldUi.Invalidate();
    }

    public void Dispose()
    {
        _captures.Close();
        foreach (var key in _running.Keys.ToArray()) Remove(key);
        WebGpuRenderer.ReleaseWorldText();
        WebGpuRenderer.ReleaseParticleSprites();
        WebGpuRenderer.ReleaseTrailTextures();
        WebGpuRenderer.ReleaseSprites();
        WebGpuRenderer.ReleaseScriptTextures();
        WebGpuRenderer.ReleaseScriptMeshes();
        MeshRenderer.ResolveMesh = null;
        MeshRenderer.ResolveMaterial = null;
        Material.ResolveShader = null;
        Material.ResolveShaderTexture = null;
        _thunder.Dispose();
        _gui.RoundedMaskTexture?.Dispose();
        foreach (var sound in _sounds.Values) sound.Dispose();
        _sounds.Clear();
        _images.Clear();
        _cubes.Clear();
        _loading.Dispose();
        _actions.Dispose();
        _saves.Close();
        Input.Dispose();
        _pack.Dispose();
    }

    /// <summary>Runs a pad's motors at this strength until the next call.</summary>
    [JSImport("rumble", "vulturedWeb")]
    internal static partial void Rumble(int index, float low, float high);

    /// <summary>Offers the player a file, as a link with a download attribute does.</summary>
    [JSImport("downloadFile", "vulturedWeb")]
    private static partial void DownloadFile(string name, byte[] bytes);

    [JSImport("loadingStatus", "vulturedWeb")]
    private static partial void LoadingStatus(string scene);
}
