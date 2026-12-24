using ImGuiNET;

namespace Vultured;

public abstract partial class Application
{
    private static void DrawFog(VolumetricFogSettings fog)
    {
        if (!ImGui.CollapsingHeader("Volumetric fog")) return;
        ImGui.PushID("Fog");
        var enabled = fog.Enabled;
        if (ImGui.Checkbox("Enabled", ref enabled)) fog.Enabled = enabled;
        var density = fog.Density;
        if (ImGui.SliderFloat("Density", ref density, 0f, 0.25f, "%.3f")) fog.Density = density;
        var falloff = fog.HeightFalloff;
        if (ImGui.SliderFloat("Height falloff", ref falloff, 0f, 2f)) fog.HeightFalloff = falloff;
        var baseHeight = fog.BaseHeight;
        if (ImGui.DragFloat("Base height", ref baseHeight, 0.1f)) fog.BaseHeight = baseHeight;
        var albedo = fog.Albedo;
        if (ImGui.ColorEdit3("Albedo", ref albedo)) fog.Albedo = albedo;
        var anisotropy = fog.Anisotropy;
        if (ImGui.SliderFloat("Anisotropy", ref anisotropy, -0.95f, 0.95f)) fog.Anisotropy = anisotropy;
        var wind = fog.Wind;
        if (ImGui.DragFloat3("Wind", ref wind, 0.05f)) fog.Wind = wind;
        var noise = fog.NoiseStrength;
        if (ImGui.SliderFloat("Noise strength", ref noise, 0f, 1f)) fog.NoiseStrength = noise;
        var beams = (int)fog.BeamQuality;
        if (ImGui.Combo("Light beam quality", ref beams, "Off\0Low\0Medium\0High\0")) fog.BeamQuality = (FogBeamQuality)beams;
        ImGui.PopID();
    }
}
