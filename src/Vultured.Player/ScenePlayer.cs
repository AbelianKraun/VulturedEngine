using System.Numerics;
using Vultured.Physics2D;
using Vultured.Ui;
using Silk.NET.Input;

namespace Vultured.Player;

/// <summary>Hosts project scenes for both the standalone player and the editor's Play mode.</summary>
internal sealed class ScenePlayer : IDisposable
{
    private sealed record RunningScene(Scene Scene, SceneGraphics Graphics, SceneRuntime Runtime) : IDisposable
    {
        public void Dispose()
        {
            Runtime.Dispose();
            Graphics.Dispose();
            Scene.Clear();
        }
    }

    private readonly Application _app;
    private readonly ProjectAssets _assets;
    private readonly SceneGraphics _sharedMaterials;
    private readonly ScriptAssembly _assembly;
    private readonly Action<Scene> _setActive;
    private readonly ProjectLayers? _layers;
    /// <summary>One list for every scene of the session, so a script's change outlives the scene it ran in.</summary>
    private readonly SortingLayers _sorting;
    private readonly InputBindings _input;
    private readonly InputActions _actions;
    private readonly SaveGames _saves;
    private readonly SettingsMenu _menu;
    private readonly Captures _captures;
    private readonly PhotoMode _photo;
    private readonly CameraShakes _shakes = new();
    private readonly List<Scene> _additive = [];
    private readonly Dictionary<string, RunningScene> _running = new(StringComparer.Ordinal);
    private readonly Theme _previousTheme;
    private readonly Terrain? _previousTerrain;
    private readonly Widget[] _previousWidgets;
    /// <summary>The scene whose scripts are starting; it is not running yet.</summary>
    private (string Name, Scene Scene)? _activating;
    /// <summary>The wait of the active scene for its textures.</summary>
    private (string Name, Task<bool> Sharp)? _sharpening;
    private bool _sharp;
    private bool _disposed;

    public ScenePlayer(Application app, ProjectAssets assets, string[] names, Func<string, Scene> read,
        byte[]? assembly, Action<Scene> setActive, ISaveStorage saves, ProjectLayers? layers = null, Dictionary<string, Key>? input = null, InputActionMap? actions = null,
        ProjectWindow? window = null, AudioMixerSettings? audio = null, PlayerOptionSettings? options = null, IReadOnlyList<QualityTier>? quality = null,
        LocalizationSettings? localization = null, ScriptAssembly? scripts = null)
    {
        _app = app;
        var tape = app.Session.Tape;
        if (tape is not null) saves = tape.Storage;
        // A run that must repeat takes the project's options, whatever a player chose on this computer.
        var chosen = tape?.Start.PlayerSettings ?? !app.IsDeterministic;
        _assets = assets;
        _assembly = scripts is null ? new(assembly) : new(scripts);
        _sharedMaterials = new SceneGraphics(assets, app.Device, app.Renderer);
        _setActive = setActive;
        Textures.Reset(app.IsDeterministic);
        _layers = layers;
        _sorting = (layers ?? ProjectLayers.Default).Sorting();
        _input = new(key => app.ScriptInput.Keyboards.Any(device => device.IsKeyPressed(key)));
        if (input is not null)
            foreach (var (name, key) in input) _input.Set(name, key);
        _previousTheme = app.Gui.Theme;
        _previousTerrain = app.Renderer.Terrain;
        _previousWidgets = app.Gui.Root.Children.ToArray();
        Loading = new SceneLoading(names, read, Activate, Remove) { Session = app.Session };
        _saves = new SaveGames(saves, Loading) { Now = () => app.Session.Tape?.Now ?? DateTimeOffset.UtcNow };
        _ = _saves.Settings; // Read now, so a damaged file is reported at startup and not in the middle of the game.
        app.Audio.Start(audio, () => _saves.Settings);
        _actions = new(app.ScriptInput, actions, () => _saves.Settings, InputHost.Of(app));
        Problems.SceneOf = SceneOf;
        var backend = tape is SessionReader ? new SessionWindow(app.Session, app.WindowBackend) : app.WindowBackend;
        Window = new(backend, window?.Over(backend.Request), () => _saves.Settings);
        app.PlayerOptions.Start(options, chosen ? () => _saves.Settings : null, quality);
        _actions.Options = app.PlayerOptions;
        FontFallbacks.Shared.Start(localization?.Fonts, assets.Open);
        Localization.Start(localization, assets.Open, chosen ? () => _saves.Settings : null,
            tape is not null ? tape.Start.Language : chosen ? System.Globalization.CultureInfo.CurrentUICulture.Name : null);
        _menu = new(app.Gui, app.PlayerOptions, Window, app.Audio.Mixer, _actions, () => _saves.Settings, localization: Localization);
        _captures = new(app.CaptureHost, () => _saves.Location);
        _photo = new(app.Gui, _captures, _actions);
    }

    /// <summary>The window the scripts of every scene drive.</summary>
    public GameWindow Window { get; }

    /// <summary>The language and the texts the scripts of every scene share.</summary>
    public Localization Localization { get; } = new();

