using System.Globalization;
using System.Numerics;

namespace Vultured.Ui;

/// <summary>A panel with one of every widget, for demo scenes and visual checks.</summary>
public static class GuiGallery
{
    /// <summary>
    /// Builds the gallery, centred on the screen. Add the result to <see cref="Gui.Root"/>. Its "Light theme" switch
    /// assigns <see cref="Gui.Theme"/>, so it needs the <paramref name="gui"/> it will live in.
    /// </summary>
    public static Panel Build(Gui gui)
    {
        var root = new Panel { HorizontalAlign = Align.Center, VerticalAlign = Align.Center, Margin = new Thickness(16) };
        var page = root.Add(new Stack { Spacing = 12 });
        page.Add(new Label("GUI gallery") { Style = LabelStyle.Title });
        page.Add(new Label("Tab, arrow keys or a gamepad move the focus; Enter or A activates; Escape or B closes lists and dialogs.")
            { Style = LabelStyle.Muted, Wrap = true, Width = 820 });

        var columns = page.Add(new Stack(Orientation.Horizontal) { Spacing = 24 });
        columns.Add(Controls(gui));
        columns.Add(SidePanel(gui));
        return root;
    }

    private static Grid Controls(Gui gui)
    {
        var grid = new Grid(2) { StretchColumn = 1, ColumnSpacing = 16, Width = 460 };
        void Row(string label, Widget control)
        {
            grid.Add(new Label(label) { VerticalAlign = Align.Center });
            grid.Add(control);
        }

        var buttons = new Stack(Orientation.Horizontal);
        var clicks = 0;
        var play = buttons.Add(new Button("Play") { Primary = true, Tooltip = "A primary button" });
        play.Clicked += () => play.Text = $"Played {++clicks}";
        buttons.Add(new Button("Options") { Tooltip = "A plain button" });
        buttons.Add(new Button("Locked") { Enabled = false });
        Row("Button", buttons);

        Row("Checkbox", new Checkbox("Show subtitles", isChecked: true));

        var light = new Toggle("Light theme", gui.Theme.Name == "Light");
        light.ValueChanged += on => gui.Theme = on ? Theme.Light() : Theme.Dark();
        Row("Toggle", light);

        Row("Volume", SliderRow(new Slider(0, 1, 0.7f), v => v.ToString("0.00", CultureInfo.InvariantCulture)));
        Row("Difficulty", SliderRow(new Slider(1, 10, 4, step: 1), v => v.ToString("0", CultureInfo.InvariantCulture)));

        Row("Quality", new Select("Low", "Medium", "High", "Ultra", "Custom") { SelectedIndex = 2 });
        Row("Language", new Select("English", "Italiano", "Français", "Deutsch", "Español", "Português", "Nederlands", "Polski", "Svenska", "Suomi")
            { Placeholder = "Choose…", MaxVisibleItems = 5 });

        var name = new TextInput { Placeholder = "Player name", MaxLength = 24 };
        Row("Name", name);

        Row("Loading", new ProgressBar { Value = 0.65f, Text = "65%" });
        return grid;
    }

    private static Stack SliderRow(Slider slider, Func<float, string> format)
    {
        var row = new Stack(Orientation.Horizontal);
        row.Add(slider).Grow = 1;
        var value = row.Add(new Label(format(slider.Value)) { Width = 40, VerticalAlign = Align.Center, TextAlign = TextAlign.Right });
        slider.ValueChanged += v => value.Text = format(v);
        return row;
    }

    private static Stack SidePanel(Gui gui)
    {
        var side = new Stack { Width = 320 };
        side.Add(new Label("Scroll view") { Style = LabelStyle.Muted });
        var scroll = side.Add(new ScrollView { Height = 150 });
        var list = scroll.Add(new Stack { Spacing = 2 });
        for (var i = 1; i <= 12; i++) list.Add(new Checkbox($"Achievement {i}", isChecked: i % 3 == 0));

        side.Add(new Label("Nine-slice panel") { Style = LabelStyle.Muted });
        if (gui.RoundedMaskTexture is { } mask)
        {
            var skin = RoundedMask.Skin(mask, 14) with { Tint = new Vector4(0.16f, 0.55f, 0.50f, 1) };
            var card = side.Add(new Panel { Skin = skin, Padding = new Thickness(14, 10) });
            var row = card.Add(new Stack(Orientation.Horizontal) { Spacing = 12 });
            row.Add(new Image(mask) { Width = 28, Height = 28, Tint = new Vector4(1, 0.85f, 0.3f, 1), VerticalAlign = Align.Center });
            row.Add(new Label("Corners keep their size") { Color = Vector4.One, VerticalAlign = Align.Center });
        }

        var open = side.Add(new Button("Open dialog…") { HorizontalAlign = Align.Start, Tooltip = "Shows a modal dialog" });
        open.Clicked += () => gui.ShowModal(QuitDialog(gui));
        return side;
    }

    private static Dialog QuitDialog(Gui gui)
    {
        var dialog = new Dialog("Quit to menu?") { Width = 380 };
        dialog.Body.Add(new Label("Unsaved progress since the last checkpoint will be lost.") { Wrap = true });
        var stay = dialog.Buttons.Add(new Button("Stay"));
        var quit = dialog.Buttons.Add(new Button("Quit") { Primary = true });
        stay.Clicked += () => gui.CloseModal(dialog);
        quit.Clicked += () => gui.CloseModal(dialog);
        return dialog;
    }
}
