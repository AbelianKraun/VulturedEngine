using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal enum EditorTheme { Dark = 0, Charcoal = 3, Ocean, Forest, Amethyst, Midnight, Vultured }

internal readonly record struct EditorPalette(
    uint Chrome, uint Canvas, uint Dock, uint Card, uint Field, uint Border, uint InputBorder,
    uint TabStrip, uint Hover, uint Selected, uint Accent, uint AccentStrong, uint Text)
{
    internal static readonly Vector4 Muted = Color(0xa6afc0);
    internal static readonly Vector4 Green = Color(0x62cd9b);
    internal static readonly Vector4 Red = Color(0xff8084);
    internal static readonly Vector4 PositiveFill = Color(0x207851);
    internal static readonly Vector4 DangerFill = Color(0xb02c35);
    internal static readonly Vector4 Warning = Color(0xe5bf74);
    internal static Vector4 PrimaryText(Vector4 fill) => fill.Y > .65f ? Color(0x18200d) : Vector4.One;

    internal static Vector4 Color(uint rgb) =>
        new((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f, 1);

    internal static EditorPalette For(EditorTheme theme) => theme switch
    {
        EditorTheme.Vultured => new(0x101215, 0x181b1e, 0x2b2f34, 0x202328, 0x15181c, 0x32373d, 0x40464e,
            0x17191e, 0x343b42, 0x34422d, 0xd3fa71, 0xc2ec65, 0xebeef1),
        EditorTheme.Charcoal => new(0x1b1f27, 0x1e222a, 0x21262f, 0x272c36, 0x1a1e26, 0x323946, 0x3a414e,
            0x1e222a, 0x353c49, 0x4a3236, 0xf06a52, 0xc23e25, 0xe4e9f1),
        EditorTheme.Dark => new(0x0b0d12, 0x101217, 0x13161c, 0x181b22, 0x0f1116, 0x232832, 0x2c323e,
            0x0f1116, 0x262b35, 0x3a2a2c, 0xff8461, 0xc23e25, 0xdfe4ec),
        EditorTheme.Ocean => new(0x101d2b, 0x132333, 0x192c3e, 0x1d3246, 0x102131, 0x30485e, 0x3c586e,
            0x132333, 0x29475f, 0x234a62, 0x66c8ef, 0x156f9e, 0xe1eff8),
        EditorTheme.Forest => new(0x111f1b, 0x152720, 0x1c3028, 0x22392f, 0x13241d, 0x344f41, 0x41634f,
            0x152720, 0x2e4d3c, 0x2b513f, 0x7cdaaa, 0x24764e, 0xe3f1e8),
        EditorTheme.Amethyst => new(0x201a2b, 0x271f34, 0x30273e, 0x372d47, 0x221b2d, 0x4d405f, 0x625078,
            0x271f34, 0x4c3d62, 0x503a6a, 0xc3a2ff, 0x754bb1, 0xf0e8fa),
        EditorTheme.Midnight => new(0x101522, 0x141c2c, 0x1a2436, 0x202c40, 0x101a2b, 0x33415a, 0x455572,
            0x141c2c, 0x2e3c54, 0x45402e, 0xe5bf74, 0x88621f, 0xe7edf8),
        _ => throw new ArgumentOutOfRangeException(nameof(theme)),
    };

    internal Vector4 ImGuiColor(ImGuiCol color) => color switch
    {
        ImGuiCol.Text => Color(Text),
        ImGuiCol.TextDisabled => Muted,
        ImGuiCol.WindowBg or ImGuiCol.ChildBg or ImGuiCol.PopupBg => Color(Card),
        ImGuiCol.Border or ImGuiCol.TableBorderStrong or ImGuiCol.TableBorderLight => Color(Border),
        ImGuiCol.BorderShadow or ImGuiCol.ResizeGrip or ImGuiCol.TableRowBg => Vector4.Zero,
        ImGuiCol.FrameBg or ImGuiCol.ScrollbarBg => Color(Field),
        ImGuiCol.FrameBgHovered or ImGuiCol.ScrollbarGrabHovered or ImGuiCol.ButtonHovered
            or ImGuiCol.HeaderHovered or ImGuiCol.ResizeGripHovered or ImGuiCol.TabHovered => Color(Hover),
        ImGuiCol.FrameBgActive => Color(InputBorder),
        ImGuiCol.TitleBg or ImGuiCol.TitleBgCollapsed or ImGuiCol.MenuBarBg or ImGuiCol.DockingEmptyBg => Color(Chrome),
        ImGuiCol.TitleBgActive or ImGuiCol.TabSelected or ImGuiCol.TabDimmedSelected => Color(Card),
        ImGuiCol.ScrollbarGrab or ImGuiCol.Separator => Color(InputBorder),
        ImGuiCol.ScrollbarGrabActive or ImGuiCol.SliderGrabActive or ImGuiCol.CheckMark
            or ImGuiCol.PlotLinesHovered
            or ImGuiCol.TextLink or ImGuiCol.DragDropTarget or ImGuiCol.NavCursor => Color(Accent),
        ImGuiCol.SliderGrab or ImGuiCol.SeparatorHovered or ImGuiCol.SeparatorActive
            or ImGuiCol.ResizeGripActive or ImGuiCol.PlotHistogramHovered => Color(AccentStrong),
        ImGuiCol.Button or ImGuiCol.Header or ImGuiCol.TableHeaderBg => Color(Dock),
        ImGuiCol.ButtonActive or ImGuiCol.HeaderActive or ImGuiCol.TextSelectedBg => Color(Selected),
        ImGuiCol.Tab or ImGuiCol.TabDimmed => Color(TabStrip),
        ImGuiCol.TabSelectedOverline or ImGuiCol.TabDimmedSelectedOverline => EditorDock.OverlineMarker,
        ImGuiCol.PlotLines => Muted,
        ImGuiCol.PlotHistogram => Green,
        ImGuiCol.TableRowBgAlt => Color(Canvas),
        ImGuiCol.DockingPreview => Color(Accent) with { W = .38f },
        ImGuiCol.NavWindowingHighlight => Color(Text) with { W = .72f },
        ImGuiCol.NavWindowingDimBg => new Vector4(0, 0, 0, .35f),
        ImGuiCol.ModalWindowDimBg => new Vector4(0, 0, 0, .55f),
        _ => throw new ArgumentOutOfRangeException(nameof(color)),
    };
}

internal static class EditorStyle
{
    internal static float Scale => ImGui.GetIO().FontGlobalScale;

    internal static void Apply(EditorPalette palette)
    {
        var style = ImGui.GetStyle();
        var scale = Scale;
        for (var color = ImGuiCol.Text; color < ImGuiCol.COUNT; color++)
            style.Colors[(int)color] = palette.ImGuiColor(color);

        style.WindowPadding = new Vector2(10) * scale;
        style.WindowMinSize = new Vector2(32) * scale;
        ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;
        style.WindowRounding = 10 * scale;
        style.WindowBorderSize = scale;
        style.WindowMenuButtonPosition = ImGuiDir.None;
        style.PopupRounding = 8 * scale;
        style.PopupBorderSize = scale;
        style.ChildRounding = 8 * scale;
        style.ChildBorderSize = scale;
        style.FramePadding = Padding(EditorDensity.Compact, EditorFonts.BodySize * scale);
        style.FrameRounding = 5 * scale;
        style.FrameBorderSize = scale;
        style.ItemSpacing = new Vector2(6, 5) * scale;
        style.ItemInnerSpacing = new Vector2(6, 5) * scale;
        style.CellPadding = new Vector2(8, 4) * scale;
        style.IndentSpacing = 14 * scale;
        style.GrabRounding = 4 * scale;
        style.ScrollbarSize = 10 * scale;
        style.ScrollbarRounding = 5 * scale;
        style.TabRounding = 3 * scale;
        style.TabBarBorderSize = 0;
        style.TabBarOverlineSize = EditorDock.UnderlineHeight * scale;
        style.TabMinWidthForCloseButton = 0;
        style.DockingSeparatorSize = 4 * scale;
        style.DisabledAlpha = .6f;
        style.SeparatorTextBorderSize = scale;
        style.SeparatorTextPadding = new Vector2(0, 6) * scale;
    }

    internal static Vector2 Padding(EditorDensity density, float fontSize) =>
        new(8 * Scale, MathF.Max(0, ((float)density * Scale - fontSize) / 2));
}

internal enum EditorDensity { Dense = 22, Compact = 24, Form = 32 }