    public SceneLoading Loading { get; }
    public IReadOnlyList<Scene> Additive => _additive;
    /// <summary>What the scripts of every scene reported.</summary>
    public ProblemReports Problems { get; } = new();

    /// <summary>The compiled scripts of the project.</summary>
    internal ScriptAssembly Scripts => _assembly;

    /// <summary>What the scripts of the active scene have as <see cref="Behaviour.App"/>.</summary>
    internal AppServices Services => _running[Loading.Active!].Runtime.App;

    /// <summary>The scenes that run, by name.</summary>
    public IEnumerable<string> RunningScenes => _running.Keys;

    public bool IsRunning(string name) => _running.ContainsKey(name);

    /// <summary>A running scene with what draws and simulates it, for a tool that changes it.</summary>
    public (Scene Scene, SceneGraphics Graphics, SceneRuntime Runtime) Running(string name)
    {
        var running = _running[name];
        return (running.Scene, running.Graphics, running.Runtime);
    }

    /// <summary>Gives a material asset other values in every running scene, without touching its file. False when no scene has loaded it.</summary>
    public bool TuneMaterial(string key, SurfaceSettings settings) => _sharedMaterials.TuneMaterial(key, settings);

    /// <summary>Those of every running scene, the active one first.</summary>
    internal AppServices[] AllServices => [.. _running.OrderBy(scene => scene.Key != Loading.Active).Select(scene => scene.Value.Runtime.App)];

    internal string CaptureState() => _saves.CaptureEverything();

    /// <summary>Starts the scenes of a session, with the state it has.</summary>
    public void Start(SessionStart start)
    {
        Start(start.Scene, start.Additive);
        if (start.State is not { } state) return;
        _actions.GoOn();
        var restored = _saves.RestoreEverything(state);
        while (!restored.IsCompleted && Loading.HasPending) Loading.Update();
        restored.GetAwaiter().GetResult();
    }

    /// <summary>The running scene that holds <paramref name="node"/>, or null.</summary>
    public string? SceneOf(Node node)
    {
        while (node.Parent is { } parent) node = parent;
        return _activating is { } starting && starting.Scene.Root == node ? starting.Name
            : _running.FirstOrDefault(entry => entry.Value.Scene.Root == node).Key;
    }

    /// <summary>The Animators of the running scenes, with those of spawned objects.</summary>
    public IEnumerable<KeyValuePair<Node, Animator>> Animators => _running.Values.SelectMany(scene => scene.Runtime.App.Animators);

    /// <summary>The Animator running for the node with this id, or null.</summary>
    public Animator? FindAnimator(Guid node) => Animators.FirstOrDefault(entry => entry.Key.Id == node).Value;

    /// <summary>The state machines and behaviour trees of the running scenes, with those of spawned objects.</summary>
    public IEnumerable<Logic.LogicRunner> Graphs => _running.Values.SelectMany(scene => scene.Runtime.App.RunningGraphs);

    /// <summary>The conversation going on in one of the running scenes, or null.</summary>
    public Conversation? Conversation => _running.Values.Select(scene => scene.Runtime.App.Dialogue.Current).FirstOrDefault(talk => talk is not null);

    /// <summary>Appends the 2D colliders and joints of the running scenes.</summary>
    public void DrawPhysics2D(List<DebugLine2D> lines)
    {
        foreach (var scene in _running.Values)
            if (scene.Runtime.App.Scene2D.Started is { } world) PhysicsDebugDraw2D.AddWorld(world, lines);
    }

    /// <summary>Where the 2D bodies of the running scenes touch, with the direction they push apart.</summary>
    public IEnumerable<(Vector2 Point, Vector2 Normal)> Contacts2D()
    {
        foreach (var scene in _running.Values)
            foreach (var contact in scene.Runtime.App.Scene2D.Started?.ActiveContacts ?? [])
            {
                if (contact is not { Touching: true, Sensor: false }) continue;
                if (contact.Manifold.Count > 0) yield return (contact.Manifold.P0.Point, contact.Manifold.Normal);
                if (contact.Manifold.Count > 1) yield return (contact.Manifold.P1.Point, contact.Manifold.Normal);
            }
    }

    public void Start(string startup, IEnumerable<string>? additive = null)
    {
        var requests = new List<Task> { Loading.Load(startup) };
        foreach (var name in additive ?? []) requests.Add(Loading.Load(name, SceneLoadMode.Additive));
        foreach (var request in requests)
        {
            Loading.Update();
            request.GetAwaiter().GetResult();
        }
    }

    public void AdvanceLoading()
    {
        if (_sharpening is { } waiting && !_sharp) _sharp = _app.Session.Decide(SessionDecision.TexturesReady, waiting.Sharp.IsCompleted);
        if (!Loading.HasPending) return;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        Loading.Update();
        _app.Renderer.Timings.Lap("Scene transitions (CPU)", start);
    }

    private TextureStreaming Textures => _app.Device.Streaming.Api;

    /// <summary>Whether the active scene still waits for the textures its cameras see. It is drawn, under the loading screen, but does not run.</summary>
    public bool Sharpening => _sharpening is not null && !_sharp;

