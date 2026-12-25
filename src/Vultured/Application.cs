using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Vultured.Ui;
#if !VULTURED_DISTRIBUTION
using ImGuiNET;
#endif
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace Vultured;

public sealed record ApplicationOptions
{
    public string Title { get; init; } = "Vultured";
    public int Width { get; init; } = 1280;
    public int Height { get; init; } = 720;
    public bool Borderless { get; init; }
    /// <summary>Opens the window maximized, with its title bar; <see cref="Width"/> and <see cref="Height"/> become the restored size.</summary>
    public bool Maximized { get; init; }

    /// <summary>False keeps the window off the screen, for runs that only write pictures.</summary>
    public bool Visible { get; init; } = true;

    /// <summary>Enables the Vulkan validation layers when they are installed.</summary>
    public bool Validation { get; init; }
    /// <summary>Allow Vulkan ray-query features when the device supports them.</summary>
    public bool EnableRayQuery { get; init; } = true;

    /// <summary>
    /// Lets the editor's Frame Debugger show the images of a captured frame. Costs a little on every image and descriptor
    /// the renderer makes; <see cref="AppServices.CaptureFrame"/> works without it.
    /// </summary>
    public bool FrameDebugger { get; init; }

    /// <summary>MSAA sample count, clamped to what the GPU supports.</summary>
    public int Samples { get; init; } = 4;

    /// <summary>Waits for the display before presenting. False uncaps the frame rate, for measuring.</summary>
    public bool VSync { get; init; } = true;

    /// <summary>Closes the application after this many presented frames. Used by automated runs.</summary>
    public int? FrameLimit { get; init; }

    /// <summary>
    /// Makes runs reproducible: 1/60 s per frame, <see cref="Time.Total"/> counted in frames, clouds and sky reflections
    /// driven by that clock, input script waits counted in frames, and no stats window. Animation that depends only on <see cref="Time"/> and seeded random
    /// numbers then draws the same image on every run.
    /// </summary>
    public bool Deterministic { get; init; }

    /// <summary>Writes the last frame (the one at <see cref="FrameLimit"/>) to this PNG file. Needs <see cref="FrameLimit"/>.</summary>
    public string? ScreenshotPath { get; init; }

    /// <summary>
    /// Writes every presented frame to this folder as <c>frame-00001.png</c>, <c>frame-00002.png</c>, and so on, for
    /// encoding into a video. Needs <see cref="FrameLimit"/>; with <see cref="Deterministic"/> the frames are 1/60 s apart.
    /// </summary>
    public string? CaptureDirectory { get; init; }

    /// <summary>TrueType file for <see cref="Application.Canvas"/> text. Null picks a system font.</summary>
    public string? FontPath { get; init; }

    /// <summary>TrueType file for the ImGui overlay. Null uses ImGui's built-in font.</summary>
    public string? DebugFontPath { get; init; }
#if !VULTURED_DISTRIBUTION
    internal Action<ImFontAtlasPtr, float>? ConfigureDebugFontAtlas { get; init; }
#endif
    public bool DebugOverlay { get; init; } = true;
    /// <summary>Replaces the real keyboard and mouse with this <see cref="ScriptedInput"/> script. Used by automated runs.</summary>
    public string? InputScript { get; init; }

    /// <summary>
    /// Shows this debug view in every view of the run, over <see cref="SceneRendering.DebugView"/> and
    /// <see cref="View.DebugView"/>. For captures; null leaves the choice to the scene and its scripts.
    /// </summary>
    public DebugView? DebugView { get; init; }
}

/// <summary>
/// Owns the window, the graphics device, the renderer and the scene, and runs the main loop.
/// Derive from it and override <see cref="OnLoad"/> and <see cref="OnUpdate"/>.
/// </summary>
public abstract partial class Application : IDisposable
{
    private ApplicationOptions _options;
    private readonly List<IDisposable> _resources = [];
    private readonly List<RenderItem> _renderItems = [];
    private readonly List<DecalInstance> _renderDecals = [];
    private readonly List<ProjectorInstance> _renderProjectors = [];
    private readonly List<ElectricArcInstance> _renderElectricArcs = [];
    private readonly SilkGuiInput _guiDevices;
    private readonly GuiInput _guiInput = new();

    public IWindow Window { get; }
    /// <summary>The name the application started with, whatever its title bar says now.</summary>
    internal string Name => _options.Title;
    private readonly DesktopWindow _desktopWindow;
    private readonly FramePacer _pacer = new();
    /// <summary>The window scripts reach as <see cref="AppServices.Window"/>. The editor puts its App view here.</summary>
    internal virtual IWindowBackend WindowBackend => _desktopWindow;
    /// <summary>Applies what was asked of the window. Only between frames.</summary>
    internal void FlushWindow() => _desktopWindow.Flush();
    public IInputContext Input { get; }
    /// <summary>The input behaviours receive as <see cref="Behaviour.Input"/>. The editor narrows it so Play cannot keep its cursor.</summary>
    internal virtual IInputContext ScriptInput => Session.Input ?? Input;
    public GraphicsDevice Device { get; }
    public Renderer Renderer { get; }
    public Scene Scene { get; protected set; } = new();
    protected virtual Camera RenderCamera => Scene.MainCamera;

