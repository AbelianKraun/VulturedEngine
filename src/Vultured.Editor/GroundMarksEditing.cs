using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private void DrawGroundMarksInspector()
    {
        var settings = _editScene.GroundMarks.Settings;
        Check("Marks in soft ground", settings.Enabled, value => settings with { Enabled = value });
        ImGui.SetItemTooltip("Snow, mud and sand give way under feet, wheels and bodies in Play. Terrain layers and mesh colliders with a soft surface type take marks, and so does the weather's snow.");
        if (!settings.Enabled) return;
        Number("Range (m)", settings.Range, 0.2f, 8, 64, value => settings with { Range = value });
        ImGui.SetItemTooltip("Marks are drawn this far around the camera. Those beyond stay in memory.");
        Number("Texel size (m)", settings.TexelSize, 0.001f, 0.02f, 0.25f, value => settings with { TexelSize = value });
        ImGui.SetItemTooltip("Half of it takes four times the memory and time.");
        Count("Tiles kept", settings.MaxTiles, 16, 8192, value => settings with { MaxTiles = value });
        ImGui.SetItemTooltip("Of 64 by 64 texels and some 36 KB each. The ones farthest from the camera go first.");
        Check("Characters", settings.Characters, value => settings with { Characters = value });
        Check("Vehicles", settings.Vehicles, value => settings with { Vehicles = value });
        Check("Bodies", settings.Bodies, value => settings with { Bodies = value });
        Count("Bodies per frame", settings.MaxBodies, 0, 1024, value => settings with { MaxBodies = value });
        Number("Stride (m)", settings.Stride, 0.005f, 0.1f, 10, value => settings with { Stride = value });
        ImGui.SetItemTooltip("Between two footprints of a character without Foot placement.");
        Number("Foot width (m)", settings.FootWidth, 0.002f, 0.01f, 5, value => settings with { FootWidth = value });
        Number("Foot length (m)", settings.FootLength, 0.002f, 0.01f, 5, value => settings with { FootLength = value });
        Number("Fill speed", settings.FillSpeed, 0.01f, 0, 1000, value => settings with { FillSpeed = value });
        Number("Snowfall fills (m per minute)", settings.SnowfallFill, 0.001f, 0, 10, value => settings with { SnowfallFill = value });
        Check("Keep in save games", settings.Save, value => settings with { Save = value });
        ImGui.SeparatorText("Snow of the weather");
        var snow = DrawSurfaceMarks(settings.Snow);
        // Dragging one field is one step of undo.
        if (snow != settings.Snow) Try(() => MutateSettings("Change ground marks", () => Set(settings with { Snow = snow }), mergeUndo: EditorWidgets.ContinuesEdit()));

        void Set(GroundMarkSettings changed) => _editScene.GroundMarks.Settings = changed;
        void Check(string label, bool value, Func<bool, GroundMarkSettings> change)
        {
            if (EditorWidgets.CheckProperty(label, ref value)) Try(() => MutateSettings("Change ground marks", () => Set(change(value))));
        }
        void Number(string label, float value, float speed, float min, float max, Func<float, GroundMarkSettings> change) =>
            DragEdit(label, EditorWidgets.DragFloat(label, ref value, speed, min, max), () => Set(change(Math.Clamp(value, min, max))));
        void Count(string label, int value, int min, int max, Func<int, GroundMarkSettings> change) =>
            DragEdit(label, EditorWidgets.DragInt(label, ref value, 1, min, max), () => Set(change(Math.Clamp(value, min, max))));
    }

    private static SurfaceMarks DrawSurfaceMarks(SurfaceMarks marks)
    {
        var value = marks.Depth;
        if (EditorWidgets.DragFloat("Depth (m)", ref value, 0.002f, 0, SurfaceMarks.MaxDepth)) marks = marks with { Depth = value };
        ImGui.SetItemTooltip("How far the ground gives way. It is drawn this much higher than its collider.");
        value = marks.Rim;
        if (EditorWidgets.DragFloat("Rim", ref value, 0.005f, 0, 1)) marks = marks with { Rim = value };
        ImGui.SetItemTooltip("Height of the raised edge as a share of the depth.");
        value = marks.Darkening;
        if (EditorWidgets.DragFloat("Darkening", ref value, 0.005f, 0, 1)) marks = marks with { Darkening = value };
        value = marks.Fill;
        if (EditorWidgets.DragFloat("Fills in (m per minute)", ref value, 0.0005f, 0, 10)) marks = marks with { Fill = value };
        ImGui.SetItemTooltip("0 keeps marks for good.");
        return marks;
    }

    /// <summary>The softness of a surface type.</summary>
    private static SurfaceMarks? DrawSurfaceSoftness(SurfaceMarks? marks)
    {
        var on = marks is not null;
        if (EditorWidgets.CheckProperty("Takes ground marks", ref on)) marks = on ? new() : null;
        ImGui.SetItemTooltip("Soft ground, such as snow, mud or sand, where the scene has ground marks on. Off is hard, such as rock.");
        if (marks is null) return null;
        ImGui.PushID("ground marks");
        if (EditorWidgets.Action("Snow")) marks = SurfaceMarks.Snow;
        ImGui.SameLine();
        if (EditorWidgets.Action("Mud")) marks = SurfaceMarks.Mud;
        ImGui.SameLine();
        if (EditorWidgets.Action("Sand")) marks = SurfaceMarks.Sand;
        marks = DrawSurfaceMarks(marks);
        ImGui.PopID();
        return marks;
    }
}
