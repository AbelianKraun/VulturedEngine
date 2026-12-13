using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>
/// Segmented icon groups for overlay toolbars, such as the Scene View's: square 24 pt icon buttons placed edge to edge,
/// with a hairline between groups. A segment is clear at rest, Hover under the pointer and AccentStrong with a white
/// glyph when selected.
/// </summary>
internal static partial class EditorWidgets
{
    internal const float SegmentGap = 2;
    internal const float SegmentSeparatorWidth = 11;
    internal const float SegmentChevronWidth = 14;
    internal const float SegmentMenuWidth = RowHeight + 12;

    /// <summary>
    /// A square icon segment. <paramref name="id"/> stays the same while its icon and tooltip follow a state. With
    /// <paramref name="menu"/> it is wider and ends in a chevron, for a segment that opens a menu.
    /// </summary>
    internal static bool Segment(string id, EditorIcon icon, string tooltip, bool selected = false, bool menu = false)
    {
        var clicked = SegmentButton(id, tooltip, menu ? SegmentMenuWidth : RowHeight, selected, out var min, out var color);
        var draw = ImGui.GetWindowDrawList();
        var glyph = Glyph(icon);
        var square = new Vector2(RowHeight * Scale);
        draw.AddText(min + (square - ImGui.CalcTextSize(glyph)) * 0.5f, color, glyph);
        if (menu) DrawSegmentChevron(draw, min + new Vector2(RowHeight * Scale - 3 * Scale, 0), selected);
        return clicked;
    }

    /// <summary>The narrow chevron half of a split segment: the icon before it toggles, this opens its settings.</summary>
    internal static bool SegmentChevron(string id, string tooltip)
    {
        var clicked = SegmentButton(id, tooltip, SegmentChevronWidth, false, out var min, out _);
        DrawSegmentChevron(ImGui.GetWindowDrawList(), min, false);
        return clicked;
    }

    /// <summary>A hairline between two groups, centred in <see cref="SegmentSeparatorWidth"/> and half a row high.</summary>
    internal static void SegmentSeparator()
    {
        var min = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(SegmentSeparatorWidth, RowHeight) * Scale);
        var x = MathF.Round(min.X + SegmentSeparatorWidth * Scale / 2);
        ImGui.GetWindowDrawList().AddLine(new(x, min.Y + 6 * Scale), new(x, min.Y + (RowHeight - 6) * Scale),
            ImGui.GetColorU32(ImGuiCol.Separator), Scale);
    }

    /// <summary>Puts the next segment on the same row, <see cref="SegmentGap"/> after the last one.</summary>
    internal static void NextSegment(float gap = SegmentGap) => ImGui.SameLine(0, gap * Scale);

    private static bool SegmentButton(string id, string tooltip, float width, bool selected, out Vector2 min, out uint glyph)
    {
        min = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, RowHeight) * Scale;
        var clicked = ImGui.InvisibleButton(id, size, ImGuiButtonFlags.EnableNav);
        var hovered = ImGui.IsItemHovered();
        var fill = selected ? Color(ImGuiCol.SliderGrab)
            : ImGui.IsItemActive() ? Color(ImGuiCol.ButtonActive)
            : hovered ? Color(ImGuiCol.ButtonHovered) : Vector4.Zero;
        // GetColorU32 applies the disabled alpha, so a disabled group fades like the other buttons.
        if (fill.W > 0) ImGui.GetWindowDrawList().AddRectFilled(min, min + size, ImGui.GetColorU32(fill), 4 * Scale);
        glyph = ImGui.GetColorU32(selected ? EditorPalette.PrimaryText(fill) : Color(ImGuiCol.Text));
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled | ImGuiHoveredFlags.DelayShort)) SetTooltip(tooltip);
        return clicked;
    }

    private static void DrawSegmentChevron(ImDrawListPtr draw, Vector2 min, bool selected)
    {
        var font = ImGui.GetFont();
        var size = ImGui.GetFontSize() * 0.75f;
        var chevron = Glyph(EditorIcon.ChevronDown);
        var extent = font.CalcTextSizeA(size, float.MaxValue, 0, chevron);
        var box = new Vector2(SegmentChevronWidth, RowHeight) * Scale;
        draw.AddText(font, size, min + (box - extent) * 0.5f,
            ImGui.GetColorU32(selected ? EditorPalette.PrimaryText(Color(ImGuiCol.SliderGrab)) : EditorPalette.Muted), chevron);
    }
}