    /// <summary>Brings <see cref="Scene.Underwater"/> up to date and raises what the weather has to tell. A host whose scripts can throw does it where it catches them.</summary>
    internal virtual void UpdateUnderwater(IReadOnlyList<Scene> scenes, Vector3 camera)
    {
        CameraUnderwater.Update(scenes, camera);
        scenes[0].Weather?.RaiseEvents();
    }
    internal virtual ReadOnlySpan<View> RenderViews => CollectionsMarshal.AsSpan(Scene.Views);
    /// <summary>The clock scripts reach as <see cref="AppServices.Time"/>.</summary>
    internal virtual Time GameTime => Time;
    internal virtual float? SimulationDelta => Time.Delta;
    internal virtual double SimulationSeconds => Time.Total;
    internal virtual void BeginCanvasFrame() => Canvas.BeginFrame();
    internal bool IsDeterministic => _options.Deterministic;
    internal virtual bool UseSimulationDeltaForVideos => _options.Deterministic;
    internal virtual bool GuiPointerBlocked => _debugUi?.WantsMouse == true;
    internal virtual bool GuiKeyboardBlocked => DebugUiWantsKeyboard;
    internal virtual bool GuiGamepadBlocked => _debugUi?.WantsGamepad == true;
    internal virtual void OnDebugUiRendered() { }
    internal virtual Vector2 GuiPointerOrigin => Vector2.Zero;

    private readonly LightGather _lights = new();

    /// <summary>Gathers the frame's lights from the light components: the sun from <see cref="Scene"/>, local lights from every scene drawn.</summary>
    internal virtual void GatherLights(LightGather lights)
    {
        lights.Add(Scene, sun: true);
        foreach (var scene in AdditiveScenes) lights.Add(scene, sun: false);
    }

    /// <summary>False holds <see cref="SceneRendering.TimeOfDay"/> still, e.g. while an editor shows the authored scene.</summary>
    protected virtual bool AdvanceTimeOfDay => true;
    public Time Time { get; } = new();

    /// <summary>Dear ImGui overlay. Build windows with the <c>ImGui</c> API inside <see cref="OnUpdate"/>.</summary>
    private readonly DebugUi? _debugUi = null;
    public DebugUi Ui => _debugUi ?? throw new InvalidOperationException("The debug overlay is disabled.");
    internal bool DebugUiWantsKeyboard => Session.Blocks(SessionBlocks.DebugKeyboard, _debugUi?.WantsKeyboard == true);
    protected virtual IReadOnlyList<Scene> AdditiveScenes => Array.Empty<Scene>();
    private readonly List<Scene> _waterScenes = [];
    private Scene[] _loadedScenes = [];

    /// <summary>Hands the renderer the Post volumes and Reflection probes of the loaded scenes and the main camera's exposure meter.</summary>
    private void RefreshPostVolumes(float seconds)
    {
        if (!_loadedScenes.AsSpan().SequenceEqual(CollectionsMarshal.AsSpan(_waterScenes))) _loadedScenes = [.. _waterScenes];
        foreach (var scene in _loadedScenes) scene.LoadedWith = _loadedScenes;
        Renderer.PostVolumes.Refresh(_loadedScenes);
        Renderer.ReflectionProbes.Refresh(_loadedScenes);
        (Renderer.MainMeter, Renderer.MeterCamera) = (Scene.ExposureMeter, Scene.MainCamera);
        // The editor's views adapt in real time while the scene stands still.
        Renderer.AdaptationSeconds = SimulationDelta ?? MathF.Min(seconds, 0.1f);
    }

    /// <summary>Audio output. Runs silent when the machine has no audio device.</summary>
    public AudioDevice Audio { get; }
    private readonly List<VideoService> _videoServices = [];
    private readonly List<VideoService> _updatingVideos = [];

    internal VideoService CreateVideos()
    {
        var service = new VideoService(Device, Renderer, _options.Deterministic ? null : Audio);
        _videoServices.Add(service);
        return service;
    }

    internal void ReleaseVideos(VideoService service)
    {
        _videoServices.Remove(service);
        service.Dispose();
    }

    private void UpdateVideos(double elapsed)
    {
        _updatingVideos.AddRange(_videoServices);
        try
        {
            foreach (var service in _updatingVideos) service.Update(elapsed);
        }
        finally { _updatingVideos.Clear(); }
    }
    private readonly Vultured.Audio.WeatherThunder _weatherThunder;

    /// <summary>2D text and sprites in pixels, drawn under the debug UI. Draw from <see cref="OnUpdate"/>.</summary>
    public Canvas2D Canvas { get; }

    /// <summary>
    /// In-game GUI (widgets, layout, focus, themes) drawn on <see cref="Canvas"/> above what <see cref="OnUpdate"/>
    /// draws there, and under the debug UI. Add widgets to <c>Gui.Root</c>; it updates before <see cref="OnUpdate"/>.
    /// </summary>
    public Gui Gui { get; }

    /// <summary>The GUIs on objects of the scenes, and what the player's pointer does on them.</summary>
    internal WorldUi WorldUi { get; }
    private readonly WorldCanvasPainter _worldPainter;

    /// <summary>The player's options, which scripts reach as <see cref="AppServices.Options"/>. A player starts them with its settings.</summary>
    internal PlayerOptions PlayerOptions { get; } = new();

    /// <summary>Takes the pictures and clips of <see cref="AppServices.Captures"/>.</summary>
    internal DesktopCaptures CaptureHost { get; }

    /// <summary>Shows the built-in window with frame statistics and renderer settings.</summary>
    public bool ShowStats { get; set; } = true;

