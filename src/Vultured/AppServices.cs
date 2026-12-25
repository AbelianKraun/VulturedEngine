using Vultured.Animation;
using Vultured.Ecs;

namespace Vultured;

/// <summary>Vultured services shared by the C# behaviours of a running scene.</summary>
public sealed partial class AppServices
{
    private readonly Scene _scene;
    private readonly Action<IDisposable> _own;
    private readonly Func<ScriptSession> _scripts;
    private readonly Dictionary<string, AudioSource> _effects = new(StringComparer.Ordinal);

    /// <summary>
    /// The scene's terrain at runtime: sculpt its heights, read and paint its layers, cut and fill holes. <see cref="Scene.Landscape"/> creates,
    /// changes and removes it.
    /// </summary>
    public SceneTerrain Terrain => field ??= new(_scene, FindGround, ApplyLandscape) { NodeMoved = MoveBodies, StampReader = ReadStamp, NodeCleared = ClearBodies, RoadMaterial = PaveRoad };
    internal Func<string, TerrainStamp>? HeightmapReader { get; set; }
    private TerrainStamp ReadStamp(string key)
    {
        if (HeightmapReader is { } read) return read(key);
        using var file = OpenAsset(key);
        return TerrainStamp.Read(file);
    }

    /// <summary>Makes the host follow the scene's landscape at once; null where the host draws a terrain of its own.</summary>
    internal Action? ApplyLandscape { get; init; }

    public NavigationService Navigation => _scene.Navigation;
    /// <summary>The active scene's pool of temporary decals, such as impacts; <see cref="Scene.Decals"/>.</summary>
    public DecalPool Decals => _scene.Decals;
    /// <summary>The sprite <paramref name="node"/> draws, or null when it has no Sprite component. Add one with <see cref="Scene.CreateSprite"/>.</summary>
    public Sprite? GetSprite(Node node) => node.Runtime.Sprite;
    /// <summary>The tilemap on <paramref name="node"/>, to read and change its tiles, or null when it has no Tilemap component. Add one with <see cref="Scene.CreateTilemap"/>.</summary>
    public Tilemap? GetTilemap(Node node) => node.Runtime.Tilemap?.Bind(_scene);
    /// <summary>
    /// A photometric profile (<c>.ies</c>) of the project, to assign to <see cref="Light.Profile"/>. The same key gives
    /// the same profile, which needs no disposal. <see cref="LightProfile.Parse"/> and <see cref="LightProfile.Create"/>
    /// make one without a file.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is not a photometric file the engine can read.</exception>
    public LightProfile LoadLightProfile(string key) => _scene.ResolveSceneProfile?.Invoke(key)
        ?? throw new FileNotFoundException($"There is no light profile '{key}'.", key);
    /// <summary>The project's sorting layers, shared by the scenes of the running game. Changes last until the game ends.</summary>
    public SortingLayers SortingLayers => _scene.SortingLayers;
    /// <summary>The runtime textures of <paramref name="node"/>'s decal, or null when it has no Decal component.</summary>
    public Decal? GetDecal(Node node) => node.Runtime.Decal;
    public World Entities { get; } = new();
    public SystemRunner Systems { get; } = new();
    public TweenManager Tweens { get; } = new();

    /// <summary>The game clock. <c>App.Time.Scale</c> slows the game down or pauses it.</summary>
    public Time Time { get; internal init; } = new();

    /// <summary>
    /// Calls <paramref name="action"/> once, <paramref name="seconds"/> of game time from now and no earlier than the next
    /// frame, before the scripts' Update. With <paramref name="unscaled"/> it counts real time and runs while the game is
    /// paused. The timer ends with the behaviour that is running now, or with the scene when called from outside one, such
    /// as from a GUI event.
    /// </summary>
    public GameTimer After(double seconds, Action action, bool unscaled = false) => _scripts().Scheduler.Call(seconds, action, repeat: false, unscaled);

