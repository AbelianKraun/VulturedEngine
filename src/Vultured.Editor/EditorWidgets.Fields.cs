using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal static partial class EditorWidgets
{
    private static string FieldId(string label)
    {
        if (label.StartsWith("##", StringComparison.Ordinal)) return label;
        PropertyValue(label);
        return "##" + label;
    }

    internal static bool InputText(string label, ref string value, uint capacity, ImGuiInputTextFlags flags = ImGuiInputTextFlags.None)
    {
        var changed = ImGui.InputText(FieldId(label), ref value, capacity, flags);
        OutlineActiveField();
        return changed;
    }

    internal static bool InputTextWithHint(string id, string hint, ref string value, uint capacity,
        ImGuiInputTextFlags flags = ImGuiInputTextFlags.None)
    {
        var changed = ImGui.InputTextWithHint(id, hint, ref value, capacity, flags);
        OutlineActiveField();
        return changed;
    }

    internal static bool InputTextMultiline(string label, ref string value, uint capacity, Vector2 size)
    {
        var changed = ImGui.InputTextMultiline(FieldId(label), ref value, capacity, size);
        OutlineActiveField();
        return changed;
    }

    internal static bool CheckProperty(string label, ref bool value) => Toggle(FieldId(label), ref value);

    internal static bool Toggle(string label, ref bool value)
    {
        var fill = value ? Color(ImGuiCol.SliderGrab) : Color(ImGuiCol.FrameBg);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, fill);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, value ? Vector4.Lerp(fill, Vector4.One, .08f) : Color(ImGuiCol.HeaderHovered));
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Color(ImGuiCol.HeaderActive));
        ImGui.PushStyleColor(ImGuiCol.CheckMark, Vector4.One);
        ImGui.PushStyleColor(ImGuiCol.Border, Color(ImGuiCol.ScrollbarGrab));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(3, 2) * Scale);
        var changed = ImGui.Checkbox(label, ref value);
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(5);
        return changed;
    }

    internal static bool InputInt(string label, ref int value)
    {
        var id = FieldId(label);
        ImGui.PushFont(EditorFonts.Mono);
        var changed = ImGui.InputInt(id, ref value, 0);
        ImGui.PopFont();
        OutlineActiveField();
        return changed;
    }

    internal static bool DragInt(string label, ref int value, float speed, int min = 0, int max = 0, string format = "%d",
        ImGuiSliderFlags flags = ImGuiSliderFlags.None)
    {
        var id = FieldId(label);
        ImGui.PushFont(EditorFonts.Mono);
        var changed = ImGui.DragInt(id, ref value, speed, min, max, format, flags);
        ImGui.PopFont();
        OutlineActiveField();
        return changed;
    }

    internal static bool DragFloat(string label, ref float value, float speed, float min = 0, float max = 0,
        string format = "%.3f", ImGuiSliderFlags flags = ImGuiSliderFlags.None)
    {
        var id = FieldId(label);
        ImGui.PushFont(EditorFonts.Mono);
        var changed = ImGui.DragFloat(id, ref value, speed, min, max, format, flags);
        ImGui.PopFont();
        OutlineActiveField();
        return changed;
    }

    internal static bool DragFloat2(string label, ref Vector2 value, float speed, float min = 0, float max = 0)
    {
        var id = FieldId(label);
        ImGui.PushFont(EditorFonts.Mono);
        var changed = ImGui.DragFloat2(id, ref value, speed, min, max);
        ImGui.PopFont();
        OutlineActiveField();
        return changed;
    }

    internal static bool DragFloat3(string label, ref Vector3 value, float speed, float min = 0, float max = 0)
    {
        var id = FieldId(label);
        ImGui.PushFont(EditorFonts.Mono);
        var changed = ImGui.DragFloat3(id, ref value, speed, min, max);
        ImGui.PopFont();
        OutlineActiveField();
        return changed;
    }

    internal static bool DragFloat4(string label, ref Vector4 value, float speed, float min = 0, float max = 0)
    {
        var id = FieldId(label);
        ImGui.PushFont(EditorFonts.Mono);
        var changed = ImGui.DragFloat4(id, ref value, speed, min, max);
        ImGui.PopFont();
        OutlineActiveField();
        return changed;
    }

    internal static bool SliderFloat(string label, ref float value, float min, float max) =>
        ImGui.SliderFloat(FieldId(label), ref value, min, max);

    internal static bool ColorEdit3(string label, ref Vector3 value, ImGuiColorEditFlags flags = ImGuiColorEditFlags.None) =>
        ImGui.ColorEdit3(FieldId(label), ref value, flags);

    internal static bool ColorEdit4(string label, ref Vector4 value, ImGuiColorEditFlags flags = ImGuiColorEditFlags.None) =>
        ImGui.ColorEdit4(FieldId(label), ref value, flags);
}
