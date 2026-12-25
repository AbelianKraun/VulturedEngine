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

    internal static void BrandMark(float side)
    {
        var size = new Vector2(side * Scale);
        var start = ImGui.GetCursorScreenPos() + new Vector2(0, size.Y * .075f);
        var draw = ImGui.GetWindowDrawList();
        var ink = ImGui.GetColorU32(ImGuiCol.NavCursor);
        var cutout = ImGui.GetColorU32(ImGuiCol.MenuBarBg);
        Vector2 Point(float x, float y) => start + new Vector2(x - 70, y - 88) * (size.X / 243);
        Span<Vector2> outline = [Point(71, 88), Point(150, 117), Point(186, 185.5f), Point(202.5f, 185.5f),
            Point(233.5f, 133.5f), Point(313, 117.5f), Point(214, 296), Point(173, 296)];
        draw.AddConcavePolyFilled(ref outline[0], outline.Length, ink);
        draw.AddCircleFilled(Point(178, 218), 17 * size.X / 243, cutout, 6);
        draw.AddCircleFilled(Point(213, 233), 12 * size.X / 243, cutout, 6);
        ImGui.Dummy(size);
    }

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

    internal static bool TextButton(string label, Vector4 color, string tooltip)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.Border, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(4 * Scale, ImGui.GetStyle().FramePadding.Y));
        var clicked = ImGui.Button(label);
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(3);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) SetTooltip(tooltip);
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
        ImGui.PushStyleColor(ImGuiCol.Text, enabled ? filled ? EditorPalette.PrimaryText(fill) : Color(ImGuiCol.Text) : EditorPalette.Muted);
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

    internal static bool Search(string id, string hint, ref string value, uint capacity, float width = -1) =>
        Search(id, hint, ref value, capacity, out _, width);

    internal static bool Search(string id, string hint, ref string value, uint capacity, out bool submitted, float width = -1)
    {
        var start = ImGui.GetCursorScreenPos();
        var inset = ImGui.GetFrameHeight();
        ImGui.SetNextItemWidth(width);
        var room = ImGui.CalcItemWidth() >= 3 * inset;
        var canClear = room && value.Length > 0;
        if (canClear) ImGui.SetNextItemAllowOverlap();
        if (room) ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(inset, ImGui.GetStyle().FramePadding.Y));
        var flags = ImGuiInputTextFlags.EscapeClearsAll;
        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left)) flags |= ImGuiInputTextFlags.AutoSelectAll;
        var changed = InputTextWithHint(id, hint, ref value, capacity, flags);
        submitted = ImGui.IsItemDeactivated() &&
            (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false));
        if (!room) return changed;
        ImGui.PopStyleVar();
        var glyph = Glyph(EditorIcon.Search);
        ImGui.GetWindowDrawList().AddText(start + (new Vector2(inset) - ImGui.CalcTextSize(glyph)) * .5f,
            ImGui.GetColorU32(EditorPalette.Muted), glyph);
        if (canClear)
        {
            var topRight = new Vector2(ImGui.GetItemRectMax().X, start.Y);
            ImGui.SameLine(0, 0);
            ImGui.SetCursorScreenPos(topRight + new Vector2(-inset, 0) + new Vector2((inset - RowHeight * Scale) / 2));
            ImGui.PushID(id);
            if (IconButton(EditorIcon.X, "Clear search"))
            {
                value = "";
                changed = true;
            }
            ImGui.PopID();
        }
        return changed;
    }

    internal static bool TreeRow(EditorIcon icon, string label, ImGuiTreeNodeFlags flags, float trailingWidth = 0)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(4 * Scale, EditorStyle.Padding(EditorDensity.Dense, ImGui.GetFontSize()).Y));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, 0));
        ImGui.PushStyleColor(ImGuiCol.Header, Color(ImGuiCol.HeaderActive));
        var expanded = TreeNode(icon, label, flags | ImGuiTreeNodeFlags.FramePadding, trailingWidth * Scale);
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
    private static bool TreeNode(EditorIcon icon, string label, ImGuiTreeNodeFlags flags, float trailingWidth = 0)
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
        var title = VisibleLabel(label);
        var selected = flags.HasFlag(ImGuiTreeNodeFlags.Selected);
        var tint = selected ? ImGui.GetColorU32(ImGuiCol.NavCursor) : ImGui.GetColorU32(IconTint(icon));
        if (selected) SelectionMark();
        draw.AddText(new(x, y), tint, Glyph(icon));
        x += 20 * Scale;
        var end = ImGui.GetItemRectMax().X - trailingWidth;
        var visible = FitLabel(title, end - x - padding);
        draw.AddText(new(x, y), text, visible);
        if (visible != title && ImGui.GetMousePos().X < end && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) SetTooltip(title);
        return expanded;
    }

    internal static bool DrawVisibilityAndCheckHover(bool visible)
    {
        var hovered = ImGui.IsItemHovered();
        if (!ImGui.IsItemVisible() || (visible && !hovered)) return false;
        var max = ImGui.GetItemRectMax();
        var left = max.X - RowHeight * Scale;
        var over = hovered && ImGui.GetMousePos().X >= left;
        var glyph = Glyph(visible ? EditorIcon.Eye : EditorIcon.EyeOff);
        var centre = new Vector2((left + max.X) / 2, (max.Y + ImGui.GetItemRectMin().Y) / 2);
        var color = over ? ImGui.GetColorU32(ImGuiCol.NavCursor) : ImGui.GetColorU32(EditorPalette.Muted);
        ImGui.GetWindowDrawList().AddText(centre - ImGui.CalcTextSize(glyph) / 2, color, glyph);
        if (over && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) SetTooltip(visible ? "Hide object" : "Show object");
        return over;
    }

    private static Vector4 IconTint(EditorIcon icon) => icon switch
    {
        EditorIcon.Folder or EditorIcon.FolderOpen => EditorPalette.Color(0xe4b877),
        EditorIcon.Lightbulb or EditorIcon.Spotlight or EditorIcon.Sun or EditorIcon.RectangleHorizontal => EditorPalette.Warning,
        EditorIcon.Camera or EditorIcon.Image or EditorIcon.Palette => EditorPalette.Color(0xb69bf6),
        EditorIcon.FileCode or EditorIcon.Volume2 => EditorPalette.Green,
        EditorIcon.Box or EditorIcon.Package or EditorIcon.Layers => EditorPalette.Color(0x88b6eb),
        _ => EditorPalette.Muted,
    };

    private static void SelectionMark()
    {
        var min = ImGui.GetItemRectMin();
        ImGui.GetWindowDrawList().AddRectFilled(min, new(min.X + 2 * Scale, ImGui.GetItemRectMax().Y),
            ImGui.GetColorU32(ImGuiCol.NavCursor));
    }

    /// <summary>Draws the rows of a list that are on screen, and <paramref name="held"/> wherever it is. All rows are as high as the first.</summary>
    internal static unsafe void VisibleRows(int count, int held, Action<int> draw)
    {
        var clipper = new ImGuiListClipperPtr(ImGuiNative.ImGuiListClipper_ImGuiListClipper());
        clipper.Begin(count);
        if (held >= 0 && held < count) clipper.IncludeItemByIndex(held);
        while (clipper.Step())
            for (var row = clipper.DisplayStart; row < clipper.DisplayEnd; row++) draw(row);
        clipper.End();
        clipper.Destroy();
    }

    internal static bool SelectionRow(string label, bool selected = false,
        ImGuiSelectableFlags flags = ImGuiSelectableFlags.None, float height = (float)EditorDensity.Dense)
    {
        ImGui.PushStyleColor(ImGuiCol.Header, Color(ImGuiCol.HeaderActive));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, 0));
        ImGui.PushStyleVar(ImGuiStyleVar.SelectableTextAlign, new Vector2(0, .5f));
        var clicked = ImGui.Selectable(label, selected, flags, new Vector2(0, height * Scale));
        if (selected && ImGui.IsItemVisible()) SelectionMark();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor();
        RowPicked |= clicked;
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

    internal static bool CommandRow(string label, string shortcut, bool selected, bool enabled = true)
    {
        ImGui.BeginDisabled(!enabled);
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var clicked = SelectionRow("##" + label, selected, height: 30);
        ImGui.EndDisabled();
        if (!ImGui.IsItemVisible()) return clicked;
        var draw = ImGui.GetWindowDrawList();
        var keySize = ImGui.CalcTextSize(shortcut);
        var key = start + new Vector2(width - keySize.X - 12 * Scale, (30 * Scale - keySize.Y) / 2);
        var inset = new Vector2(5, 2) * Scale;
        draw.AddRectFilled(key - inset, key + keySize + inset, ImGui.GetColorU32(ImGuiCol.FrameBg), 4 * Scale);
        draw.AddText(key, ImGui.GetColorU32(selected ? ImGuiCol.NavCursor : ImGuiCol.TextDisabled), shortcut);
        draw.AddText(new(start.X + 10 * Scale, key.Y), ImGui.GetColorU32(enabled ? ImGuiCol.Text : ImGuiCol.TextDisabled),
            FitLabel(label, key.X - start.X - 24 * Scale));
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
            var glyphSize = MathF.Min(56 * Scale, picture * .52f);
            var measured = EditorFonts.LargeIcon.CalcTextSizeA(glyphSize, float.MaxValue, 0, glyph);
            draw.AddText(EditorFonts.LargeIcon, glyphSize, origin + (new Vector2(picture) - measured) * .5f,
                ImGui.GetColorU32(IconTint(icon)), glyph);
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

    internal const float RecentRowHeight = 64;
    private static readonly uint[] ProjectColors = [0x93c6f5, 0x9bd6bb, 0xe9b986, 0xc3acf5, 0xe1e77d];

    internal static bool RecentRow(string name, string folder, string date, bool missing, out bool forget)
    {
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var clicked = SelectionRow("##recent", false, ImGuiSelectableFlags.AllowOverlap, height: RecentRowHeight);
        forget = false;
        if (!ImGui.IsItemVisible()) return false;
        var open = clicked || ImGui.IsItemFocused() && ImGui.IsKeyPressed(ImGuiKey.Enter, false);
        var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) &&
            ImGui.IsMouseHoveringRect(start, start + new Vector2(width, RecentRowHeight * Scale));
        var draw = ImGui.GetWindowDrawList();
        var muted = ImGui.GetColorU32(EditorPalette.Muted);
        var text = missing ? muted : ImGui.GetColorU32(ImGuiCol.Text);
        var tint = missing ? EditorPalette.Red : EditorPalette.Color(ProjectColors[(name[0] + name.Length) % ProjectColors.Length]);
        var tile = start + new Vector2(10, 12) * Scale;
        draw.AddRectFilled(tile, tile + new Vector2(40 * Scale), ImGui.GetColorU32(tint with { W = .13f }), 9 * Scale);
        var useLetter = !missing && char.IsLetterOrDigit(name[0]) && name[0] <= 0xff;
        ImGui.PushFont(useLetter ? EditorFonts.Heading : EditorFonts.Semibold);
        var initial = useLetter ? name[..1].ToUpperInvariant() : Glyph(missing ? EditorIcon.TriangleAlert : EditorIcon.Folder);
        draw.AddText(tile + (new Vector2(40 * Scale) - ImGui.CalcTextSize(initial)) / 2, ImGui.GetColorU32(tint), initial);
        ImGui.PopFont();

        var showDate = width > 345 * Scale && date.Length > 0;
        var dateWidth = showDate ? ImGui.CalcTextSize(date).X + 16 * Scale : 0;
        var room = width - 104 * Scale;
        ImGui.PushFont(EditorFonts.Semibold);
        var title = FitLabel(name, room - dateWidth);
        draw.AddText(start + new Vector2(64, 13) * Scale, text, title);
        ImGui.PopFont();
        var prefix = missing ? "Missing · " : "";
        var path = prefix + FitLabel(folder, room - dateWidth - ImGui.CalcTextSize(prefix).X, keepEnd: true);
        draw.AddText(start + new Vector2(64, 35) * Scale, missing ? ImGui.GetColorU32(EditorPalette.Red) : muted, path);
        if (showDate) draw.AddText(start + new Vector2(width - dateWidth - 24 * Scale, 25 * Scale), muted, date);
        if ((missing || title != name || path != folder) && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort))
            SetTooltip(missing ? $"Folder not found. Open its new location or remove this entry.\n{folder}" : $"{name}\n{folder}");
        if (hovered || missing)
        {
            ImGui.SameLine(0, 0);
            ImGui.SetCursorScreenPos(start + new Vector2(width - 32 * Scale, (RecentRowHeight - RowHeight) * Scale / 2));
            forget = IconButton(EditorIcon.X, "Remove from recent projects. Files stay on disk.");
            if (ImGui.GetMousePos().X >= start.X + width - 32 * Scale) open = false;
        }
        return open && !missing && !forget;
    }

    internal static bool TextProperty(string label, ref string value, uint capacity, float width = 126)
    {
        PropertyValue(label, width);
        return InputText("##" + label, ref value, capacity);
    }

    private static void OutlineActiveField()
    {
        NoteBegun();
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
        if (ImGui.InvisibleButton(title, size, ImGuiButtonFlags.EnableNav)) open = !open;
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
        ColoredText(EditorPalette.Muted, title.ToUpperInvariant());
        ImGui.PopFont();
    }

    /// <summary>Text from outside the editor, wrapped to the panel. ImGui.TextWrapped would read a % in it as a format.</summary>
    internal static void WrappedText(string text)
    {
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
    }

    /// <summary>Colored text on one line. ImGui.TextColored would read a % in it as a format.</summary>
    internal static void ColoredText(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
    }

    internal static void DisabledText(string text) => ColoredText(Color(ImGuiCol.TextDisabled), text);

    /// <summary>What a panel or list shows when it has nothing to list: muted, wrapped, and saying what to do next.</summary>
    internal static void EmptyState(string message)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, EditorPalette.Muted);
        WrappedText(message);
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
        WrappedText(message);
        ImGui.PopStyleColor();
    }

    /// <summary>The part of an ImGui label that shows: everything before "##".</summary>
    private static string VisibleLabel(string label) =>
        label.IndexOf("##", StringComparison.Ordinal) is var marker && marker >= 0 ? label[..marker] : label;

    private const float Vector3Width = 168;

    private static float LabelWidth(float available, float labelWidth, float minimumValueWidth)
    {
        if (available < MathF.Max(212, minimumValueWidth + 88) * Scale) return 0;
        var preferred = MathF.Min(MathF.Max(labelWidth * Scale, available * .42f), available * .5f);
        return MathF.Min(preferred, available - minimumValueWidth * Scale);
    }

    internal static void TransformAxes()
    {
        var available = ImGui.GetContentRegionAvail().X;
        var left = LabelWidth(available, 126, Vector3Width);
        var spacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var stride = (available - left + spacing) / 3;
        var centre = ImGui.GetCursorScreenPos() + new Vector2(left + (stride - spacing) / 2, 0);
        var draw = ImGui.GetWindowDrawList();
        ImGui.PushFont(EditorFonts.Mono);
        Axis(0, "X", 0xf58689);
        Axis(1, "Y", 0x8dd79b);
        Axis(2, "Z", 0x83bfff);
        ImGui.Dummy(new(0, ImGui.GetFontSize()));
        ImGui.PopFont();

        void Axis(int index, string letter, uint color) =>
            draw.AddText(centre + new Vector2(stride * index - ImGui.CalcTextSize(letter).X / 2, 0),
                ImGui.GetColorU32(EditorPalette.Color(color)), letter);
    }

    internal static void PropertyValue(string label, float labelWidth = 126, float minimumValueWidth = 0)
    {
        label = VisibleLabel(label);
        ImGui.AlignTextToFramePadding();
        var start = ImGui.GetCursorPosX();
        // The label column grows with the panel, so a wide inspector shows long labels in full; the tooltip covers the rest.
        var available = ImGui.GetContentRegionAvail().X;
        var width = LabelWidth(available, labelWidth, minimumValueWidth);
        if (width == 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, EditorPalette.Muted);
            WrappedText(label);
            ImGui.PopStyleColor();
            ImGui.SetNextItemWidth(-1);
            return;
        }
        ColoredText(EditorPalette.Muted, FitLabel(label, width - 6 * Scale));
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort) && ImGui.CalcTextSize(label).X > width - 6 * Scale)
            SetTooltip(label);
        ImGui.SameLine(start + width);
        ImGui.SetNextItemWidth(-1);
    }

    internal static string FitLabel(string label, float width, bool keepEnd = false) =>
        width < ImGui.CalcTextSize("…").X && ImGui.CalcTextSize(label).X > width ? "" : Fit(label, text => ImGui.CalcTextSize(text).X <= width, keepEnd);

    /// <summary>A text that wraps at <paramref name="width"/>, cut with an ellipsis after so many lines.</summary>
    internal static string FitLines(string text, float width, int lines)
    {
        var height = (lines + .5f) * ImGui.GetTextLineHeight();
        return Fit(text, shown => ImGui.CalcTextSize(shown, false, width).Y <= height, keepEnd: false);
    }

    /// <summary>The longest part of <paramref name="label"/> that fits, with an ellipsis for the rest.</summary>
    private static string Fit(string label, Func<string, bool> fits, bool keepEnd)
    {
        if (fits(label)) return label;
        var low = 0;
        var high = label.Length;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (fits(Shorten(middle))) low = middle;
            else high = middle - 1;
        }
        return Shorten(low);

        string Shorten(int length)
        {
            if (keepEnd)
            {
                if (length > 0 && char.IsLowSurrogate(label[^length])) length--;
                return "…" + label[^length..];
            }
            if (length > 0 && char.IsHighSurrogate(label[length - 1])) length--;
            return label[..length].TrimEnd() + "…";
        }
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
