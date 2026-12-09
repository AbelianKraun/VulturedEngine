using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal enum EditorTone { Primary, Secondary, Positive, Danger }

internal static partial class EditorWidgets
{
    private static float Scale => EditorStyle.Scale;
    private static Vector4 Color(ImGuiCol color) => ImGui.GetStyle().Colors[(int)color];
    internal static string Glyph(EditorIcon icon) => ((char)icon).ToString();
    internal static string Label(EditorIcon icon, string label) => $"{Glyph(icon)}  {label}";

    /// <summary>
    /// Every button on a row is one field high, so buttons, icon buttons, fields and text aligned with
    /// <see cref="ImGui.AlignTextToFramePadding"/> share their vertical centre.
    /// </summary>
    internal const float RowHeight = (float)EditorDensity.Compact;

    internal static bool Toolbar(EditorIcon icon, string label, EditorTone tone = EditorTone.Secondary, bool enabled = true) =>
        Button(Label(icon, label), new(0, RowHeight), tone, enabled, 5);

    /// <summary>The width <see cref="Toolbar"/> gives a button, to right-align a row of them.</summary>
    internal static float ToolbarWidth(EditorIcon icon, string label)
    {
        ImGui.PushFont(EditorFonts.Semibold);
        var width = ImGui.CalcTextSize(Label(icon, label), true).X + 16 * Scale;
        ImGui.PopFont();
        return width;
    }

    internal static bool Dialog(string label, EditorTone tone = EditorTone.Secondary, bool enabled = true) =>
        Button(label, new(104, 32), tone, enabled, 5);

