using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal static partial class EditorWidgets
{
    internal static bool BeginCombo(string label, string preview) =>
        MenuShadow(ImGui.BeginCombo(FieldId(label), preview));

    internal static bool BeginMenu(string label, bool enabled = true) => MenuShadow(ImGui.BeginMenu(label, enabled));

    internal static bool BeginPopup(string name) => MenuShadow(ImGui.BeginPopup(name));

    internal static bool BeginPopupContextItem(string? name = null) =>
        MenuShadow(name is null ? ImGui.BeginPopupContextItem() : ImGui.BeginPopupContextItem(name));

    internal static bool BeginPopupModal(string name, ImGuiWindowFlags flags)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, ImGui.GetStyle().WindowRounding);
        var open = ImGui.BeginPopupModal(name, flags);
        ImGui.PopStyleVar();
        if (open) DrawShadow(8, 28, .55f, ImGui.GetStyle().WindowRounding);
        return open;
    }

    internal static void BeginTooltip()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, ImGui.GetStyle().PopupRounding);
        ImGui.BeginTooltip();
        ImGui.PopStyleVar();
        DrawShadow(4, 14, .47f, ImGui.GetStyle().PopupRounding);
    }

    internal static void SetTooltip(string text)
    {
        BeginTooltip();
        ImGui.TextUnformatted(text);
        ImGui.EndTooltip();
    }

    private static bool MenuShadow(bool open)
    {
        if (open) DrawShadow(4, 14, .47f, ImGui.GetStyle().PopupRounding);
        return open;
    }

    private static void DrawShadow(float offset, int blur, float opacity, float rounding)
    {
        var list = ImGui.GetWindowDrawList();
        var min = ImGui.GetWindowPos();
        var max = min + ImGui.GetWindowSize();
        var spread = blur * Scale;
        var shift = new Vector2(0, offset * Scale);
        var outerMin = min - new Vector2(spread) + shift;
        var outerMax = max + new Vector2(spread) + shift;

        // Draw only the area outside the window. Its own draw list keeps each shadow
        // above the windows behind it and below any windows drawn in front of it.
        DrawEdge(outerMin, new(outerMax.X, min.Y));
        DrawEdge(new(outerMin.X, min.Y), new(min.X, max.Y));
        DrawEdge(new(max.X, min.Y), new(outerMax.X, max.Y));
        DrawEdge(new(outerMin.X, max.Y), outerMax);

        void DrawEdge(Vector2 clipMin, Vector2 clipMax)
        {
            list.PushClipRect(clipMin, clipMax);
            const int layers = 12;
            for (var layer = layers; layer > 0; layer--)
            {
                var t = (float)layer / layers;
                var alpha = opacity * (1 - t) * 3 / layers;
                var extent = new Vector2(spread * t);
                list.AddRectFilled(min + shift - extent, max + shift + extent,
                    ImGui.ColorConvertFloat4ToU32(new Vector4(0, 0, 0, alpha)), rounding + extent.X);
            }
            list.PopClipRect();
        }
    }
}
