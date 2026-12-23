using System.Numerics;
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
    private readonly InputBindings _input;
    private readonly InputActions _actions;
    private readonly SaveGames _saves;
    private readonly List<Scene> _additive = [];
    private readonly Dictionary<string, RunningScene> _running = new(StringComparer.Ordinal);
    private readonly Theme _previousTheme;
    private readonly Terrain? _previousTerrain;
    private readonly Widget[] _previousWidgets;
    private bool _disposed;

    public ScenePlayer(Application app, ProjectAssets assets, string[] names, Func<string, Scene> read,
        byte[]? assembly, Action<Scene> setActive, ISaveStorage saves, ProjectLayers? layers = null, Dictionary<string, Key>? input = null, InputActionMap? actions = null)
    {
        _app = app;
        _assets = assets;
        _assembly = new ScriptAssembly(assembly);
        _sharedMaterials = new SceneGraphics(assets, app.Device, app.Renderer);
        _setActive = setActive;
        _layers = layers;
        _input = new(key => app.Input.Keyboards.Any(device => device.IsKeyPressed(key)));
        if (input is not null)
            foreach (var (name, key) in input) _input.Set(name, key);
        _previousTheme = app.Gui.Theme;
        _previousTerrain = app.Renderer.Terrain;
        _previousWidgets = app.Gui.Root.Children.ToArray();
        Loading = new SceneLoading(names, read, Activate, Remove);
        _saves = new SaveGames(saves, Loading);
        _ = _saves.Settings; // Read now, so a damaged file is reported at startup and not in the middle of the game.
        _actions = new(app.ScriptInput, actions, () => _saves.Settings, InputHost.Of(app));
    }

    public SceneLoading Loading { get; }
    public IReadOnlyList<Scene> Additive => _additive;

    /// <summary>The Animator running for the node with this id, or null.</summary>
    public Animator? FindAnimator(Guid node) => _running.Values.SelectMany(scene => scene.Runtime.App.Animators)
        .FirstOrDefault(entry => entry.Key.Id == node).Value;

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
        if (!Loading.HasPending) return;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        Loading.Update();
        _app.Renderer.Timings.Lap("Scene transitions (CPU)", start);
    }

    public void Update(Time time)
    {
        _actions.Update(time.UnscaledDelta);
        foreach (var scene in _running.Values) scene.Runtime.Simulate(time);
        foreach (var scene in _running.Values) scene.Runtime.LateUpdate(time);
    }

    /// <summary>Tells the input actions about a frame in which the game is paused.</summary>
    public void SkipInput() => _actions.Skip();

    public void DrawLoading()
    {
        if (Loading.Loading is not { } name) return;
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
            graphics.Bind(scene);
            if (!additive) graphics.ApplyTerrain(scene);
            runtime = new SceneRuntime(_app, scene, assembly: null,
                graphics.RuntimeResources with { Scenes = Loading, CollisionMatrix = _layers?.Matrix(), InputBindings = _input, Input = _actions,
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
        _app.Renderer.Terrain = _previousTerrain;
        foreach (var key in _running.Keys.ToArray()) Remove(key);
        Loading.Dispose();
        _actions.Dispose();
        _saves.Close();
        _sharedMaterials.Dispose();
        _assembly.Unload();
        _app.Gui.ClosePopup();
        foreach (var dialog in _app.Gui.Modals.ToArray()) _app.Gui.CloseModal(dialog);
        _app.Gui.Root.Clear();
        foreach (var widget in _previousWidgets) _app.Gui.Root.Add(widget);
        _app.Gui.Theme = _previousTheme;
    }
}