    internal static bool IconButton(EditorIcon icon, string tooltip, bool enabled = true)
    {
        var clicked = Button($"{Glyph(icon)}##{tooltip}", new(RowHeight, RowHeight), EditorTone.Secondary, enabled, 4, bare: true);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled | ImGuiHoveredFlags.DelayShort))
            SetTooltip(tooltip);
        return clicked;
    }

    internal static bool Action(string label, EditorTone tone = EditorTone.Secondary, float minimumWidth = 0) =>
        Button(label, new(minimumWidth, RowHeight), tone, true, 4);

    private static bool Button(string label, Vector2 size, EditorTone tone, bool enabled, float radius, bool bare = false)
    {
        var field = Color(ImGuiCol.FrameBg);
        var fill = enabled ? tone switch
        {
            EditorTone.Primary => Color(ImGuiCol.SliderGrab),
            EditorTone.Positive => EditorPalette.PositiveFill,
            EditorTone.Danger => EditorPalette.DangerFill,
            _ => bare ? Vector4.Zero : Color(ImGuiCol.Button),
        } : field;
        var filled = enabled && tone != EditorTone.Secondary;
        var hover = filled ? Vector4.Lerp(fill, Vector4.One, .08f) : Color(ImGuiCol.ButtonHovered);
        ImGui.PushStyleColor(ImGuiCol.Button, fill);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, filled ? hover : Color(ImGuiCol.ButtonActive));
        ImGui.PushStyleColor(ImGuiCol.Border, filled || bare ? Vector4.Zero : Color(ImGuiCol.ScrollbarGrab));
        ImGui.PushStyleColor(ImGuiCol.Text, enabled ? filled ? Vector4.One : Color(ImGuiCol.Text) : EditorPalette.Muted);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, radius * Scale);
        // The vertical padding centres the label and tells ImGui where its baseline is, so text after it on the line aligns.
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,
            new Vector2(bare ? 0 : 8 * Scale, MathF.Max(0, (size.Y * Scale - ImGui.GetFontSize()) / 2)));
        ImGui.PushFont(EditorFonts.Semibold);
        ImGui.BeginDisabled(!enabled);
        var width = bare ? size.X * Scale : MathF.Max(size.X * Scale, ImGui.CalcTextSize(label, true).X + 16 * Scale);
        var clicked = ImGui.Button(label, new(width, size.Y * Scale));
        ImGui.EndDisabled();
        ImGui.PopFont();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(5);
        return clicked;
    }

    internal static bool Search(string id, string hint, ref string value, uint capacity)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(EditorPalette.Muted, Glyph(EditorIcon.Search));
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        var changed = ImGui.InputTextWithHint(id, hint, ref value, capacity);
        OutlineActiveField();
        return changed;
    }

    internal static bool TreeRow(EditorIcon icon, string label, ImGuiTreeNodeFlags flags)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, EditorStyle.Padding(EditorDensity.Dense, ImGui.GetFontSize()));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, 0));
        ImGui.PushStyleColor(ImGuiCol.Header, Color(ImGuiCol.HeaderActive));
        var expanded = TreeNode(icon, label, flags | ImGuiTreeNodeFlags.FramePadding);
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
        return expanded;
    }

    internal static bool TreeSection(EditorIcon icon, string label)
    {
        ImGui.PushFont(EditorFonts.Semibold);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, EditorStyle.Padding(EditorDensity.Compact, ImGui.GetFontSize()));
        var expanded = TreeNode(icon, label, ImGuiTreeNodeFlags.Framed | ImGuiTreeNodeFlags.SpanAvailWidth);
        ImGui.PopStyleVar();
        ImGui.PopFont();
        return expanded;
    }

    /// <summary>
    /// An ImGui tree node that folds with the accordion chevron instead of ImGui's triangle. ImGui keeps the open state,
    /// hit box, selection and indent; it draws the row with transparent text, and the chevron, icon and label go on top,
    /// centred on the row.
    /// </summary>
    private static bool TreeNode(EditorIcon icon, string label, ImGuiTreeNodeFlags flags)
    {
        var start = ImGui.GetCursorScreenPos();
        var text = ImGui.GetColorU32(ImGuiCol.Text);
        ImGui.PushStyleColor(ImGuiCol.Text, Vector4.Zero);
        var expanded = ImGui.TreeNodeEx(Label(icon, label), flags);
        ImGui.PopStyleColor();
        if (!ImGui.IsItemVisible()) return expanded;

        // ImGui puts the arrow one frame padding in from the cursor and the label one font size and two paddings in
        // (three for a framed node); the chevron and label take the same places.
        var padding = ImGui.GetStyle().FramePadding.X;
        var draw = ImGui.GetWindowDrawList();
        var y = (ImGui.GetItemRectMin().Y + ImGui.GetItemRectMax().Y - ImGui.GetFontSize()) / 2;
        if (!flags.HasFlag(ImGuiTreeNodeFlags.Leaf))
            draw.AddText(new(start.X + padding, y), ImGui.GetColorU32(EditorPalette.Muted),
                Glyph(expanded ? EditorIcon.ChevronDown : EditorIcon.ChevronRight));
        var x = start.X + ImGui.GetFontSize() + padding * (flags.HasFlag(ImGuiTreeNodeFlags.Framed) ? 3 : 2);
        draw.AddText(new(x, y), text, FitLabel(Label(icon, VisibleLabel(label)), ImGui.GetItemRectMax().X - x - padding));
        return expanded;
    }

    internal static bool SelectionRow(string label, bool selected = false,
        ImGuiSelectableFlags flags = ImGuiSelectableFlags.None, float height = (float)EditorDensity.Dense)
    {
        ImGui.PushStyleColor(ImGuiCol.Header, Color(ImGuiCol.HeaderActive));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, 0));
        var clicked = ImGui.Selectable(label, selected, flags, new Vector2(0, height * Scale));
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        return clicked;
    }

    internal static bool IconSelectionRow(EditorIcon icon, string label, bool selected = false,
        ImGuiSelectableFlags flags = ImGuiSelectableFlags.None, float height = (float)EditorDensity.Dense,
        bool thumbnail = false, AssetPreview? preview = null)
    {
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var clicked = SelectionRow("##iconRow", selected, flags, height);
        if (!ImGui.IsItemVisible()) return clicked;
        if (thumbnail)
        {
            preview?.DrawAt(start + new Vector2(4, (height - 28) / 2) * Scale, 28 * Scale);
            start.X += 32 * Scale;
            width -= 32 * Scale;
        }
        DrawIconLabel(start, width, height, icon, label);
        return clicked;
    }

    /// <summary>
    /// A grid tile <paramref name="size"/> points wide: the preview, or the icon drawn large when there is no picture, over
    /// the name on one line. Place tiles side by side with <see cref="ImGui.SameLine()"/>.
    /// </summary>
    internal static bool AssetTile(EditorIcon icon, string label, float size, bool selected = false,
        ImGuiSelectableFlags flags = ImGuiSelectableFlags.None, AssetPreview? preview = null)
    {
        var start = ImGui.GetCursorScreenPos();
        var pad = 6 * Scale;
        var line = ImGui.GetFontSize();
        var tile = new Vector2(size * Scale, size * Scale + line + pad);
        ImGui.PushStyleColor(ImGuiCol.Header, Color(ImGuiCol.HeaderActive));
        var clicked = ImGui.Selectable("##tile", selected, flags, tile);
        ImGui.PopStyleColor();
        if (!ImGui.IsItemVisible()) return clicked;
        var draw = ImGui.GetWindowDrawList();
        var picture = tile.X - 2 * pad;
        var origin = start + new Vector2(pad);
        if (preview is { Pixels: not null } or { Lines: not null }) preview.DrawAt(origin, picture);
        else
        {
            draw.AddRectFilled(origin, origin + new Vector2(picture), ImGui.GetColorU32(ImGuiCol.FrameBg), 4 * Scale);
            var glyph = Glyph(icon);
            var glyphSize = picture * .42f;
            var measured = ImGui.CalcTextSize(glyph) * (glyphSize / ImGui.GetFontSize());
            draw.AddText(ImGui.GetFont(), glyphSize, origin + (new Vector2(picture) - measured) * .5f,
                ImGui.GetColorU32(EditorPalette.Muted), glyph);
        }
        var name = FitLabel(label, tile.X - 2 * pad);
        var x = start.X + (tile.X - ImGui.CalcTextSize(name).X) * .5f;
        draw.AddText(new Vector2(x, origin.Y + picture + pad * .5f), ImGui.GetColorU32(ImGuiCol.Text), name);
        return clicked;
    }

    /// <summary>Draws an icon and a title vertically centred in a row <paramref name="height"/> high, the icon <paramref name="indent"/> from the left.</summary>
    private static void DrawIconLabel(Vector2 start, float width, float height, EditorIcon icon, string title, float indent = 8)
    {
        var draw = ImGui.GetWindowDrawList();
        var color = ImGui.GetColorU32(ImGuiCol.Text);
        var y = (height * Scale - ImGui.GetFontSize()) / 2;
        draw.AddText(start + new Vector2(indent * Scale, y), color, Glyph(icon));
        draw.AddText(start + new Vector2((indent + 20) * Scale, y), color, FitLabel(title, width - (indent + 28) * Scale));
    }

    /// <summary>A two-line project row; <paramref name="missing"/> greys the name and shows the folder line in red.</summary>
    internal static bool RecentRow(string name, string folder, string date, bool selected, bool missing = false)
    {
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var clicked = SelectionRow("##recent", selected, ImGuiSelectableFlags.AllowOverlap, height: 48);
        var list = ImGui.GetWindowDrawList();
        var muted = ImGui.GetColorU32(ImGuiCol.TextDisabled);
        var text = missing ? muted : ImGui.GetColorU32(ImGuiCol.Text);
        var dateWidth = ImGui.CalcTextSize(date).X;
        list.AddText(start + new Vector2(10, 8) * Scale, muted, Glyph(missing ? EditorIcon.TriangleAlert : EditorIcon.Folder));
        list.AddText(start + new Vector2(width - dateWidth - 10 * Scale, 8 * Scale), muted, date);
        ImGui.PushFont(EditorFonts.Semibold);
        list.AddText(start + new Vector2(32, 8) * Scale, text, FitLabel(name, width - dateWidth - 56 * Scale));
        ImGui.PopFont();
        var path = FitLabel(folder, width - 76 * Scale);
        list.AddText(start + new Vector2(32, 27) * Scale, missing ? ImGui.GetColorU32(EditorPalette.Red) : muted, path);
        if (path.Length < folder.Length && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort | ImGuiHoveredFlags.NoNavOverride))
            SetTooltip(folder);
        return clicked;
    }

    internal static bool TextProperty(string label, ref string value, uint capacity, float width = 126)
    {
        PropertyValue(label, width);
        return InputText("##" + label, ref value, capacity);
    }

    private static void OutlineActiveField()
    {
        if (ImGui.IsItemActive())
            ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(),
                ImGui.GetColorU32(ImGuiCol.NavCursor), ImGui.GetStyle().FrameRounding, ImDrawFlags.None, Scale);
    }

    /// <summary>
    /// A group heading: icon and title over a hairline, flush with the field labels. It names the fields and accordions
    /// under it and does not fold, so it has no fill or chevron of its own.
    /// </summary>
    internal static void Section(EditorIcon icon, string title, float rightPadding = 0)
    {
        // After other content the heading gets air above it, so groups read apart; at the top of a window it starts flush.
        if (ImGui.GetCursorPosY() > ImGui.GetCursorStartPos().Y) ImGui.Dummy(new Vector2(0, 4 * Scale));
        var size = new Vector2(MathF.Max(1, ImGui.GetContentRegionAvail().X - rightPadding * Scale), HeaderHeight * Scale);
        var start = ImGui.GetCursorScreenPos();
        var line = start.Y + size.Y - Scale;
        ImGui.GetWindowDrawList().AddLine(new(start.X, line), new(start.X + size.X, line), ImGui.GetColorU32(ImGuiCol.Separator), Scale);
        ImGui.PushFont(EditorFonts.Semibold);
        DrawIconLabel(start, size.X, HeaderHeight, icon, title, indent: 0);
        ImGui.PopFont();
        ImGui.Dummy(size);
    }

    private const float HeaderHeight = 26;

    /// <summary>
    /// A foldable header over the full width: chevron, icon and title, and with <paramref name="actionsTooltip"/> an
    /// "⋯" button at its right end. A click on the header flips <paramref name="open"/>; <paramref name="actions"/> is
    /// true on the frame the button is clicked, <paramref name="doubleClicked"/> on the frame the header is double-clicked
    /// (its two clicks flip <paramref name="open"/> twice, so it stays as it was). Returns whether the content under the header shows.
    /// </summary>
    internal static bool Accordion(EditorIcon icon, string title, ref bool open, string? actionsTooltip, out bool actions,
        out bool doubleClicked)
    {
        var size = new Vector2(MathF.Max(1, ImGui.GetContentRegionAvail().X), HeaderHeight * Scale);
        var start = ImGui.GetCursorScreenPos();
        ImGui.SetNextItemAllowOverlap();
        if (ImGui.InvisibleButton(title, size)) open = !open;
        var hovered = ImGui.IsItemHovered();
        doubleClicked = hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + size, ImGui.GetColorU32(hovered ? ImGuiCol.HeaderHovered : ImGuiCol.Header), 4 * Scale);
        var y = (size.Y - ImGui.GetFontSize()) / 2;
        draw.AddText(start + new Vector2(6 * Scale, y), ImGui.GetColorU32(EditorPalette.Muted),
            Glyph(open ? EditorIcon.ChevronDown : EditorIcon.ChevronRight));
        ImGui.PushFont(EditorFonts.Semibold);
        DrawIconLabel(start, size.X - (actionsTooltip is null ? 0 : RowHeight * Scale), HeaderHeight, icon, title, indent: 26);
        ImGui.PopFont();
        actions = false;
        if (actionsTooltip is not null)
        {
            var after = ImGui.GetCursorScreenPos();
            var inset = (HeaderHeight - RowHeight) / 2 * Scale;
            ImGui.SetCursorScreenPos(start + new Vector2(size.X - RowHeight * Scale - inset, inset));
            actions = IconButton(EditorIcon.Ellipsis, actionsTooltip);
            ImGui.SetCursorScreenPos(after);
        }
        return open;
    }

    /// <summary>An <see cref="Accordion"/> whose open state ImGui keeps for this window, starting open with <see cref="ImGuiTreeNodeFlags.DefaultOpen"/>.</summary>
    internal static bool SectionCard(EditorIcon icon, string title, ImGuiTreeNodeFlags flags = ImGuiTreeNodeFlags.None)
    {
        var storage = ImGui.GetStateStorage();
        var id = ImGui.GetID(title);
        var open = storage.GetBool(id, flags.HasFlag(ImGuiTreeNodeFlags.DefaultOpen));
        Accordion(icon, title, ref open, null, out _, out _);
        storage.SetBool(id, open);
        return open;
    }

    /// <summary>A muted group heading inside a menu or popup list.</summary>
    internal static void MenuHeading(string title)
    {
        ImGui.Dummy(new Vector2(0, 2 * Scale));
        ImGui.PushFont(EditorFonts.Semibold);
        ImGui.TextColored(EditorPalette.Muted, title.ToUpperInvariant());
        ImGui.PopFont();
    }

    /// <summary>What a panel or list shows when it has nothing to list: muted, wrapped, and saying what to do next.</summary>
    internal static void EmptyState(string message)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, EditorPalette.Muted);
        ImGui.TextWrapped(message);
        ImGui.PopStyleColor();
    }

    /// <summary>A red frame around the last field, for a value the validator refused; pair it with <see cref="ErrorText"/>.</summary>
    internal static void OutlineInvalid() =>
        ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(),
            ImGui.GetColorU32(EditorPalette.Red), ImGui.GetStyle().FrameRounding, ImDrawFlags.None, 1.5f * Scale);

    /// <summary>An inline validation message, wrapped to the panel, next to the control it refers to.</summary>
    internal static void ErrorText(string message)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, EditorPalette.Red);
        ImGui.TextWrapped(message);
        ImGui.PopStyleColor();
    }

    /// <summary>The part of an ImGui label that shows: everything before "##".</summary>
    private static string VisibleLabel(string label) =>
        label.IndexOf("##", StringComparison.Ordinal) is var marker && marker >= 0 ? label[..marker] : label;

    internal static void PropertyValue(string label, float labelWidth = 126)
    {
        label = VisibleLabel(label);
        ImGui.AlignTextToFramePadding();
        var start = ImGui.GetCursorPosX();
        // The label column grows with the panel, so a wide inspector shows long labels in full; the tooltip covers the rest.
        var available = ImGui.GetContentRegionAvail().X;
        if (available < 212 * Scale)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, EditorPalette.Muted);
            ImGui.TextWrapped(label);
            ImGui.PopStyleColor();
            ImGui.SetNextItemWidth(-1);
            return;
        }
        var width = MathF.Min(MathF.Max(labelWidth * Scale, available * .42f), available * .5f);
        ImGui.TextColored(EditorPalette.Muted, FitLabel(label, width - 6 * Scale));
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort) && ImGui.CalcTextSize(label).X > width - 6 * Scale)
            SetTooltip(label);
        ImGui.SameLine(start + width);
        ImGui.SetNextItemWidth(-1);
    }

    internal static string FitLabel(string label, float width)
    {
        if (ImGui.CalcTextSize(label).X <= width) return label;
        while (label.Length > 0 && ImGui.CalcTextSize(label + "…").X > width)
            label = label[..(label.Length - (char.IsLowSurrogate(label[^1]) && label.Length > 1 ? 2 : 1))];
        return label.Length == 0 ? "" : label + "…";
    }

    internal static bool BeginPanel(string name, ref bool open, ImGuiWindowFlags flags = ImGuiWindowFlags.None,
        float minimumWidth = 190)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new Vector2(minimumWidth, 110) * Scale);
        ImGui.PushFont(EditorFonts.Semibold);
        var visible = ImGui.Begin(name, ref open, flags);
        ImGui.PopFont();
        ImGui.PopStyleVar();
        if (visible && !ImGui.IsWindowDocked()) DrawShadow(8, 28, .55f, ImGui.GetStyle().WindowRounding);
        // ImGui clips a window's content at the bottom of its tab bar, so scrolled content would run flush against the
        // tabs. Clipping where the content starts keeps the top padding as a margin at any scroll position.
        var draw = ImGui.GetWindowDrawList();
        var top = ImGui.GetCursorScreenPos().Y + ImGui.GetScrollY();
        var min = draw.GetClipRectMin();
        ImGui.PushClipRect(new(min.X, MathF.Max(min.Y, top)), draw.GetClipRectMax(), false);
        return visible;
    }

    /// <summary>Ends a window opened with <see cref="BeginPanel"/>, whether or not it was visible.</summary>
    internal static void EndPanel()
    {
        ImGui.PopClipRect();
        ImGui.End();
    }

    internal static bool BeginTabBar(string id) => ImGui.BeginTabBar(id);

    internal static unsafe bool Tab(string label, ImGuiTabItemFlags flags = ImGuiTabItemFlags.None)
    {
        ImGui.PushFont(EditorFonts.Semibold);
        ImGui.PushStyleVar(ImGuiStyleVar.TabBarOverlineSize, 0);
        bool selected;
        if (flags == ImGuiTabItemFlags.None) selected = ImGui.BeginTabItem(label);
        else
        {
            // Passing no open bit keeps programmatically selected tabs non-closable.
            fixed (byte* name = System.Text.Encoding.UTF8.GetBytes(label + '\0'))
                selected = ImGuiNative.igBeginTabItem(name, null, flags) != 0;
        }
        ImGui.PopStyleVar();
        ImGui.PopFont();
        if (selected)
        {
            var left = ImGui.GetItemRectMin();
            var right = ImGui.GetItemRectMax();
            ImGui.GetWindowDrawList().AddRectFilled(new(left.X, right.Y - 2 * Scale), right,
                ImGui.GetColorU32(ImGuiCol.NavCursor));
        }
        return selected;
    }
}