    /// <summary>
    /// Calls <paramref name="action"/> every <paramref name="seconds"/> (at least 0.001) until <see cref="GameTimer.Cancel"/>
    /// or the end of the behaviour, as <see cref="After"/> does. A frame longer than the interval makes every call it covers.
    /// </summary>
    public GameTimer Every(double seconds, Action action, bool unscaled = false) => _scripts().Scheduler.Call(seconds, action, repeat: true, unscaled);

    /// <summary>
    /// Waits <paramref name="seconds"/> of game time, or of real time with <paramref name="unscaled"/>:
    /// <c>await App.Delay(1)</c>. The method continues on the game loop, before the scripts' Update. When the behaviour stops
    /// the wait throws <see cref="OperationCanceledException"/>, which ends the method. Never block on the task with
    /// <c>Wait()</c> or <c>Result</c>: the game loop would wait for itself.
    /// </summary>
    public Task Delay(double seconds, bool unscaled = false) => _scripts().Scheduler.Wait(seconds, unscaled);

    /// <summary>Waits for the next frame, also while the game is paused. It continues and is cancelled as <see cref="Delay"/> is.</summary>
    public Task NextFrame() => _scripts().Scheduler.Wait(0, unscaled: true);

    /// <summary>Waits until <paramref name="condition"/> is true, checked once a frame from the next one. Otherwise as <see cref="Delay"/>.</summary>
    public Task Until(Func<bool> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return _scripts().Scheduler.Wait(0, unscaled: true, condition);
    }

    public AssetManager Assets { get; }
    public InputBindings InputBindings { get; internal init; } = new(_ => false);
    /// <summary>
    /// The named actions of the game, shared by its scenes: buttons, axes and vectors driven by keyboard, mouse, gamepads
    /// and touch, which the player can rebind. <see cref="Behaviour.Input"/> keeps the raw devices.
    /// </summary>
    public InputActions Input { get; internal init; } = new(null);
    /// <summary>The game's window: fullscreen, resolution, monitor, VSync, frame-rate cap and title, and <see cref="GameWindow.Quit"/>.</summary>
    public GameWindow Window { get; internal init; } = new(null);
    internal SaveGames? SaveStore { get; init; }
    /// <summary>The save slots of this game, shared by its scenes: their data, and the state of nodes with a Saveable component.</summary>
    public SaveGames Saves => SaveStore ?? throw new InvalidOperationException("This host keeps no saves.");
    /// <summary>
    /// The player's options, such as volume, quality and key bindings, apart from the save slots. They are read when the
    /// game starts and written by themselves shortly after a change and on exit.
    /// </summary>
    public SaveSection Settings => Saves.Settings;
    public View? GetView(Node node) => _scene.Views.Find(view => view.Owner == node);

    /// <summary>
    /// The light component of <paramref name="node"/> (point, spot, area or directional), or null when it has none.
    /// Move or rotate the node to move or aim the light; change colour and intensity here or in the node's settings.
    /// </summary>
    public Light? GetLight(Node node) => node.Runtime.Light;

    /// <summary>
    /// The camera of <paramref name="node"/>'s Camera component, or null when it has none. It reads and writes the node:
    /// its pose is the node's transform and its lens the component settings. <c>Scene.MainCamera</c> is the main one.
    /// </summary>
    public Camera? GetCamera(Node node) => node.Runtime.Camera;

    /// <summary>
    /// The Water component of <paramref name="node"/> at runtime, or null when it has none: level, heights and splashes.
    /// Add, change or remove the component through <see cref="Node.Components"/>.
    /// </summary>
    public WaterBody? GetWater(Node node) => node.Runtime.Water;

    /// <summary>
    /// The Force zone component of <paramref name="node"/> at runtime, or null when it has none: its settings and how much
    /// of it acts at a point. Add or remove the component through <see cref="Node.Components"/>.
    /// </summary>
    public ForceZone? GetForceZone(Node node) => node.Runtime.ForceZone;

