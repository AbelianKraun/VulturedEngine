using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal static partial class EditorWidgets
{
    /// <summary>One of <paramref name="names"/> by its index.</summary>
    internal static bool Combo(string label, ref int index, IReadOnlyList<string> names)
    {
        if (!BeginCombo(label, index >= 0 && index < names.Count ? names[index] : "")) return false;
        var before = index;
        for (var row = 0; row < names.Count; row++)
            if (SelectionRow($"{names[row]}##{row}", row == before)) index = row;
        ImGui.EndCombo();
        return index != before;
    }

    /// <summary>A combo box that ends in the same chevron as the accordions, in place of ImGui's arrow button.</summary>
    internal static bool BeginCombo(string label, string preview, AssetPreview? thumbnail = null)
    {
        var id = FieldId(label);
        var start = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.CalcItemWidth(), ImGui.GetFrameHeight());
        var draw = ImGui.GetWindowDrawList();
        var chevron = Glyph(EditorIcon.ChevronDown);
        var chevronWidth = ImGui.CalcTextSize(chevron).X;
        var padding = ImGui.GetStyle().FramePadding;
        var textWidth = size.X - 2 * padding.X - chevronWidth - 6 * Scale;
        var thumbnailSize = size.Y - 4 * Scale;
        var thumbnailSpace = thumbnailSize + 6 * Scale;
        var showThumbnail = thumbnail is { Pixels: not null } or { Lines: not null }
            && thumbnailSize > 0 && textWidth > thumbnailSpace + ImGui.GetFontSize();
        var caption = FitLabel(preview, showThumbnail ? textWidth - thumbnailSpace : textWidth);
        var open = ImGui.BeginCombo(id, showThumbnail ? "" : caption, ImGuiComboFlags.NoArrowButton);
        if (showThumbnail)
        {
            // BeginCombo can switch the current window to the popup. Draw to the field's parent list.
            thumbnail!.DrawAt(draw, start + new Vector2(padding.X, (size.Y - thumbnailSize) * 0.5f), thumbnailSize);
            draw.AddText(start + new Vector2(padding.X + thumbnailSpace, padding.Y), ImGui.GetColorU32(ImGuiCol.Text), caption);
        }
        draw.AddText(start + new Vector2(size.X - padding.X - chevronWidth, padding.Y), ImGui.GetColorU32(EditorPalette.Muted), chevron);
        return MenuShadow(open);
    }

    internal static bool BeginMenu(string label, bool enabled = true) => MenuShadow(ImGui.BeginMenu(label, enabled));

    internal static bool BeginPopup(string name) => MenuShadow(ImGui.BeginPopup(name));

    /// <summary>The settings of the segment drawn last: a popup below it, wide enough for labels beside their fields. A long one scrolls.</summary>
    internal static bool BeginSegmentPopup(string name)
    {
        var at = new Vector2(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y + 8 * Scale);
        // In every frame: ImGui moves a popup that only got its place when it appeared up over the segments.
        ImGui.SetNextWindowPos(at);
        ImGui.SetNextWindowSizeConstraints(new(340 * Scale, 0), new(float.MaxValue, MathF.Max(100 * Scale, ImGui.GetIO().DisplaySize.Y - at.Y - 8 * Scale)));
        return BeginPopup(name);
    }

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

    internal static bool BeginDialog(string name, float width)
    {
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowSize(new(MathF.Min(width * Scale, display.X - 24 * Scale), 0));
        ImGui.SetNextWindowPos(display / 2, ImGuiCond.Appearing, new(.5f));
        return BeginPopupModal(name, ImGuiWindowFlags.AlwaysAutoResize);
    }

    internal static bool CancelDialog() => Dialog("Cancel") ||
        ImGui.IsWindowFocused(ImGuiFocusedFlags.ChildWindows) && ImGui.IsKeyPressed(ImGuiKey.Escape, false);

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

    /// <summary>A tooltip of the last item, shown once the pointer rests on it. ImGui.SetItemTooltip would read a % in the text as a format.</summary>
    internal static void SetItemTooltip(string text)
    {
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.ForTooltip)) SetTooltip(text);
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