    protected Application(ApplicationOptions options)
    {
        _options = options;
        if (options.ScreenshotPath is not null && options.FrameLimit is null)
            throw new ArgumentException("ScreenshotPath needs FrameLimit to know which frame to save.", nameof(options));
        if (options.CaptureDirectory is not null && (options.FrameLimit is null || options.ScreenshotPath is not null))
            throw new ArgumentException("CaptureDirectory needs FrameLimit and cannot be combined with ScreenshotPath.", nameof(options));
        if (options.CaptureDirectory is { } directory) Directory.CreateDirectory(directory);
        if (options.Deterministic)
        {
            Time.FixedStep = 1f / 60f;
            ShowStats = false;
        }
        Window = Silk.NET.Windowing.Window.Create(WindowOptions.DefaultVulkan with
        {
            Title = options.Title,
            Size = new Vector2D<int>(options.Width, options.Height),
            // Windows keeps a window with a border no larger than the screen, and a hidden one is there for its picture.
            WindowBorder = options.Borderless || !options.Visible ? WindowBorder.Hidden : WindowOptions.DefaultVulkan.WindowBorder,
            WindowState = options.Maximized ? WindowState.Maximized : WindowState.Normal,
            IsVisible = options.Visible,
        });
        DeviceRequirements.OpenWindow(Window.Initialize, () => Silk.NET.GLFW.GlfwProvider.GLFW.Value.VulkanSupported());
        Input = options.InputScript is { } script
            ? new ScriptedInput(script, Window) { FixedStep = options.Deterministic ? Time.FixedStep : null }
            : Window.CreateInput();
        Device = new GraphicsDevice(Window, options.Validation, enableRayQuery: options.EnableRayQuery, frameDebugger: options.FrameDebugger);
        Device.Streaming.Api.Reset(options.Deterministic);
        Renderer = new Renderer(Device, Window, options.Samples, options.VSync) { ForcedDebugView = options.DebugView };
        _desktopWindow = new DesktopWindow(Window, Renderer, options);
#if !VULTURED_DISTRIBUTION
        if (options.DebugOverlay)
        {
            _debugUi = new DebugUi(Device, Window, Input, Renderer.OutputFormat, Renderer.FramesInFlight, options.DebugFontPath, options.ConfigureDebugFontAtlas);
            Renderer.Overlay = _debugUi;
        }
#endif
        // A deterministic run mixes exactly the frames it simulates, for no one to hear, so its meters repeat.
        Audio = new AudioDevice(output: !options.Deterministic);
        _weatherThunder = new Vultured.Audio.WeatherThunder(Audio);
        Canvas = new Canvas2D(Device, Window, Renderer.OutputFormat, Renderer.FramesInFlight, options.FontPath);
        Renderer.Canvas = Canvas;
        _guiDevices = new SilkGuiInput(Input);
        Gui = new Gui(Canvas.Font, Theme.Dark(), _guiDevices)
        {
            RoundedMaskTexture = Own(new Texture(Device, RoundedMask.Size, RoundedMask.Size, RoundedMask.Generate(),
                srgb: false, name: "GUI rounded mask")),
        };
        PlayerOptions.Attach(Gui);
        WorldUi = new(Gui, () => Canvas.BakedFont) { Painter = _worldPainter = new(Device, Renderer, Canvas, Renderer.FramesInFlight) };
        CaptureHost = new(this, format => new Canvas2D(Device, Window, format, Renderer.FramesInFlight, options.FontPath));
        Renderer.Options = PlayerOptions;
        Log.Info($"GPU: {Device.AdapterName}");
    }

    /// <summary>Creates a fly camera that stands down while the debug UI or the GUI wants the mouse or keyboard.</summary>
    public FlyCameraController CreateFlyCamera() => new(Scene.MainCamera, Input)
    {
        MouseBlocked = () => (_debugUi?.WantsMouse == true) || Gui.WantsPointer,
        KeyboardBlocked = () => DebugUiWantsKeyboard || Gui.WantsKeyboard,
        GamepadBlocked = () => _debugUi?.WantsGamepad == true,
    };

    /// <summary>Called once before the first frame. Create meshes, textures and nodes here.</summary>
    protected virtual void OnLoad() { }

    /// <summary>Called before the retained GUI processes input and lays out its widgets.</summary>
    protected virtual void OnBeforeUpdate() { }

    /// <summary>Called every frame before drawing.</summary>
    protected virtual void OnUpdate() { }

    /// <summary>Called once after the last frame, before the summary is logged and anything is disposed.</summary>
    protected virtual void OnUnload() { }

    protected virtual void OnDrawOverlay() { }

    /// <summary>Registers a GPU resource to be disposed when the application shuts down.</summary>
    protected T Own<T>(T resource) where T : IDisposable
    {
        _resources.Add(resource);
        return resource;
    }

    /// <summary>The file frame <paramref name="frame"/> (counted from 1) is written to under <see cref="ApplicationOptions.CaptureDirectory"/>.</summary>
    internal static string CaptureFramePath(string directory, long frame) =>
        Path.Combine(directory, $"frame-{frame:D5}.png");