    /// <summary>
    /// The Wind zone component of <paramref name="node"/> at runtime, or null when it has none: its settings and the air it
    /// moves at a point. Add one with <see cref="Scene.CreateWindZone"/> or through <see cref="Node.Components"/>, and read
    /// the wind of all zones and the scene together with <c>Scene.Wind.At</c>.
    /// </summary>
    public WindZone? GetWindZone(Node node) => node.Runtime.WindZone;

    /// <summary>
    /// The World canvas component of <paramref name="node"/> at runtime, or null when it has none: the GUI on it, the pointer
    /// and the lock. Add one with <see cref="Scene.CreateWorldCanvas"/> or through <see cref="Node.Components"/>.
    /// </summary>
    public WorldCanvas? GetWorldCanvas(Node node) => WorldUi.Get(node, _scene, this);

    /// <summary>Which World canvas the player points at or has locked, and rays from anything else.</summary>
    public WorldUi WorldUi { get; internal init; } = null!;

    /// <summary>
    /// The Post volume component of <paramref name="node"/> at runtime, or null when it has none: its overrides, weight and
    /// colour table. Add one with <see cref="Scene.CreatePostVolume"/> or through <see cref="Node.Components"/>.
    /// </summary>
    public PostVolume? GetPostVolume(Node node) => node.Runtime.PostVolume;

    /// <summary>
    /// The Weather region component of <paramref name="node"/> at runtime, or null when it has none: its settings, its
    /// weather now and how much it counts at a point. Add one with <see cref="Scene.CreateWeatherRegion"/> or through
    /// <see cref="Node.Components"/>, and read the weather at a point with <c>Scene.Weather.At</c>.
    /// </summary>
    public WeatherRegion? GetWeatherRegion(Node node) => node.Runtime.WeatherRegion;

    /// <summary>
    /// The exposure, grading, lens and fog values a camera at <paramref name="position"/>, or the main camera without one,
    /// draws with: the active scene's settings blended through the Post volumes of every loaded scene.
    /// </summary>
    public BlendedPost GetBlendedPost(System.Numerics.Vector3? position = null)
    {
        var scenes = _scene.LoadedWith ?? [_scene];
        var blended = new PostVolumes().Refresh(scenes).Blend(scenes[0].Rendering, position ?? scenes[0].MainCamera.Position);
        // Outside every volume the blend holds the scene's own object, which the renderer may read but a script could change.
        blended.PostProcessing = blended.PostProcessing with { };
        return blended;
    }

    /// <summary>
    /// The Reflection probe component of <paramref name="node"/> at runtime, or null when it has none: its settings, its
    /// weight at a point and new pictures. Add one with <see cref="Scene.CreateReflectionProbe"/> or through <see cref="Node.Components"/>.
    /// </summary>
    public ReflectionProbe? GetReflectionProbe(Node node) => node.Runtime.ReflectionProbe;

    /// <summary>
    /// The Reflection probes a surface at <paramref name="position"/> reflects, at most two, with how much each adds; the sky
    /// adds what is missing to 1. A probe counts from its settings on, also before its first picture.
    /// </summary>
    public IReadOnlyList<ReflectionProbeWeight> GetReflectionProbes(System.Numerics.Vector3 position) =>
        new ReflectionProbes().Refresh(_scene.LoadedWith ?? [_scene]).Blend(position);

    /// <summary>
    /// The Fluid component of <paramref name="node"/> at runtime, or null when it has none: its particles, and calls to
    /// pour, splash and drain them. Add, change or remove the component through <see cref="Node.Components"/>.
    /// </summary>
    public FluidVolume? GetFluid(Node node) => node.Runtime.Fluid;

    /// <summary>
    /// The Dynamic layers component of <paramref name="node"/> at runtime, or null when it has none or the node has no
    /// mesh: one <see cref="DynamicTexture"/> per layer to draw on, and the texel map of the mesh for 3D brushes. Add,
    /// change or remove the component through <see cref="Node.Components"/>; <see cref="Scene.DynamicLayerSurfaces"/>
    /// lists the surfaces near a point.
    /// </summary>
    public DynamicLayerSurface? GetDynamicLayers(Node node) => node.Runtime.DynamicLayers;

