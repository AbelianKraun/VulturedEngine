using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class SharedMaterialsScene : DemoScene
{
    private SceneRuntime? _runtime;
    public override string Name => "shared-materials";
    public override string Description => "Tre oggetti condividono un materiale che un Behaviour modifica a runtime.";

    protected override void OnLoad()
    {
        PlaceCamera(new(6, 3.2f, 9), new(0, 0.8f, 0));
        AddGround();
        var group = Scene.Root.Add(new Node("Shared material"));
        group.Add(new Node("Sphere") { Mesh = Shared.Sphere }).Transform.Position = new(-2.2f, 1, 0);
        group.Add(new Node("Cube") { Mesh = Shared.Cube }).Transform.Position = new(0, 1, 0);
        group.Add(new Node("Second sphere") { Mesh = Shared.Sphere }).Transform.Position = new(2.2f, 1, 0);
        _runtime = new SceneRuntime(App, Scene);
        _runtime.App.AddBehaviour<SharedMaterialScript>(group);
    }

    public override void Update(float deltaSeconds)
    {
        _runtime!.Update(Time);
        DrawHint("M  Cambia materiale condiviso");
    }

    protected override void OnUnload() => _runtime?.Dispose();
}

internal sealed class SharedMaterialScript : KeyScript
{
    private const string Asset = "Showroom";
    private bool _warm;

    public override void Start()
    {
        var material = App.CreateMaterial(new Vector4(0.08f, 0.43f, 0.62f, 1));
        material.Metallic = 0.25f;
        material.Roughness = 0.24f;
        App.Materials.Register(Asset, material);
        foreach (var child in Node.Children) App.Materials.Assign(child, Asset);
    }

    public override void Update(Time time)
    {
        if (!Pressed(Key.M)) return;
        _warm = !_warm;
        var shared = App.Materials.Get(Asset)!;
        shared.BaseColor = _warm ? new(0.92f, 0.32f, 0.07f, 1) : new(0.08f, 0.43f, 0.62f, 1);
        shared.Roughness = _warm ? 0.65f : 0.24f;
    }

    public override void Stop()
    {
        foreach (var child in Node.Children) App.Materials.Assign(child, null);
        App.Materials.Remove(Asset);
    }
}
