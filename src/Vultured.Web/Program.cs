using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;
using Vultured.Player;
using Silk.NET.Input;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("browser")]

namespace Vultured.Web;

public static partial class BrowserPlayer
{
    private static BrowserSession? _session;

    public static void Main() { }

    [JSExport]
    public static string Load(byte[] pack, string manifest)
    {
        var settings = JsonSerializer.Deserialize(manifest, PlayerJson.Default.PlayerSettings)
            ?? throw new InvalidDataException("Missing player settings.");
        _session?.Dispose();
        _session = null;
        _session = new BrowserSession(pack, settings);
        return settings.Name;
    }

    [JSExport]
    public static void Frame(double seconds, int width, int height) => _session!.Frame(seconds, width, height);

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

    [JSExport]
    public static void ResetInput() => _session?.Input.ResetPointerAndKeys();

    [JSExport]
    public static void ResetGpu() => _session?.ResetGpu();

    [JSExport]
    public static void Unload()
    {
        _session?.Dispose();
        _session = null;
    }
}

internal sealed partial class BrowserSession : IDisposable
{
    private sealed class RunningScene(Scene scene, PackedAssets project, WebAudio audio, int id) : IDisposable
    {
        internal readonly Scene Scene = scene;
        internal readonly WebGpuRenderer Renderer = new(project);
        internal readonly WebMedia Media = new(project, audio, id);
        internal readonly List<IDisposable> Owned = [];
        internal AppServices App = null!;
        internal ScriptSession? Scripts;

        public void Dispose()
        {
            Scripts?.Dispose();
            Media.Dispose();
            Renderer.Dispose();
            for (var index = Owned.Count - 1; index >= 0; index--) Owned[index].Dispose();
            Scene.Clear();
        }
    }

    private readonly AssetPack _pack;
    private readonly PackedAssets _project;
    private readonly WebAudio _audio;
    private readonly SceneLoading _loading;
    private readonly WebPhysics _physics;
    private readonly InputBindings _bindings;
    private readonly Dictionary<string, RunningScene> _running = new(StringComparer.Ordinal);
    private readonly Time _time = new();
    private int _sceneId;
    private string? _loadingName;
    internal ScriptedInput Input { get; } = new();

    internal BrowserSession(byte[] pack, PlayerSettings settings)
    {
        _pack = new AssetPack(new MemoryStream(pack, writable: false));
        _project = new PackedAssets(_pack);
        _audio = new WebAudio(_project);
        _loading = new SceneLoading(settings.Scenes, Read, Activate, Remove);
        _physics = new WebPhysics(() => _running.Values.Select(item => item.Scene), FindMesh);
        _bindings = new InputBindings(Input.Keyboards[0].IsKeyPressed);
        foreach (var (name, key) in settings.Input ?? []) _bindings.Set(name, key);
        try
        {
            Start(_loading.Load(settings.Scene));
            foreach (var name in settings.Additive ?? []) Start(_loading.Load(name, SceneLoadMode.Additive));
        }
        catch
        {
            Dispose();
            throw;
        }

        void Start(Task request)
        {
            _loading.Update();
            request.GetAwaiter().GetResult();
        }
    }

    private Scene Read(string name)
    {
        using var entry = _pack.Open(PlayerPackage.SceneEntry(name));
        return SceneDocument.ReadCooked(entry);
    }

    private MeshData? FindMesh(string key)
    {
        var scene = _running.Values.FirstOrDefault();
        return scene?.Renderer.FindMesh(key);
    }

    private void Activate(string name, Scene scene, SceneLoadMode mode)
    {
        var item = new RunningScene(scene, _project, _audio, ++_sceneId);
        try
        {
            var assets = new AssetManager();
            assets.BindImportedAssets(_project.LoadImported, _project.LoadImported);
            item.Owned.Add(assets);
            item.App = new AppServices(scene, assets, item.Owned.Add, () => item.Scripts!, _audio.PlayEffect, _project.Open)
            {
                InputBindings = _bindings, Scenes = _loading, Physics = _physics, Animator = item.Renderer.GetAnimator,
            };
            item.Scripts = ScriptSession.FromCompiled(scene, Input, item.App, BehaviourRegistry.Create);
            item.Scripts.Start();
        }
        catch
        {
            item.Dispose();
            throw;
        }
        if (mode == SceneLoadMode.Replace)
            foreach (var key in _running.Keys.ToArray()) Remove(key);
        _running.Add(name, item);
    }

    private void Remove(string name)
    {
        if (_running.Remove(name, out var item)) item.Dispose();
    }

    internal void Frame(double seconds, int width, int height)
    {
        _loading.Update();
        if (_loadingName != _loading.Loading)
        {
            _loadingName = _loading.Loading;
            LoadingStatus(_loadingName ?? "");
        }
        _time.Advance(Math.Clamp(seconds, 0, 0.1));
        var active = _running[_loading.Active!].Scene;
        foreach (var item in _running.Values)
        {
            item.App.ViewportSize = new(Math.Max(1, width), Math.Max(1, height));
            item.Scripts!.Update(_time);
            UpdateCharacters(item);
            item.Scene.Navigation.Update(item.Scene.Root, _time.Delta);
            item.App.Systems.Update(item.App.Entities, _time.Delta);
            item.App.Tweens.Update(_time);
            item.Renderer.UpdateAnimations(item.Scene, _time.Delta);
            item.Media.Update(item.Scene);
        }
        WebMedia.Listen(active.MainCamera);
        WebGpuRenderer.BeginFrame(active, _running.Values.Select(item => item.Scene), (float)width / Math.Max(1, height));
        foreach (var item in _running.Values) item.Renderer.DrawScene(item.Scene, active.MainCamera, item.Media);
        WebGpuRenderer.Submit();
        _time.CountFrame();
    }

    private void UpdateCharacters(RunningScene item)
    {
        var keyboard = Input.Keyboards[0];
        foreach (var node in WebPhysics.Nodes(item.Scene.Root))
        {
            if (node.Components?.Character is not { Keyboard: true } config ||
                item.App.GetCharacter(node) is not { } character) continue;
            var forward = item.Scene.MainCamera.Forward;
            forward.Y = 0;
            forward = forward.LengthSquared() < 1e-6f ? -System.Numerics.Vector3.UnitZ : System.Numerics.Vector3.Normalize(forward);
            var right = System.Numerics.Vector3.Cross(forward, System.Numerics.Vector3.UnitY);
            var motion = forward * (Down(Key.W) - Down(Key.S)) + right * (Down(Key.D) - Down(Key.A));
            if (motion.LengthSquared() > 0) motion = System.Numerics.Vector3.Normalize(motion) * config.MoveSpeed;
            character.Move(motion, _time.Delta, Down(Key.Space) > 0);
            if (config.FollowCamera) item.Scene.MainCamera.Position = node.WorldMatrix.Translation + config.CameraOffset;
        }
        int Down(Key key) => keyboard.IsKeyPressed(key) ? 1 : 0;
    }

    internal void ResetGpu()
    {
        foreach (var item in _running.Values) item.Renderer.ResetGpu();
    }

    public void Dispose()
    {
        foreach (var key in _running.Keys.ToArray()) Remove(key);
        _loading.Dispose();
        Input.Dispose();
        _pack.Dispose();
    }

    [JSImport("loadingStatus", "vulturedWeb")]
    private static partial void LoadingStatus(string scene);
}
