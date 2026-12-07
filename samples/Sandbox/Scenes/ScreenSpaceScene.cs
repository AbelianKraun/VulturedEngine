using Vultured;
using Silk.NET.Input;

internal sealed class ScreenSpaceScene : MaterialsScene
{
    public override string Name => "screen-space";
    public override string Description => "Materiali PBR su pavimento lucido con GTAO e riflessi SSR.";

    protected override void OnLoad()
    {
        base.OnLoad();
        if (Scene.Root.Children.First(n => n.Name == "Ground").MeshRenderer!.Material is { } floor)
        {
            floor.BaseColor = new(0.38f, 0.43f, 0.52f, 1);
            floor.Metallic = 0.65f;
            floor.Roughness = 0.12f;
        }
        Scene.Rendering.ScreenSpace.AmbientOcclusion = true;
        Scene.Rendering.ScreenSpace.Reflections = true;
        PlaceCamera(new(4.6f, 2.7f, 5.2f), new(0, 0.3f, 0.8f));
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.O) Scene.Rendering.ScreenSpace.AmbientOcclusion = !Scene.Rendering.ScreenSpace.AmbientOcclusion;
        if (key == Key.R) Scene.Rendering.ScreenSpace.Reflections = !Scene.Rendering.ScreenSpace.Reflections;
    }

    public override void Update(float deltaSeconds) =>
        DrawHint($"O  GTAO {(Scene.Rendering.ScreenSpace.AmbientOcclusion ? "ON" : "OFF")}    R  SSR {(Scene.Rendering.ScreenSpace.Reflections ? "ON" : "OFF")}");
}
