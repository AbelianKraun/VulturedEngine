using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal static partial class EditorWidgets
{
    /// <summary>
    /// Whether a list row was clicked since this was last cleared. Choosing the value a field already shows is no change for
    /// the field, but on a field with several values it means that value for every node.
    /// </summary>
    internal static bool RowPicked { get; set; }

    /// <summary>Counts the fields the user has begun to drag or type in.</summary>
    private static int _begunFields;
    private static int _editedField;

    /// <summary>Call it after drawing a field.</summary>
    private static void NoteBegun()
    {
        if (ImGui.IsItemActivated()) _begunFields++;
    }

    /// <summary>
    /// Whether the change being written goes on with the drag or typing of the last one, so that both are one undo step. For an
    /// editor that writes a whole value from many fields; a field with a step of its own does not need it.
    /// </summary>
    internal static bool ContinuesEdit()
    {
        var same = ImGui.IsAnyItemActive() && _editedField == _begunFields;
        _editedField = _begunFields;
        return same;
    }

    /// <summary>
    /// Draws a dash over the parts of the last field whose value differs between the selected objects: bit n of
    /// <paramref name="mask"/> for part n of <paramref name="parts"/>. A field being edited shows its own value.
    /// </summary>
    internal static void MarkMixed(int mask = 1, int parts = 1)
    {
        if (mask == 0 || ImGui.IsItemActive() || !ImGui.IsItemVisible()) return;
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var spacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var stride = (max.X - min.X + spacing) / parts;
        var draw = ImGui.GetWindowDrawList();
        var fill = ImGui.GetColorU32(ImGui.IsItemHovered() ? ImGuiCol.FrameBgHovered : ImGuiCol.FrameBg) | 0xff000000;
        var dash = ImGui.CalcTextSize("—");
        for (var part = 0; part < parts; part++)
        {
            if ((mask & (1 << part)) == 0) continue;
            var from = new Vector2(min.X + stride * part, min.Y);
            var to = new Vector2(from.X + stride - spacing, max.Y);
            draw.AddRectFilled(from, to, fill, ImGui.GetStyle().FrameRounding);
            draw.AddText((from + to - dash) / 2, ImGui.GetColorU32(EditorPalette.Muted), "—");
        }
    }

    /// <summary>The row of a list that differs between the selected objects. Returns true when the user gives every object the active one's.</summary>
    internal static bool MixedList(string label, string active)
    {
        PropertyValue(label);
        var clicked = Action("—  Use active object's");
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) SetTooltip($"The selected objects differ. Click to give all of them the value of {active}.");
        return clicked;
    }
}
