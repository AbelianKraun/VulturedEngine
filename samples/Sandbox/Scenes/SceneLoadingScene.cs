using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class SceneLoadingScene : DemoScene
{
    private readonly Dictionary<string, Node> _layers = new(StringComparer.Ordinal);
    private SceneLoading? _loader;
    private SceneRuntime? _runtime;
    private Mesh _box = null!;
    private Dictionary<string, Material> _materials = null!;

    public override string Name => "scene-loading";
    public override string Description => "Uno script cambia scena, carica un livello additivo e lo rimuove.";

    protected override void OnLoad()
    {
        PlaceCamera(new(6, 4, 8), new(0, 0.6f, 0));
        AddGround();
        _box = Own(Mesh.Create(App.Device, MeshData.Cube(1.3f)));
        _materials = new(StringComparer.Ordinal)
        {
            ["Blue"] = Paint(new(0.06f, 0.36f, 0.8f, 1)),
            ["Amber"] = Paint(new(0.95f, 0.32f, 0.06f, 1)),
            ["Accent"] = Paint(new(0.24f, 0.72f, 0.31f, 1)),
        };
        _loader = new SceneLoading(["Blue", "Amber", "Accent"], Read, Activate, Remove);
        _runtime = new SceneRuntime(App, Scene, assets: new() { Scenes = _loader });
        _runtime.App.AddBehaviour<SceneKeys>(Scene.Root.Add(new Node("Scene controls")));
        _ = _loader.Load("Blue");
        _loader.Update();
    }

    private static Scene Read(string name)
    {
        var scene = new Scene();
        scene.Root.Name = name;
        scene.Root.Add(new Node(name + " cube")).Transform.Position = name == "Accent" ? new(2, 0.65f, 0) : new(0, 0.65f, 0);
        return scene;
    }

    private void Activate(string name, Scene incoming, SceneLoadMode mode)
    {
        if (mode == SceneLoadMode.Replace)
            foreach (var existing in _layers.Keys.ToArray()) Remove(existing);
        var cube = incoming.Root.Children.Single();
        cube.Mesh = _box;
        cube.Material = _materials[name];
        _layers.Add(name, Scene.Root.Add(incoming.Root));
    }

    private void Remove(string name)
    {
        if (_layers.Remove(name, out var node)) Scene.Root.Remove(node);
    }

    public override void Update(float deltaSeconds)
    {
        _loader!.Update();
        _runtime!.Update(Time);
    }

    protected override void OnUnload()
    {
        _runtime?.Dispose();
        _loader?.Dispose();
    }

    private sealed class SceneKeys : KeyScript
    {
        public override void Update(Time time)
        {
            if (Pressed(Key.Number1)) _ = App.Scenes.Load("Blue");
            if (Pressed(Key.Number2)) _ = App.Scenes.LoadAsync("Amber");
            if (Pressed(Key.Number3)) _ = App.Scenes.LoadAsync("Accent", SceneLoadMode.Additive);
            if (Pressed(Key.Number4)) _ = App.Scenes.Unload("Accent");
            App.Canvas.DrawRect(new(14, 14), new(620, 36), new(0.04f, 0.06f, 0.09f, 0.92f));
            App.Canvas.DrawText("1 Blue  |  2 Amber (async)  |  3 Add Accent  |  4 Unload Accent",
                new(24, 21), 19, Vector4.One);
            App.Canvas.DrawText(App.Scenes.Loading is { } name ? $"Loading {name}…" : string.Join(" + ", App.Scenes.Loaded),
                new(24, 61), 22, Vector4.One);
        }
    }
}
