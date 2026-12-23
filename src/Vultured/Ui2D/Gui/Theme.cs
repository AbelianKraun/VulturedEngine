using System.Numerics;

namespace Vultured.Ui;

/// <summary>
/// Colours, sizes and skins for every widget. Widgets read the theme of their <see cref="Gui"/> each frame,
/// so assigning <see cref="Gui.Theme"/> restyles everything at once. Colours are sRGB 0..1, sizes logical units.
/// </summary>
public sealed record Theme
{
    public required string Name { get; init; }

    public Vector4 Text { get; init; }
    public Vector4 TextMuted { get; init; }
    public Vector4 TextOnAccent { get; init; }

    /// <summary>Panels and dialogs.</summary>
    public Vector4 Panel { get; init; }
    public Vector4 PanelBorder { get; init; }

    /// <summary>Buttons and other clickable surfaces, at rest, under the pointer, and held down.</summary>
    public Vector4 Control { get; init; }
    public Vector4 ControlHover { get; init; }
    public Vector4 ControlPressed { get; init; }
    public Vector4 ControlBorder { get; init; }

    /// <summary>Background of text fields, closed lists and unchecked boxes.</summary>
    public Vector4 Field { get; init; }

    /// <summary>Checked boxes, slider fill, progress, primary buttons, the highlighted list item.</summary>
    public Vector4 Accent { get; init; }
    public Vector4 AccentHover { get; init; }

    /// <summary>Empty part of sliders, progress bars and switches; scroll bar tracks.</summary>
    public Vector4 Track { get; init; }

    public Vector4 Selection { get; init; }
    public Vector4 FocusRing { get; init; }

    /// <summary>Dims the screen behind a modal dialog.</summary>
    public Vector4 Overlay { get; init; }
    public Vector4 TooltipBackground { get; init; }
    public Vector4 TooltipText { get; init; }

    /// <summary>Alpha multiplier for disabled widgets.</summary>
    public float DisabledAlpha { get; init; } = 0.4f;

    public float FontSize { get; init; } = 16;
    public float SmallFontSize { get; init; } = 14;
    public float TitleFontSize { get; init; } = 24;

    /// <summary>Space between a control's border and its text.</summary>
    public Thickness ControlPadding { get; init; } = new(12, 6);

    /// <summary>Smallest height of buttons, fields, lists and sliders.</summary>
    public float ControlHeight { get; init; } = 32;

    public Thickness PanelPadding { get; init; } = new(16);
    public float Spacing { get; init; } = 8;
    public float CornerRadius { get; init; } = 6;
    public float BorderWidth { get; init; } = 1;
    public float FocusRingWidth { get; init; } = 2;
    public float ScrollBarWidth { get; init; } = 8;

    /// <summary>Optional image skins. Null draws the procedural rounded box in the colours above.</summary>
    public NineSlice? PanelSkin { get; init; }
    public NineSlice? ButtonSkin { get; init; }

    /// <summary>This theme with text, controls and spacing <paramref name="factor"/> times as large.</summary>
    public Theme Scaled(float factor) => factor == 1 ? this : this with
    {
        FontSize = FontSize * factor, SmallFontSize = SmallFontSize * factor, TitleFontSize = TitleFontSize * factor,
        ControlHeight = ControlHeight * factor, Spacing = Spacing * factor, ScrollBarWidth = ScrollBarWidth * factor,
        ControlPadding = ControlPadding * factor,
    };

    /// <summary>The sizes of this theme in black, white and yellow, with thick borders and focus ring and without skins.</summary>
    public Theme WithHighContrast()
    {
        Vector4 black = new(0, 0, 0, 1), white = Vector4.One, yellow = new(1, 0.85f, 0, 1);
        return this with
        {
            Text = white, TextMuted = white, TextOnAccent = black, Panel = black, PanelBorder = white,
            Control = black, ControlHover = new(0.25f, 0.25f, 0.25f, 1), ControlPressed = new(0.4f, 0.4f, 0.4f, 1), ControlBorder = white,
            Field = black, Accent = yellow, AccentHover = new(1, 0.95f, 0.5f, 1), Track = new(0.4f, 0.4f, 0.4f, 1),
            Selection = new(0, 0.45f, 1, 1), FocusRing = new(0, 0.9f, 1, 1), Overlay = new(0, 0, 0, 0.8f),
            TooltipBackground = black, TooltipText = white, DisabledAlpha = MathF.Max(DisabledAlpha, 0.6f),
            BorderWidth = MathF.Max(BorderWidth, 2), FocusRingWidth = MathF.Max(FocusRingWidth, 4), PanelSkin = null, ButtonSkin = null,
        };
    }

    public static Theme Dark() => new()
    {
        Name = "Dark",
        Text = new(0.92f, 0.93f, 0.95f, 1),
        TextMuted = new(0.60f, 0.63f, 0.68f, 1),
        TextOnAccent = new(1, 1, 1, 1),
        Panel = new(0.11f, 0.12f, 0.14f, 0.96f),
        PanelBorder = new(0.25f, 0.27f, 0.31f, 1),
        Control = new(0.20f, 0.22f, 0.26f, 1),
        ControlHover = new(0.26f, 0.28f, 0.33f, 1),
        ControlPressed = new(0.15f, 0.16f, 0.19f, 1),
        ControlBorder = new(0.32f, 0.35f, 0.40f, 1),
        Field = new(0.07f, 0.08f, 0.09f, 1),
        Accent = new(0.27f, 0.52f, 0.95f, 1),
        AccentHover = new(0.36f, 0.60f, 1f, 1),
        Track = new(0.25f, 0.27f, 0.31f, 1),
        Selection = new(0.27f, 0.52f, 0.95f, 0.45f),
        FocusRing = new(1f, 0.75f, 0.25f, 1),
        Overlay = new(0, 0, 0, 0.55f),
        TooltipBackground = new(0.02f, 0.02f, 0.03f, 0.95f),
        TooltipText = new(0.92f, 0.93f, 0.95f, 1),
    };

    public static Theme Light() => new()
    {
        Name = "Light",
        Text = new(0.10f, 0.11f, 0.13f, 1),
        TextMuted = new(0.40f, 0.42f, 0.46f, 1),
        TextOnAccent = new(1, 1, 1, 1),
        Panel = new(0.96f, 0.96f, 0.97f, 0.97f),
        PanelBorder = new(0.78f, 0.80f, 0.83f, 1),
        Control = new(0.90f, 0.91f, 0.93f, 1),
        ControlHover = new(0.85f, 0.87f, 0.90f, 1),
        ControlPressed = new(0.78f, 0.80f, 0.84f, 1),
        ControlBorder = new(0.70f, 0.72f, 0.76f, 1),
        Field = new(1, 1, 1, 1),
        Accent = new(0.15f, 0.42f, 0.88f, 1),
        AccentHover = new(0.22f, 0.50f, 0.95f, 1),
        Track = new(0.80f, 0.82f, 0.85f, 1),
        Selection = new(0.15f, 0.42f, 0.88f, 0.30f),
        FocusRing = new(0.95f, 0.55f, 0.05f, 1),
        Overlay = new(0.10f, 0.10f, 0.12f, 0.35f),
        TooltipBackground = new(0.15f, 0.16f, 0.18f, 0.95f),
        TooltipText = new(1, 1, 1, 1),
    };
}
