using ImGuiNET;

namespace Vultured.Editor;

internal static partial class EditorWidgets
{
    internal static bool SliderInt(string label, ref int value, int min, int max) =>
        ImGui.SliderInt(FieldId(label), ref value, min, max, "%d", ImGuiSliderFlags.AlwaysClamp);

    internal static unsafe bool SliderDouble(string label, ref double value, double min, double max)
    {
        var id = FieldId(label);
        fixed (double* data = &value)
            return ImGui.SliderScalar(id, ImGuiDataType.Double, (nint)data, (nint)(&min), (nint)(&max), "%.4g", ImGuiSliderFlags.AlwaysClamp);
    }

    /// <summary>A drag field that keeps the full precision of a double.</summary>
    internal static unsafe bool DragDouble(string label, ref double value, float speed)
    {
        var id = FieldId(label);
        ImGui.PushFont(EditorFonts.Mono);
        bool changed;
        fixed (double* data = &value) changed = ImGui.DragScalar(id, ImGuiDataType.Double, (nint)data, speed, 0, 0, "%.6g");
        ImGui.PopFont();
        OutlineActiveField();
        return changed;
    }
}