    /// <summary>Whether the game has run a frame, so every scene it starts with has loaded.</summary>
    public bool Started { get; private set; }

    public void Update(Time time)
    {
        foreach (var (texture, message) in _app.Device.Streaming.TakeProblems()) Problems.Report($"{texture}: {message}");
        if (_sharpening is { } waiting)
        {
            if (Sharpening)
            {
                SkipInput();
                return;
            }
            if (waiting.Sharp is { IsCompleted: true, Result: false }) Log.Info($"Scene '{waiting.Name}' starts before all its textures are sharp: its wait ended first.");
            _sharpening = null;
        }
        Started = true;
        if (_app.Session.Resumed) SkipInput();
        _actions.Update(time.UnscaledDelta);
        Window.Update();
        foreach (var scene in _running.Values) scene.Runtime.Simulate(time);
        foreach (var scene in _running.Values) scene.Runtime.LateUpdate(time);
        CameraUnderwater.Update([_app.Scene, .. _additive], _app.Scene.MainCamera.Position);
        _app.Scene.Weather?.RaiseEvents();
    }

    /// <summary>Tells the input actions about a frame in which the game is paused.</summary>
    public void SkipInput() => _actions.Skip();

    public void DrawLoading()
    {
        if ((Loading.Loading ?? (Sharpening ? _sharpening?.Name : null)) is not { } name) return;
        var canvas = _app.Canvas;
        canvas.DrawRect(Vector2.Zero, canvas.Size, new(0.035f, 0.045f, 0.06f, 1));
        canvas.DrawText($"Loading {name}…", new Vector2(32, 68), 28, Vector4.One);
    }

    private void Activate(string name, Scene scene, SceneLoadMode mode)
    {
        var additive = mode == SceneLoadMode.Additive;
        if (additive && scene.Landscape is not null)
            throw new InvalidOperationException("Only the active scene can supply a landscape.");

        var previousTerrain = _app.Renderer.Terrain;
        var graphics = new SceneGraphics(_assets, _app.Device, _app.Renderer, _sharedMaterials);
        SceneRuntime runtime;
        try
        {
            scene.SortingLayers = _sorting;
            _activating = (name, scene);
            graphics.Bind(scene);
            if (!additive) graphics.ApplyTerrain(scene);
            runtime = new SceneRuntime(_app, scene, assembly: null,
                graphics.RuntimeResources with { Scenes = Loading, CollisionMatrix = _layers?.Matrix(), InputBindings = _input, Input = _actions, Problems = Problems, Window = Window, Shakes = _shakes,
                    Options = _app.PlayerOptions, SettingsMenu = _menu, Localization = Localization, Captures = _captures, PhotoMode = _photo,
                    Saves = new(_saves, name, additive) },
                isolatedWidgets: true, sharedScripts: _assembly, applyLandscape: additive
                    ? _ => throw new InvalidOperationException("Only the active scene can supply a landscape.")
                    : graphics.ApplyTerrain);
        }
        catch
        {
            _app.Renderer.Terrain = previousTerrain;
            graphics.Dispose();
            scene.Clear();
            throw;
        }
        finally { _activating = null; }

        if (additive) _additive.Add(scene);
        else
        {
            _saves.Replace(() =>
            {
                foreach (var key in _running.Keys.ToArray()) Remove(key);
            });
            _setActive(scene);
            _app.Gui.Theme = scene.LightUiTheme ? Theme.Light() : Theme.Dark();
        }
        _running.Add(name, new(scene, graphics, runtime));
        if (!additive)
        {
            var waits = !Textures.Synchronous && scene.Rendering.TextureWaitSeconds > 0 && _app.Device.Streaming.Streams;
            _sharpening = _app.Session.Decide(SessionDecision.WaitsForTextures, waits) ? (name, waits ? Textures.WaitUntilSharp(scene.Rendering.TextureWaitSeconds) : Task.FromResult(true)) : null;
            _sharp = false;
        }
        Log.Info($"Scene loaded: {name} ({mode})");
    }

    private void Remove(string name)
    {
        if (!_running.Remove(name, out var item)) return;
        _additive.Remove(item.Scene);
        item.Dispose();
        Log.Info($"Scene unloaded: {name}");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // While the settings still take the answers an open dialog stands for.
        _app.Gui.ClosePopup();
        foreach (var dialog in _app.Gui.Modals.Reverse().ToArray()) _app.Gui.CloseModal(dialog);
        _app.Renderer.Terrain = _previousTerrain;
        foreach (var key in _running.Keys.ToArray()) Remove(key);
        Loading.Dispose();
        _app.Audio.Reset();
        _actions.Dispose();
        _menu.Detach();
        _captures.Close();
        _saves.Close();
        _sharedMaterials.Dispose();
        _assembly.Unload();
        _app.Gui.Root.Clear();
        foreach (var widget in _previousWidgets) _app.Gui.Root.Add(widget);
        _app.Gui.Theme = _previousTheme;
        _app.PlayerOptions.Start(null, null);
        Textures.Reset(_app.IsDeterministic);
        FontFallbacks.Shared.Start(null, null);
    }
}