    /// <summary>Runs until the window closes. Returns 0, or 1 when validation reported errors.</summary>
    public int Run()
    {
        OnLoad();
        _previousSimulationTime = Time.Total;
        // Silk clears its render-loop guard only after this callback returns. Propagating an
        // exception through the callback would make Dispose throw and hide the original error.
        ExceptionDispatchInfo? renderFailure = null;
        Window.Render += delta =>
        {
            try { RenderFrame(delta); }
            catch (Exception error)
            {
                if (!SurviveFrame(error)) renderFailure = ExceptionDispatchInfo.Capture(error);
            }
        };
        void RenderFrame(double deltaSeconds)
        {
            var lap = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_previousFrame != 0) Renderer.Timings.Lap("Frame (wall)", _previousFrame);
            _previousFrame = lap;
            deltaSeconds = BeginSessionFrame(deltaSeconds);
            Time.Advance(deltaSeconds);
            AdvanceQuality(deltaSeconds);
            if (AdvanceTimeOfDay) Scene.Rendering.TimeOfDay?.Advance(Time.Total - _previousSimulationTime);
            _previousSimulationTime = Time.Total;
            Renderer.SimulatedSeconds = Time.Total;
            if (_options.ScreenshotPath is { } shot && FramesRun + 1 == _options.FrameLimit)
                Renderer.RequestScreenshot(shot);
            if (_options.CaptureDirectory is { } frames)
                Renderer.RequestScreenshot(CaptureFramePath(frames, FramesRun + 1));
            _debugUi?.BeginFrame((float)deltaSeconds);
            _stage = FrameStage.Update;
            BeginCanvasFrame();
            FitCanvasToSession();
            CaptureHost.Update(GameTime.UnscaledDelta);
            OnBeforeUpdate();
            // The debug UI is drawn above the GUI, so it gets the pointer and keyboard first.
            var simulationDelta = SimulationDelta;
            // A repeatable run takes only scripted input: the real devices would change it.
            var unrepeatable = _options.Deterministic && Input is not ScriptedInput && Session.Tape is null;
            var guiDevices = _sessionGui ?? _guiDevices;
            guiDevices.PollGamepads(Gui.WantsGamepad && !unrepeatable && !Session.Blocks(SessionBlocks.GuiGamepad, GuiGamepadBlocked), GameTime.UnscaledDelta);
            guiDevices.Drain(_guiInput, pointerBlocked: unrepeatable || Session.Blocks(SessionBlocks.GuiPointer, GuiPointerBlocked),
                keyboardBlocked: unrepeatable || Session.Blocks(SessionBlocks.GuiKeyboard, GuiKeyboardBlocked), _sessionGui is null ? GuiPointerOrigin : Vector2.Zero);
            if (_sessionGui is not null) _guiDevices.Restart();
            // Menus and videos keep their pace while Time.Scale slows or pauses the game.
            if (simulationDelta is not null)
            {
                RouteWorldUi();
                Gui.Update(_guiInput, Canvas.Size, GameTime.UnscaledDelta);
                UpdateWorldUi();
            }
            _guiInput.Clear();
            if (simulationDelta is { } windDelta) Scene.Wind.Advance(windDelta);
            Scene.GroundMarks.Advance(simulationDelta ?? 0);
            OnUpdate();
            var videoStart = System.Diagnostics.Stopwatch.GetTimestamp();
            if (simulationDelta is not null)
                UpdateVideos(UseSimulationDeltaForVideos ? GameTime.UnscaledDelta : deltaSeconds);
            if (_videoServices.Any(static service => service.HasPlayers))
                Renderer.Timings.Lap("Video update (CPU)", videoStart);
            // A paused game leaves on the canvas what its last frame drew.
            if (SimulationDelta is not null)
            {
                if (Gui.OnlyDialogs) Canvas.Discard();
                Gui.Draw(Canvas);
            }
            OnDrawOverlay();
            var camera = RenderCamera;
            DrawWorldUi(camera);
            Audio.SetListener(camera.Position, camera.Forward, camera.Up);
            _waterScenes.Clear();
            _waterScenes.Add(Scene);
            _waterScenes.AddRange(AdditiveScenes);
            UpdateUnderwater(_waterScenes, camera.Position);
            // Music fades keep their pace while Time.Scale slows or pauses the game.
            if (simulationDelta is not null)
            {
                Audio.Update(_waterScenes, GameTime.UnscaledDelta);
                if (Audio.IsOffline) Audio.Render(GameTime.UnscaledDelta);
            }
            Renderer.ApplySceneWater(_waterScenes, SimulationDelta);
            Renderer.ApplySceneGrass(Scene);
            var fluidDelta = SimulationDelta ?? 0;
            Scene.FluidsHoldFrameRate = !_options.Deterministic && Session.Tape is null;
            Scene.UpdateFluids(fluidDelta, Scene.Landscape is { Collision: true } ? Renderer.Terrain?.Heightfield : null);
            var fluidMilliseconds = Scene.FluidFrameMilliseconds;
            foreach (var scene in AdditiveScenes)
            {
                scene.FluidsHoldFrameRate = !_options.Deterministic && Session.Tape is null;
                scene.UpdateFluids(fluidDelta);
                fluidMilliseconds += scene.FluidFrameMilliseconds;
            }
            Renderer.ApplySceneFluids(_waterScenes);
            if (fluidDelta > 0 && Scene.HasFluids) Renderer.Timings.Add("CPU", "Fluid simulation (CPU)", fluidMilliseconds);
            if (SimulationDelta is { } sceneDelta)
            {
                Scene.UpdateEmitters(sceneDelta);
                Scene.Decals.Update(sceneDelta);
                Scene.UpdateFlames((float)SimulationSeconds);
                Scene.Weather?.Advance(sceneDelta, camera.Position);
                _weatherThunder.Update(Scene.Weather, camera.Position, SimulationSeconds);
                foreach (var scene in AdditiveScenes)
                {
                    scene.UpdateEmitters(sceneDelta);
                    scene.Decals.Update(sceneDelta);
                    scene.UpdateFlames((float)SimulationSeconds);
                }
            }
            var electricStart = System.Diagnostics.Stopwatch.GetTimestamp();
            _renderElectricArcs.Clear();
            var electricDelta = SimulationDelta ?? 0;
            Scene.CollectElectricArcs(_renderElectricArcs, electricDelta);
            foreach (var scene in AdditiveScenes) scene.CollectElectricArcs(_renderElectricArcs, electricDelta);
            if (_renderElectricArcs.Count > 0) Renderer.Timings.Lap("Electric arc geometry (CPU)", electricStart);
#if !VULTURED_DISTRIBUTION
            if (_debugUi is not null && ShowStats) DrawStats();
#endif
            _stage = FrameStage.Collect;
            _debugUi?.EndFrame();
            if (_debugUi is not null) OnDebugUiRendered();
            lap = Renderer.Timings.Lap("Update, UI", lap);
            Scene.OcclusionCulled = 0;
            if (Scene.Baking.ShowNavigation) Scene.Navigation.Mesh?.DrawDebug();
            foreach (var scene in AdditiveScenes)
            {
                scene.OcclusionCulled = 0;
                if (scene.Baking.ShowNavigation) scene.Navigation.Mesh?.DrawDebug();
            }
            if (Scene.Wind.ShowArrows) Scene.Wind.DrawArrows(camera);
            SceneAnimation.Look(_waterScenes, camera, RenderViews, (float)Renderer.PictureSize.Width / Math.Max(1, Renderer.PictureSize.Height), PlayerOptions.Graphics.Active);
            SceneLods.Choose(_waterScenes, camera, RenderViews, PlayerOptions.Graphics.Active);
            if (SkipsDrawing)
            {
                _stage = FrameStage.None;
                Scene.Cameras.Restore();
                CountFrame(presented: true);
                return;
            }
            Scene.CollectRenderItems(_renderItems, AdditiveScenes);
            _renderDecals.Clear();
            Scene.CollectDecals(_renderDecals);
            foreach (var scene in AdditiveScenes) scene.CollectDecals(_renderDecals);
            Renderer.Sprites.Clear();
            Scene.CollectSprites(Renderer.Sprites);
            foreach (var scene in AdditiveScenes) scene.CollectSprites(Renderer.Sprites);
            Renderer.Tilemaps.Clear();
            Scene.CollectTilemaps(Renderer.Tilemaps);
            foreach (var scene in AdditiveScenes) scene.CollectTilemaps(Renderer.Tilemaps);
            Renderer.Lights2D.Clear();
            Scene.CollectLights2D(Renderer.Lights2D);
            foreach (var scene in AdditiveScenes) scene.CollectLights2D(Renderer.Lights2D);
            _renderProjectors.Clear();
            Scene.CollectProjectors(_renderProjectors);
            foreach (var scene in AdditiveScenes) scene.CollectProjectors(_renderProjectors);
            lap = Renderer.Timings.Lap("Collect render items", lap);
            _stage = FrameStage.Draw;
            Renderer.StreamTextures(camera, RenderViews, _renderItems, PlayerOptions.Graphics.Active);
            Renderer.PrepareMaterialMaps(_renderItems);
            Renderer.PrepareBakes(Scene, AdditiveScenes, _renderItems);
            Renderer.PrepareDynamicLayers(_renderItems);
            Renderer.PrepareHostedMeshes(_renderItems);
            if (Scene.ActiveLightmaps is not null) Renderer.Timings.Lap("Baked lightmaps (CPU)", lap);
            if (SimulationDelta is null) Scene.Weather?.Refresh(camera.Position);
            Scene.Wind.Refresh();
            Renderer.Wind = Scene.Wind;
            Renderer.GroundMarks = Scene.GroundMarks;
            Renderer.FrameDeltaSeconds = SimulationDelta ?? 0;
            RefreshPostVolumes((float)deltaSeconds);
            _lights.Clear();
            GatherLights(_lights);
            if (!Renderer.DrawFrame(camera, Scene.Lighting, _lights.Sun ?? DirectionalLight.None, Scene.Rendering,
                    CollectionsMarshal.AsSpan(_lights.Points), CollectionsMarshal.AsSpan(_lights.Spots),
                    CollectionsMarshal.AsSpan(_renderItems),
                    RenderList(static scene => scene.Emitters), RenderList(static scene => scene.Flames),
                    CollectionsMarshal.AsSpan(_lights.Rects), RenderList(static scene => scene.WorldTexts),
                    RenderViews, Scene.Weather, CollectionsMarshal.AsSpan(_renderElectricArcs),
                    RenderList(static scene => scene.Trails), Scene.MirrorBudget, CollectionsMarshal.AsSpan(_renderDecals),
                    CollectionsMarshal.AsSpan(_renderProjectors)))
            {
                _stage = FrameStage.None;
                CountFrame(presented: false);
                Thread.Sleep(16); // Nothing to present (minimized): don't spin the CPU.
                return;
            }
            _stage = FrameStage.None;
            Scene.Cameras.Restore();
            CountFrame(presented: true);
        }
        // Read the camera before OnUnload: an app may empty the scene there and reset the camera.
        var camera = "";
        try
        {
            // The parameterless Silk loop resets the native window on return. GLFW still needs that
            // handle to detach input callbacks in Dispose, including when a launcher opens an editor.
            Window.Run(() =>
            {
                _desktopWindow.Flush();
                if (!_options.Deterministic && !Session.Skipping) _pacer.Wait(_desktopWindow.Request.FrameRateCap);
                Window.DoEvents();
                if (!Window.IsClosing) Window.DoUpdate();
                if (!Window.IsClosing) Window.DoRender();
                renderFailure?.Throw();
            });
            Window.DoEvents();
        }
        finally
        {
            camera = DescribeCamera();
            OnUnload();
        }
        return FinishRun(camera) == 0 ? 0 : 1;
    }

    private ReadOnlySpan<T> RenderList<T>(Func<Scene, List<T>> select) => AdditiveScenes.Count == 0
        ? CollectionsMarshal.AsSpan(select(Scene))
        : select(Scene).Concat(AdditiveScenes.SelectMany(select)).ToArray();

