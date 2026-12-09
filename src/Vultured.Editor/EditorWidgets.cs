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

    internal static bool Toolbar(EditorIcon icon, string label, EditorTone tone = EditorTone.Secondary, bool enabled = true) =>
        Button(Label(icon, label), new(0, 28), tone, enabled, 6);

    internal static bool Dialog(string label, EditorTone tone = EditorTone.Secondary, bool enabled = true) =>
        Button(label, new(104, 32), tone, enabled, 5);

    internal static bool IconButton(EditorIcon icon, string tooltip, bool enabled = true)
    {
        var clicked = Button($"{Glyph(icon)}##{tooltip}", new(26, 26), EditorTone.Secondary, enabled, 5, bare: true);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled | ImGuiHoveredFlags.DelayShort))
            SetTooltip(tooltip);
        return clicked;
    }

    internal static bool Action(string label, EditorTone tone = EditorTone.Secondary, float minimumWidth = 0) =>
        Button(label, new(minimumWidth, 24), tone, true, 4);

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
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, 0) * Scale);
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
        var expanded = ImGui.TreeNodeEx(Label(icon, label), flags | ImGuiTreeNodeFlags.FramePadding);
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
        return expanded;
    }

    internal static bool TreeSection(EditorIcon icon, string label)
    {
        ImGui.PushFont(EditorFonts.Semibold);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, EditorStyle.Padding(EditorDensity.Compact, ImGui.GetFontSize()));
        var expanded = ImGui.TreeNodeEx(Label(icon, label), ImGuiTreeNodeFlags.Framed | ImGuiTreeNodeFlags.SpanAvailWidth);
        ImGui.PopStyleVar();
        ImGui.PopFont();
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

    private static void DrawIconLabel(Vector2 start, float width, float height, EditorIcon icon, string title)
    {
        var draw = ImGui.GetWindowDrawList();
        var color = ImGui.GetColorU32(ImGuiCol.Text);
        var y = (height * Scale - ImGui.GetFontSize()) / 2;
        draw.AddText(start + new Vector2(8 * Scale, y), color, Glyph(icon));
        draw.AddText(start + new Vector2(28 * Scale, y), color, FitLabel(title, width - 36 * Scale));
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

    internal static void Section(EditorIcon icon, string title, float rightPadding = 0)
    {
        var size = new Vector2(MathF.Max(1, ImGui.GetContentRegionAvail().X - rightPadding * Scale), 26 * Scale);
        var start = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddRectFilled(start, start + size, ImGui.GetColorU32(ImGuiCol.Header), 4 * Scale);
        ImGui.PushFont(EditorFonts.Semibold);
        DrawIconLabel(start, size.X, 26, icon, title);
        ImGui.PopFont();
        ImGui.Dummy(size);
    }

    internal static bool SectionCard(EditorIcon icon, string title, ImGuiTreeNodeFlags flags = ImGuiTreeNodeFlags.None)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8 * Scale, (26 * Scale - ImGui.GetFontSize()) / 2));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
        ImGui.PushFont(EditorFonts.Semibold);
        var open = ImGui.CollapsingHeader(Label(icon, title), flags);
        ImGui.PopFont();
        ImGui.PopStyleVar(2);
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

    internal static void PropertyValue(string label, float labelWidth = 126)
    {
        if (label.IndexOf("##", StringComparison.Ordinal) is var marker && marker >= 0)
            label = label[..marker];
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
        return visible;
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
