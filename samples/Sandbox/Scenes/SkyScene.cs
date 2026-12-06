using System.Numerics;
using Vultured;
using ImGuiNET;
using Silk.NET.Input;

internal sealed class SkyScene : TerrainScene
{
    private readonly TimeOfDay _clock = new() { Hour = 17.35, Latitude = 35, Speed = 0 };

    public override string Name => "sky";
    public override string Description => "Atmosfera fisica, alba e tramonto, stelle, luna e prospettiva aerea.";

    protected override void OnLoad()
    {
        base.OnLoad();
        Scene.Rendering.TimeOfDay = _clock;
        Scene.Lighting = Scene.Lighting with { CloudCoverage = 0.24f };
        var position = new Vector3(145, TerrainField.GetHeight(145, 105) + 22, 105);
        PlaceCamera(position, position + new Vector3(-1, -0.10f, -0.26f));
    }

    public override void KeyDown(Key key)
    {
        base.KeyDown(key);
        if (key == Key.LeftBracket) _clock.Hour -= 0.25;
        if (key == Key.RightBracket) _clock.Hour += 0.25;
        if (key == Key.N) _clock.Speed = _clock.Speed == 0 ? 2 : 0;
    }

    public override void Update(float deltaSeconds)
    {
        base.Update(deltaSeconds);
        if (App.ShowStats)
        {
            ImGui.SetNextWindowPos(new Vector2(330, 10), ImGuiCond.FirstUseEver);
            if (ImGui.Begin("Cielo"))
            {
                var hour = (float)_clock.Hour;
                if (ImGui.SliderFloat("Ora solare", ref hour, 0, 23.99f, "%.2f")) _clock.Hour = hour;
            }
            ImGui.End();
        }
        DrawHint($"[ / ]  Ora solare ({_clock.Hour:00.00})    N  Scorri il tempo    F  Lancia    C  Cammina    WASD + mouse  Esplora");
    }
}