#if !VULTURED_DISTRIBUTION
    private void DrawStats()
    {
        ImGui.SetNextWindowPos(new Vector2(10, 10), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new Vector2(300, 0), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Vultured"))
        {
            var fps = Time.FramesPerSecond;
            ImGui.Text(FormattableString.Invariant($"{fps:F0} fps ({(fps > 0 ? 1000f / fps : 0):F2} ms)"));
            var stats = Renderer.Stats;
            ImGui.Text($"Drawn {stats.Drawn} of {stats.Submitted} objects");
            if (Scene.Occlusion is not null || stats.OcclusionCulled > 0)
                ImGui.Text($"Baked occlusion: {stats.OcclusionCulled} culled");
            if (Scene.Lightmaps is not null || stats.LightmappedObjects > 0)
                ImGui.Text($"Lightmapped: {stats.LightmappedObjects}");
            ImGui.Text($"Shadow casters: {stats.ShadowCasters}");
            if (ImGui.CollapsingHeader("Textures")) foreach (var line in Device.Streaming.Describe()) ImGui.Text(line);
            if (Renderer.Terrain is not null && ImGui.CollapsingHeader("Terrain grass"))
            {
                var (near, mid, far) = Renderer.GrassLodCounts;
                ImGui.Text($"Grass instances: {Renderer.TerrainStats.GrassBlades:N0}");
                ImGui.Text($"Near {near:N0} | Mid {mid:N0} | Cards {far:N0}");
                ImGui.Text($"Tiles occluded by Hi-Z: {Renderer.GrassOccludedTiles:N0}");
            }
            var particleCounts = stats.ParticlesPerEmitter;
            ImGui.Text(particleCounts.IsEmpty ? $"Particles: {stats.LiveParticles}"
                : $"Particles: {stats.LiveParticles} ({string.Join(", ", particleCounts.ToArray())})");
            if (stats.Sprites + stats.TileChunks > 0) ImGui.Text($"Sprites: {stats.Sprites:N0} and {stats.TileChunks:N0} tilemap chunks in {stats.SpriteDraws} draws");
            if (stats.Lights2D > 0) ImGui.Text($"2D lights: {stats.Lights2D} with {stats.ShadowEdges2D:N0} shadow edges");
            if (Scene.Trails.Count > 0 && ImGui.CollapsingHeader("Trails"))
                ImGui.Text($"{Scene.Trails.Count} emitters, {stats.TrailVertices} vertices, {stats.TrailDraws} draws");
            if (stats.VisibleProjectors > 0 && ImGui.CollapsingHeader("Projectors"))
            {
                ImGui.Text($"{stats.VisibleProjectors} visible, {stats.ProjectorShadowMaps} shadow maps");
                foreach (var series in Renderer.Timings.All)
                    if (series.Name is "Projectors (CPU)" or "Projector shadows" or "Opaque with projectors" or "Opaque with decals and projectors")
                        ImGui.Text(FormattableString.Invariant($"{series.Name}: {series.Recent:F3} ms"));
            }
            if (stats.VisibleDecals > 0 && ImGui.CollapsingHeader("Decals"))
            {
                ImGui.Text($"{stats.VisibleDecals} visible");
                foreach (var series in Renderer.Timings.All)
                    if (series.Name is "Decals (CPU)" or "Opaque with decals" or "Opaque with decals and projectors")
                        ImGui.Text(FormattableString.Invariant($"{series.Name}: {series.Recent:F3} ms"));
            }
            ImGui.Text(FormattableString.Invariant($"Camera: {Scene.MainCamera.Position:F1}"));
            ImGui.Separator();
            var rendering = Scene.Rendering;
            var exposure = rendering.Exposure;
            if (ImGui.SliderFloat("Exposure", ref exposure, 0.05f, 3f)) rendering.Exposure = exposure;
            var bloom = rendering.BloomStrength;
            if (ImGui.SliderFloat("Bloom", ref bloom, 0f, 0.5f)) rendering.BloomStrength = bloom;
            var godRays = rendering.GodRayStrength;
            if (ImGui.SliderFloat("God rays", ref godRays, 0f, 2f)) rendering.GodRayStrength = godRays;
            var flare = rendering.LensFlareStrength;
            if (ImGui.SliderFloat("Lens flare", ref flare, 0f, 2f)) rendering.LensFlareStrength = flare;
            DrawPostProcessing(rendering.PostProcessing);
            DrawFog(rendering.Fog);
            if (ImGui.CollapsingHeader("Point, spot and area shadows"))
            {
                var budget = rendering.PointShadowBudget;
                if (ImGui.SliderInt("Point light budget", ref budget, 0, Renderer.MaxShadowedPointLights))
                    rendering.PointShadowBudget = budget;
                var distance = rendering.PointShadowDistance;
                if (ImGui.DragFloat("Point shadow distance (m)", ref distance, 0.5f, 0, 1000))
                    rendering.PointShadowDistance = distance;
                var spotBudget = rendering.SpotShadowBudget;
                if (ImGui.SliderInt("Spot and area light budget", ref spotBudget, 0, Renderer.MaxShadowedSpotLights))
                    rendering.SpotShadowBudget = spotBudget;
                var spotDistance = rendering.SpotShadowDistance;
                if (ImGui.DragFloat("Spot and area shadow distance (m)", ref spotDistance, 0.5f, 0, 1000))
                    rendering.SpotShadowDistance = spotDistance;
                var quality = (int)rendering.SoftShadowQuality;
                if (ImGui.Combo("Soft shadow quality", ref quality, "Low\0Medium\0High\0"))
                    rendering.SoftShadowQuality = (SoftShadowQuality)quality;
                ImGui.Text($"Point lights: {Renderer.ShadowedPointLights} | Faces drawn: {Renderer.PointShadowFacesDrawn}");
                ImGui.Text($"Spot and area lights: {Renderer.ShadowedSpotLights} | Maps drawn: {Renderer.SpotShadowMapsDrawn}");
            }
            if (Scene.Weather is not null && ImGui.CollapsingHeader("Weather"))
            {
                var weather = Scene.Weather;
                ImGui.Text($"{weather.Profile} | rain {weather.View.Rain:P0} | snow {weather.View.Snow:P0} | regions {weather.Regions.Count}");
                ImGui.Text($"Precipitation occluders: {Renderer.WeatherOccluders}");
            }
            if ((_renderElectricArcs.Count > 0 || Renderer.ElectricSegments > 0) && ImGui.CollapsingHeader("Electric arcs"))
            {
                ImGui.Text($"Arc components: {_renderElectricArcs.Count}");
                ImGui.Text($"Electric ribbon segments: {Renderer.ElectricSegments}");
                foreach (var series in Renderer.Timings.All)
                    if (series.Name is "Electric arc geometry (CPU)" or "Electric arc upload (CPU)" or "Electric arcs")
                        ImGui.Text($"{series.Name}: {series.Recent:F3} ms");
            }
            DrawScreenSpace(rendering.ScreenSpace);
            DrawRayTracing();
            if (Renderer.VisibleMirrors > 0 && ImGui.CollapsingHeader("Planar reflections"))
            {
                ImGui.Text($"{Renderer.UpdatedMirrors} updated, {Renderer.VisibleMirrors} visible");
                var budget = Scene.MirrorBudget;
                if (ImGui.DragInt("Mirrors per frame", ref budget, 1, 0, int.MaxValue))
                    Scene.MirrorBudget = Math.Max(0, budget);
            }
            if (ImGui.CollapsingHeader("Subsurface scattering"))
            {
                var radius = rendering.SubsurfaceRadius;
                if (ImGui.SliderFloat("Scattering radius", ref radius, 0f, 0.25f)) rendering.SubsurfaceRadius = radius;
                var strength = rendering.SubsurfaceStrength;
                if (ImGui.SliderFloat("Scattering strength", ref strength, 0f, 1f)) rendering.SubsurfaceStrength = strength;
            }
            DrawOutlines(rendering.Outlines);
            if (ImGui.CollapsingHeader("Material displacement"))
            {
                ImGui.Text(Renderer.TessellationAvailable ? "Hardware tessellation available" : "Tessellation uses POM fallback");
                ImGui.Text($"Visible objects: {Renderer.ParallaxObjects} parallax, {Renderer.TessellatedObjects} tessellated");
            }
            if ((Renderer.CustomMaterialCount > 0 || rendering.CustomPostProcessing.Count > 0)
                && ImGui.CollapsingHeader("Custom shaders"))
            {
                ImGui.Text($"{Renderer.CustomMaterialCount} materials, {Renderer.CustomPostPassCount} active post passes");
                for (var i = 0; i < rendering.CustomPostProcessing.Count; i++)
                {
                    if (rendering.CustomPostProcessing[i] is not { } pass) continue;
                    ImGui.PushID(i);
                    var enabled = pass.Enabled;
                    if (ImGui.Checkbox(Path.GetFileName(pass.ShaderPath), ref enabled)) pass.Enabled = enabled;
                    ImGui.SameLine();
                    ImGui.TextDisabled(pass.Stage.ToString());
                    if (pass.ShaderError is { } error) ImGui.TextWrapped(error);
                    ImGui.PopID();
                }
            }
            if (_videoServices.Any(static service => service.HasPlayers) && ImGui.CollapsingHeader("Video playback"))
                foreach (var service in _videoServices) service.DrawStats();
            if (NativeAssetFile.Reads > 0 && ImGui.CollapsingHeader("Imported assets"))
                ImGui.Text($"Reads: {NativeAssetFile.Reads}, last CPU read: {NativeAssetFile.LastReadMilliseconds:F2} ms");
            var textures = Device.TextureUploads;
            if (ImGui.CollapsingHeader("KTX2 textures"))
            {
                ImGui.Text($"Live image allocations: {textures.DirectBytes / 1048576d:F2} MiB BC, {textures.RgbaBytes / 1048576d:F2} MiB RGBA");
                ImGui.Text($"Uploads: {textures.DirectUploads} direct, {textures.FallbackUploads} decoded on CPU");
                ImGui.Text($"Last load: {textures.LastLoadMilliseconds:F2} ms, GPU upload: {textures.LastGpuMilliseconds:F3} ms");
            }
            DrawTimings();
        }
        ImGui.End();
    }

    private static void DrawPostProcessing(PostProcessSettings post)
    {
        if (!ImGui.CollapsingHeader("Post-processing")) return;
        var curve = (int)post.ToneMapping;
        if (ImGui.Combo("Tone mapping", ref curve, string.Join('\0', Enum.GetNames<ToneMapping>()) + "\0")) post.ToneMapping = (ToneMapping)curve;
        var fxaa = post.Fxaa;
        if (ImGui.Checkbox("FXAA", ref fxaa)) post.Fxaa = fxaa;
        var automatic = post.AutoExposure;
        if (ImGui.Checkbox("Automatic exposure", ref automatic)) post.AutoExposure = automatic;
        var contrast = post.Contrast;
        if (ImGui.SliderFloat("Contrast", ref contrast, 0.5f, 1.5f)) post.Contrast = contrast;
        var saturation = post.Saturation;
        if (ImGui.SliderFloat("Saturation", ref saturation, 0f, 2f)) post.Saturation = saturation;
        var temperature = post.Temperature;
        if (ImGui.SliderFloat("Temperature", ref temperature, -1f, 1f)) post.Temperature = temperature;
        var vignette = post.Vignette;
        if (ImGui.SliderFloat("Vignette", ref vignette, 0f, 1f)) post.Vignette = vignette;
        var grain = post.FilmGrain;
        if (ImGui.SliderFloat("Film grain", ref grain, 0f, 1f)) post.FilmGrain = grain;
        var dof = post.DepthOfField;
        if (ImGui.Checkbox("Depth of field", ref dof)) post.DepthOfField = dof;
        if (dof)
        {
            var autofocus = post.Autofocus;
            if (ImGui.Checkbox("Centre autofocus", ref autofocus)) post.Autofocus = autofocus;
            var focus = post.FocusDistance;
            if (ImGui.DragFloat("Focus distance (m)", ref focus, 0.05f, 0.1f, 100000f)) post.FocusDistance = focus;
            var aperture = post.Aperture;
            if (ImGui.DragFloat("Aperture (f-stop)", ref aperture, 0.05f, 0.7f, 64f)) post.Aperture = aperture;
            var focalLength = post.FocalLength;
            if (ImGui.SliderFloat("Focal length (mm)", ref focalLength, 1f, 300f)) post.FocalLength = focalLength;
        }
        var motion = post.MotionBlur;
        if (ImGui.Checkbox("Motion blur", ref motion)) post.MotionBlur = motion;
        if (motion)
        {
            var shutter = post.ShutterAngle;
            if (ImGui.SliderFloat("Shutter angle (deg)", ref shutter, 0f, 360f)) post.ShutterAngle = shutter;
            var radius = post.MotionBlurMaxRadius;
            if (ImGui.SliderFloat("Motion blur radius (px)", ref radius, 0f, PostProcessMath.MaxMotionRadius))
                post.MotionBlurMaxRadius = radius;
        }
        var backdrop = post.BackgroundBlurRadius;
        if (ImGui.SliderFloat("GUI backdrop blur (px)", ref backdrop, 0f, 96f)) post.BackgroundBlurRadius = backdrop;
    }

    private static void DrawScreenSpace(ScreenSpaceSettings settings)
    {
        if (!ImGui.CollapsingHeader("Screen-space lighting")) return;
        var ao = settings.AmbientOcclusion;
        if (ImGui.Checkbox("GTAO", ref ao)) settings.AmbientOcclusion = ao;
        var radius = settings.OcclusionRadius;
        if (ImGui.SliderFloat("AO radius", ref radius, 0.05f, 5f)) settings.OcclusionRadius = radius;
        var strength = settings.OcclusionStrength;
        if (ImGui.SliderFloat("AO strength", ref strength, 0f, 1f)) settings.OcclusionStrength = strength;
        var ssr = settings.Reflections;
        if (ImGui.Checkbox("SSR", ref ssr)) settings.Reflections = ssr;
        var distance = settings.ReflectionDistance;
        if (ImGui.SliderFloat("SSR distance", ref distance, 1f, 100f)) settings.ReflectionDistance = distance;
        var thickness = settings.ReflectionThickness;
        if (ImGui.SliderFloat("SSR thickness", ref thickness, 0.01f, 2f)) settings.ReflectionThickness = thickness;
    }

    private void DrawRayTracing()
    {
        if (!ImGui.CollapsingHeader("Ray tracing")) return;
        if (!Renderer.SupportsRayQuery) ImGui.TextDisabled("Hardware ray query unavailable");
        var settings = Scene.Rendering.RayTracing;
        var shadows = settings.Shadows;
        var reflections = settings.Reflections;
        var gi = settings.DiffuseGlobalIllumination;
        var probes = settings.DebugProbes;
        if (ImGui.Checkbox("Ray-traced shadows", ref shadows)) settings.Shadows = shadows;
        if (ImGui.Checkbox("Ray-traced reflections", ref reflections)) settings.Reflections = reflections;
        if (ImGui.Checkbox("DDGI", ref gi)) settings.DiffuseGlobalIllumination = gi;
        if (settings.Probes is { } volume)
        {
            ImGui.Text($"{volume.Count} probes ({volume.X} x {volume.Y} x {volume.Z})");
            if (ImGui.Checkbox("Show probes", ref probes)) settings.DebugProbes = probes;
        }
        else ImGui.TextDisabled("DDGI requires a probe grid");
        var sunRadius = settings.SunRadius;
        var localRadius = settings.LocalLightRadius;
        var roughness = settings.ReflectionRoughness;
        if (ImGui.SliderFloat("Sun radius (rad)", ref sunRadius, 0, 0.25f)) settings.SunRadius = sunRadius;
        if (ImGui.SliderFloat("Local light radius (m)", ref localRadius, 0, 2)) settings.LocalLightRadius = localRadius;
        if (ImGui.SliderFloat("Reflection roughness cutoff", ref roughness, 0, 1)) settings.ReflectionRoughness = roughness;
    }

    private static void DrawOutlines(OutlineSettings settings)
    {
        if (!ImGui.CollapsingHeader("Outlines")) return;
        var hull = settings.InvertedHull;
        if (ImGui.Checkbox("Inverted hull", ref hull)) settings.InvertedHull = hull;
        var screen = settings.ScreenSpace;
        if (ImGui.Checkbox("Screen-space outlines", ref screen)) settings.ScreenSpace = screen;
        var thickness = settings.Thickness;
        if (ImGui.SliderInt("Outline thickness (px)", ref thickness, 0, 12)) settings.Thickness = thickness;
        var color = settings.Color;
        if (ImGui.ColorEdit4("Outline color (linear)", ref color)) settings.Color = color;
        var depth = settings.DepthThreshold;
        if (ImGui.SliderFloat("Depth threshold", ref depth, 0.001f, 1f, "%.3f")) settings.DepthThreshold = depth;
        var normal = settings.NormalThreshold;
        if (ImGui.SliderFloat("Normal threshold", ref normal, 0.01f, 2f)) settings.NormalThreshold = normal;
    }

    private readonly FrameDebugger _frameDebugger = new();

    private void DrawTimings()
    {
        if (ImGui.CollapsingHeader("Frame debugger")) _frameDebugger.Draw(Renderer.Timings);
        else _frameDebugger.Dispose();
        if (!ImGui.CollapsingHeader("Timings (ms)")) return;
        foreach (var series in Renderer.Timings.All)
            ImGui.Text(FormattableString.Invariant($"{series.Group} {series.Name,-26}{series.Recent,7:F3}"));
    }

#endif

    public void Dispose()
    {
        _pacer.Dispose();
        _desktopWindow.Dispose();
        foreach (var service in _videoServices) service.Dispose();
        _videoServices.Clear();
        WorldUi.Close();
        CaptureHost.Dispose();
        Renderer.Dispose(); // Waits for the GPU, so the resources below are no longer in use.
        _debugUi?.Dispose();
        _worldPainter.Dispose();
        Canvas.Dispose();
        for (var i = _resources.Count - 1; i >= 0; i--) _resources[i].Dispose();
        _weatherThunder.Dispose();
        Audio.Dispose();
        Device.Dispose();
        // Silk keeps a GLFW input context registered by window handle until it is disposed. A window created later (the
        // editor after the launcher) can reuse the freed handle and would then fail with "More than one input context".
        Input.Dispose();
        Window.Dispose();
        GC.SuppressFinalize(this);
    }
}
