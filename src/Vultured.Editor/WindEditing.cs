using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private static readonly Vector4 WindColor = new(0.62f, 0.88f, 1, 0.85f);

    // A view of the wind while editing and in Play, not part of any scene.
    private bool _showWind;

    private void DrawWindInspector()
    {
        var velocity = _editScene.Wind.Velocity;
        DragEdit("Wind velocity", EditorWidgets.DragFloat2("Global wind XZ (m/s)", ref velocity, 0.1f), () => _editScene.Wind.Velocity = velocity);
        ImGui.SetItemTooltip("Moves clouds, grass, plants and whatever follows the wind. Weather replaces it while the scene has weather.");
        var settings = _editScene.Wind.Settings;
        var gustiness = settings.Gustiness;
        DragEdit("Wind gustiness", EditorWidgets.DragFloat("Gustiness", ref gustiness, 0.005f, 0, 1, flags: ImGuiSliderFlags.AlwaysClamp), () => Set(s => s with { Gustiness = gustiness }));
        ImGui.SetItemTooltip("How far gusts raise and lower the speed, as a share of it.");
        var frequency = settings.GustFrequency;
        DragEdit("Wind gust frequency", EditorWidgets.DragFloat("Gusts per second", ref frequency, 0.01f, 0, 10, flags: ImGuiSliderFlags.AlwaysClamp), () => Set(s => s with { GustFrequency = frequency }));
        var turbulence = settings.Turbulence;
        DragEdit("Wind turbulence", EditorWidgets.DragFloat("Turbulence", ref turbulence, 0.005f, 0, 2, flags: ImGuiSliderFlags.AlwaysClamp), () => Set(s => s with { Turbulence = turbulence }));
        ImGui.SetItemTooltip("Speed of the eddies in every direction, as a share of the wind's speed.");
        if (EditorWidgets.CheckProperty("Show wind arrows", ref _showWind)) ShowWind(_editScene);
        ImGui.TextWrapped("Add a Wind zone component to a node for a fan, a blast or a whirlwind.");

        void Set(Func<WindSettings, WindSettings> change) => _editScene.Wind.Settings = change(_editScene.Wind.Settings);
    }

    private void ShowWind(Scene scene) => scene.Wind.ShowArrows = _showWind;

    private static string WindZoneHelp(string? mode) => mode switch
    {
        nameof(WindZoneMode.Radial) => "Blows away from the centre at Strength in m/s; a negative strength sucks in.",
        nameof(WindZoneMode.Vortex) => "Circles the node's Y axis at Strength in m/s, rises by Lift and closes in by Pull.",
        _ => "Blows along Direction at Strength in m/s inside the box.",
    } + " Falloff is the share of the way to the centre over which the wind rises to full strength. Grass and plants are on the terrain's layer.";

    /// <summary>The volume of a Wind zone in the node's frame, with arrows as the air moves in it.</summary>
    private static void WindZoneOutline(WindZoneSettings zone, Matrix4x4 world, Vector4 color)
    {
        if (zone.Mode != WindZoneMode.Vortex)
        {
            ForceZoneOutline(new()
            {
                Shape = zone.Mode == WindZoneMode.Radial ? ForceZoneShape.Sphere : ForceZoneShape.Box, Size = zone.Size, Radius = zone.Radius,
                Mode = zone.Mode == WindZoneMode.Radial ? ForceZoneMode.Radial : ForceZoneMode.Wind, Direction = zone.Direction, Strength = zone.Strength,
            }, world, color);
            return;
        }
        const int sides = 48;
        var half = zone.Height * 0.5f;
        for (var i = 0; i < sides; i++)
        {
            foreach (var y in (ReadOnlySpan<float>)[-half, half]) DebugDraw.Line(At(i, 1, y), At(i + 1, 1, y), color);
            if (i % 12 == 0) DebugDraw.Line(At(i, 1, -half), At(i, 1, half), color);
        }
        // Three arrows around the axis, which a pull bends inwards.
        var turn = zone.Strength < 0 ? -1 : 1;
        for (var arrow = 0; arrow < 3; arrow++)
        {
            var start = arrow * sides / 3;
            const int steps = 10;
            for (var i = 0; i < steps; i++) DebugDraw.Line(Along(i), Along(i + 1), color);
            DebugDraw.Line(Along(steps), At(start + turn * (steps - 2), 0.75f, 0), color);
            DebugDraw.Line(Along(steps), At(start + turn * (steps - 2), 0.55f, 0), color);
            Vector3 Along(int step) => At(start + turn * step, 0.65f, 0);
        }

        // The air turns from +Z to +X, as the right hand does around +Y.
        Vector3 At(int side, float share, float y)
        {
            var (sin, cos) = MathF.SinCos(side * MathF.Tau / sides);
            return Vector3.Transform(new(sin * zone.Radius * share, y, cos * zone.Radius * share), world);
        }
    }
}