    /// <summary>The animators the scene advances each frame before the scripts, by the node whose model they pose.</summary>
    internal Dictionary<Node, Animator> Animators { get; init; } = [];

    /// <summary>The animator posing <paramref name="node"/>'s model: the one its Animator component created, or the last <see cref="SetAnimator"/> gave it.</summary>
    public Animator? GetAnimator(Node node) => Animators.GetValueOrDefault(node);

    /// <summary>
    /// Makes <paramref name="animator"/> pose <paramref name="node"/>'s model from the next frame, replacing its current
    /// one, or removes it when null. Build one with <see cref="AnimatorSettings.Create"/> over <see cref="ModelInstance.Bind"/>.
    /// </summary>
    public void SetAnimator(Node node, Animator? animator)
    {
        node.CountEdit();
        if (animator is null) Animators.Remove(node);
        else
        {
            animator.Library ??= _scene.AnimationLibrary;
            Animators[node] = animator;
        }
    }

    /// <summary>The visible water under <paramref name="position"/>: of those covering its XZ, the one whose surface is nearest its Y.</summary>
    public WaterBody? WaterAt(System.Numerics.Vector3 position) => WaterBody.At(_scene.Root, position);

    /// <summary>
    /// Splashes the water under <paramref name="position"/> over <paramref name="radius"/> metres; a positive
    /// <paramref name="strength"/> in m/s kicks the surface up. False when no water lies there.
    /// </summary>
    public bool SplashWater(System.Numerics.Vector3 position, float radius, float strength) =>
        WaterAt(position) is { } water && water.Splash(position, radius, strength);

    /// <summary>Plays an imported PCM WAV as a non-spatial effect on a bus of the mixer. Retriggering restarts that clip.</summary>
    public void PlaySoundEffect(string key, float gain = 1, string bus = AudioMixer.SfxBus)
    {
        if (!_effects.TryGetValue(key, out var source))
        {
            var clip = (AudioAsset)Assets.LoadImported(key);
            source = Own(new AudioSource(Audio, CreateSound(clip.Pcm)));
            _effects.Add(key, source);
        }
        source.Gain = gain;
        source.Bus = bus;
        source.Play();
    }

    /// <summary>Plays <paramref name="sound"/> once, or in a loop, at <paramref name="position"/> or without attenuation when null, on a bus of the mixer.</summary>
    public AudioSource PlaySound(SoundBuffer sound, System.Numerics.Vector3? position = null, float gain = 1, bool loop = false, string bus = AudioMixer.SfxBus)
    {
        var source = Own(new AudioSource(Audio, sound) { Gain = gain, Loop = loop, Position = position, Bus = bus });
        source.Play();
        return source;
    }

    /// <summary>A sound from PCM samples (see <see cref="ToneSynth"/>), released on exit.</summary>
    public SoundBuffer CreateSound(PcmData pcm) => Own(new SoundBuffer(Audio, pcm));

    public T AddBehaviour<T>(Node node) where T : Behaviour, new() => _scripts().Add(node, new T());

    /// <summary>Attaches a behaviour and lets <paramref name="configure"/> set its fields before Start, after the values the node saves for it.</summary>
    public T AddBehaviour<T>(Node node, Action<T> configure) where T : Behaviour, new() => _scripts().Add(node, new T(), configure);
    public T? GetBehaviour<T>(Node node) where T : Behaviour => _scripts().Find<T>(node);
    public bool RemoveBehaviour(Behaviour behaviour) => _scripts().Remove(behaviour);

    /// <summary>Dispose a runtime resource when the player exits or the editor leaves Play mode.</summary>
    public T Own<T>(T resource) where T : IDisposable
    {
        _own(resource);
        return resource;
    }
}
