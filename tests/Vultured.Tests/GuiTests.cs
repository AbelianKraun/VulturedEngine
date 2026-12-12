using System.Numerics;
using Vultured.Ui;

namespace Vultured.Tests;

/// <summary>Every character is half a size wide; a line is exactly one size tall. At the theme's 16 px a character is 8 wide.</summary>
internal sealed class MonospaceMetrics : IFontMetrics
{
    public float Ascent => 0.8f;
    public float Descent => 0.2f;
    public float LineGap => 0f;
    public float Advance(char character) => 0.5f;
}

/// <summary>Records draw calls and checks that clips are balanced.</summary>
internal sealed class RecordingCanvas : IGuiCanvas
{
    public IFontMetrics Font { get; } = new MonospaceMetrics();
    public List<(Vector2 Position, Vector2 Size)> Clips { get; } = [];
    public List<string> Texts { get; } = [];
    public int ClipDepth { get; private set; }
    public int Rects { get; private set; }
    public List<(Vector2 Position, Vector2 Size)> Backdrops { get; } = [];

    public void DrawBlurredBackground(Vector2 position, Vector2 size, float opacity = 1f) => Backdrops.Add((position, size));

    public void DrawRect(Vector2 position, Vector2 size, Vector4 color) => Rects++;

    public void DrawText(string text, Vector2 position, float size, Vector4 color, TextAlign align = TextAlign.Left,
        float maxWidth = float.PositiveInfinity) => Texts.Add(text);

    public void DrawImage(Texture texture, Vector2 position, Vector2 size, Vector4? tint = null, Vector4? uv = null) { }

    public void PushClip(Vector2 position, Vector2 size)
    {
        Clips.Add((position, size));
        ClipDepth++;
    }

    public void PopClip()
    {
        Assert.True(ClipDepth > 0, "PopClip without PushClip");
        ClipDepth--;
    }
}

/// <summary>A widget that asks for a fixed size.</summary>
internal sealed class Box(float width, float height) : Widget
{
    protected override Vector2 MeasureCore(Gui gui, Vector2 available) => new(width, height);
}

public class GuiLayoutTests
{
    private static readonly Vector2 Screen = new(800, 600);

    internal static Gui Layout(Widget widget)
    {
        var gui = new Gui(new MonospaceMetrics());
        gui.Root.Add(widget);
        gui.Update(new GuiInput(), Screen, 0);
        return gui;
    }

    [Fact]
    public void Vertical_stack_places_children_below_each_other_with_padding_and_spacing()
    {
        var stack = new Stack { Padding = new Thickness(10), Spacing = 5, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var a = stack.Add(new Box(50, 20));
        var b = stack.Add(new Box(30, 40));
        var c = stack.Add(new Box(70, 10));
        Layout(stack);

        Assert.Equal(new Rect(0, 0, 90, 100), stack.Bounds);
        Assert.Equal(new Rect(10, 10, 70, 20), a.Bounds);
        Assert.Equal(new Rect(10, 35, 70, 40), b.Bounds);
        Assert.Equal(new Rect(10, 80, 70, 10), c.Bounds);
    }

    [Fact]
    public void Horizontal_stack_shares_leftover_width_by_grow()
    {
        var stack = new Stack(Orientation.Horizontal) { Spacing = 0, Width = 300, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var fixedBox = stack.Add(new Box(50, 10));
        var one = stack.Add(new Box(50, 10) { Grow = 1 });
        var three = stack.Add(new Box(50, 10) { Grow = 3 });
        Layout(stack);

        Assert.Equal(new Rect(0, 0, 50, 10), fixedBox.Bounds);
        Assert.Equal(new Rect(50, 0, 87.5f, 10), one.Bounds);
        Assert.Equal(new Rect(137.5f, 0, 162.5f, 10), three.Bounds);
    }

    [Fact]
    public void Alignment_and_margin_anchor_widgets_to_screen_edges_and_centre()
    {
        var topRight = new Box(100, 50) { HorizontalAlign = Align.End, VerticalAlign = Align.Start, Margin = new Thickness(0, 16, 16, 0) };
        var centre = new Box(100, 50) { HorizontalAlign = Align.Center, VerticalAlign = Align.Center };
        var bottomStretch = new Box(10, 40) { VerticalAlign = Align.End };
        var gui = Layout(topRight);
        gui.Root.Add(centre);
        gui.Root.Add(bottomStretch);
        gui.Update(new GuiInput(), Screen, 0);

        Assert.Equal(new Rect(684, 16, 100, 50), topRight.Bounds);
        Assert.Equal(new Rect(350, 275, 100, 50), centre.Bounds);
        Assert.Equal(new Rect(0, 560, 800, 40), bottomStretch.Bounds);
    }

    [Fact]
    public void Layout_follows_the_screen_size()
    {
        var corner = new Box(100, 50) { HorizontalAlign = Align.End, VerticalAlign = Align.End };
        var gui = Layout(corner);
        gui.Update(new GuiInput(), new Vector2(1600, 900), 0);
        Assert.Equal(new Rect(1500, 850, 100, 50), corner.Bounds);
    }

    [Fact]
    public void Grid_sizes_columns_to_their_widest_cell_and_stretches_one_column()
    {
        var grid = new Grid(2) { ColumnSpacing = 10, RowSpacing = 4, StretchColumn = 1, Width = 300, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var cells = new[] { new Box(40, 10), new Box(60, 20), new Box(80, 30), new Box(20, 10) };
        foreach (var cell in cells) grid.Add(cell);
        Layout(grid);

        Assert.Equal(new Rect(0, 0, 80, 20), cells[0].Bounds);
        Assert.Equal(new Rect(90, 0, 210, 20), cells[1].Bounds);
        Assert.Equal(new Rect(0, 24, 80, 30), cells[2].Bounds);
        Assert.Equal(new Rect(90, 24, 210, 30), cells[3].Bounds);
        Assert.Equal(54, grid.Bounds.Height);
    }

    [Fact]
    public void Hidden_widgets_take_no_space_and_min_size_is_kept()
    {
        var stack = new Stack { Spacing = 5, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        stack.Add(new Box(10, 10));
        stack.Add(new Box(10, 100) { Visible = false });
        var last = stack.Add(new Box(10, 10) { MinSize = new Vector2(40, 30), HorizontalAlign = Align.Start });
        Layout(stack);

        Assert.Equal(new Rect(0, 15, 40, 30), last.Bounds);
        Assert.Equal(45, stack.Bounds.Height);
    }

    [Fact]
    public void Panel_padding_comes_from_the_theme()
    {
        var panel = new Panel { HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var child = panel.Add(new Box(20, 20));
        var gui = Layout(panel);
        Assert.Equal(new Rect(16, 16, 20, 20), child.Bounds);

        gui.Theme = gui.Theme with { PanelPadding = new Thickness(4) };
        gui.Update(new GuiInput(), Screen, 0);
        Assert.Equal(new Rect(4, 4, 20, 20), child.Bounds);
    }

    [Fact]
    public void Nine_slice_keeps_corners_and_stretches_the_middle()
    {
        Span<SlicePiece> pieces = stackalloc SlicePiece[9];
        NineSlice.Compute(new Rect(10, 20, 100, 50), new Thickness(8), new Thickness(0.25f), pieces);

        Assert.Equal(new SlicePiece(new Rect(10, 20, 8, 8), new Vector4(0, 0, 0.25f, 0.25f)), pieces[0]);
        Assert.Equal(new SlicePiece(new Rect(18, 20, 84, 8), new Vector4(0.25f, 0, 0.75f, 0.25f)), pieces[1]);
        Assert.Equal(new SlicePiece(new Rect(18, 28, 84, 34), new Vector4(0.25f, 0.25f, 0.75f, 0.75f)), pieces[4]);
        Assert.Equal(new SlicePiece(new Rect(102, 62, 8, 8), new Vector4(0.75f, 0.75f, 1, 1)), pieces[8]);
    }

    [Fact]
    public void Nine_slice_shrinks_borders_that_do_not_fit()
    {
        Span<SlicePiece> pieces = stackalloc SlicePiece[9];
        NineSlice.Compute(new Rect(0, 0, 10, 40), new Thickness(8), new Thickness(0.25f), pieces);

        Assert.Equal(new Rect(0, 0, 5, 8), pieces[0].Destination);
        Assert.Equal(0, pieces[1].Destination.Width);
        Assert.Equal(new Rect(5, 32, 5, 8), pieces[8].Destination);
    }

    [Fact]
    public void Rounded_mask_is_clear_in_the_corners_and_solid_along_the_edges()
    {
        var pixels = RoundedMask.Generate();
        byte Alpha(int x, int y) => pixels[(y * RoundedMask.Size + x) * 4 + 3];
        const int middle = RoundedMask.Size / 2;
        Assert.Equal(0, Alpha(0, 0));
        Assert.Equal(0, Alpha(RoundedMask.Size - 1, RoundedMask.Size - 1));
        Assert.Equal(255, Alpha(0, middle));
        Assert.Equal(255, Alpha(middle, 0));
        Assert.Equal(255, Alpha(middle, middle));
    }

    [Fact]
    public void Scroll_view_clips_its_content_and_scrolls_with_the_wheel()
    {
        var scroll = new ScrollView { Width = 200, Height = 100, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var list = scroll.Add(new Stack { Spacing = 0 });
        for (var i = 0; i < 10; i++) list.Add(new Box(10, 50));
        var gui = Layout(scroll);
        Assert.Equal(400, scroll.MaxOffset);

        gui.Update(new GuiInput().PointerMove(new Vector2(50, 50)).Wheel(-1), Screen, 0);
        Assert.Equal(48, scroll.Offset);
        Assert.Equal(2, list.Bounds.Y + 50);

        var canvas = new RecordingCanvas();
        gui.Draw(canvas);
        Assert.Contains((Vector2.Zero, new Vector2(200, 100)), canvas.Clips);
        Assert.Equal(0, canvas.ClipDepth);

        // Content scrolled below the view is not hit.
        Assert.Null(gui.HitTest(new Vector2(50, 150)));
    }

    [Fact]
    public void Focusing_a_widget_inside_a_scroll_view_scrolls_it_into_view()
    {
        var scroll = new ScrollView { Width = 200, Height = 100, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var list = scroll.Add(new Stack { Spacing = 0 });
        Button last = null!;
        for (var i = 0; i < 10; i++) last = list.Add(new Button($"B{i}") { Height = 50 });
        var gui = Layout(scroll);

        gui.SetFocus(last);
        gui.Update(new GuiInput(), Screen, 0);
        Assert.Equal(400, scroll.Offset);
        Assert.Equal(new Rect(0, 50, 192, 50), last.Bounds);
    }
}

public class GuiFocusTests
{
    private static readonly Vector2 Screen = new(800, 600);

    private static void Keys(Gui gui, params GuiKey[] keys)
    {
        var input = new GuiInput();
        foreach (var key in keys) input.Key(key);
        gui.Update(input, Screen, 0);
    }

    [Fact]
    public void Tab_order_follows_the_tree_and_skips_disabled_and_hidden_widgets()
    {
        var page = new Stack();
        var a = page.Add(new Button("a"));
        var inner = page.Add(new Stack());
        var b = inner.Add(new Button("b"));
        inner.Add(new Button("c") { Enabled = false });
        var d = inner.Add(new Checkbox("d"));
        page.Add(new Button("e") { Visible = false });
        var f = page.Add(new TextInput());
        var gui = GuiLayoutTests.Layout(page);

        var visited = new List<Widget?>();
        for (var i = 0; i < 5; i++)
        {
            Keys(gui, GuiKey.Next);
            visited.Add(gui.Focused);
        }
        Assert.Equal([a, b, d, f, a], visited);
        Assert.True(gui.FocusVisible);

        Keys(gui, GuiKey.Prev);
        Assert.Same(f, gui.Focused);
    }

    [Fact]
    public void Shift_tab_from_no_focus_starts_at_the_last_widget()
    {
        var page = new Stack();
        page.Add(new Button("a"));
        var last = page.Add(new Button("b"));
        var gui = GuiLayoutTests.Layout(page);
        Keys(gui, GuiKey.Prev);
        Assert.Same(last, gui.Focused);
    }

    [Fact]
    public void Arrow_keys_move_to_the_nearest_widget_in_that_direction()
    {
        var grid = new Grid(3) { ColumnSpacing = 10, RowSpacing = 10, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var cells = Enumerable.Range(0, 9).Select(i => grid.Add(new Button($"{i}") { Width = 60, Height = 30 })).ToArray();
        var gui = GuiLayoutTests.Layout(grid);

        foreach (var (key, expected) in new[] { (GuiKey.Up, 1), (GuiKey.Down, 7), (GuiKey.Left, 3), (GuiKey.Right, 5) })
        {
            gui.SetFocus(cells[4]);
            Keys(gui, key);
            Assert.Same(cells[expected], gui.Focused);
        }

        // Nothing further left: the focus stays.
        gui.SetFocus(cells[0]);
        Keys(gui, GuiKey.Left);
        Assert.Same(cells[0], gui.Focused);
    }

    [Fact]
    public void Moving_down_prefers_the_widget_straight_below()
    {
        var page = new Stack { HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var top = page.Add(new Button("top") { Width = 200, HorizontalAlign = Align.Start });
        var row = page.Add(new Stack(Orientation.Horizontal) { Spacing = 10 });
        row.Add(new Button("left") { Width = 60 });
        var middle = row.Add(new Button("middle") { Width = 60 });
        var gui = GuiLayoutTests.Layout(page);

        gui.SetFocus(top);
        Keys(gui, GuiKey.Down);
        Assert.Same(middle, gui.Focused);
    }

    [Fact]
    public void First_navigation_key_enters_the_gui_and_cancel_leaves_it()
    {
        var page = new Stack();
        var first = page.Add(new Button("a"));
        page.Add(new Button("b"));
        var gui = GuiLayoutTests.Layout(page);

        Keys(gui, GuiKey.Down);
        Assert.Same(first, gui.Focused);
        Keys(gui, GuiKey.Cancel);
        Assert.Null(gui.Focused);
    }

    [Fact]
    public void Clicking_focuses_without_the_focus_ring_and_clicking_empty_space_clears_focus()
    {
        var input = new TextInput { Width = 200, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var gui = GuiLayoutTests.Layout(input);

        gui.Update(new GuiInput().Click(new Vector2(20, 10)), Screen, 0);
        Assert.Same(input, gui.Focused);
        Assert.False(gui.FocusVisible);
        Assert.True(gui.WantsKeyboard);

        gui.Update(new GuiInput().Click(new Vector2(500, 500)), Screen, 0);
        Assert.Null(gui.Focused);
        Assert.False(gui.WantsKeyboard);
    }
}

public class GuiEventTests
{
    private static readonly Vector2 Screen = new(800, 600);

    private static void Send(Gui gui, GuiInput input, float delta = 0) => gui.Update(input, Screen, delta);

    private static (Gui Gui, Button Button, Func<int> Clicks) OneButton()
    {
        var button = new Button("OK") { Width = 100, Height = 40, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var clicks = 0;
        button.Clicked += () => clicks++;
        return (GuiLayoutTests.Layout(button), button, () => clicks);
    }

    [Fact]
    public void A_click_inside_a_button_fires_clicked()
    {
        var (gui, _, clicks) = OneButton();
        Send(gui, new GuiInput().Click(new Vector2(50, 20)));
        Assert.Equal(1, clicks());
    }

    [Fact]
    public void Pressing_inside_and_releasing_outside_is_not_a_click_and_neither_is_the_reverse()
    {
        var (gui, _, clicks) = OneButton();
        Send(gui, new GuiInput().PointerDown(new Vector2(50, 20)).PointerMove(new Vector2(150, 20)).PointerUp(new Vector2(150, 20)));
        Send(gui, new GuiInput().PointerDown(new Vector2(150, 20)).PointerMove(new Vector2(50, 20)).PointerUp(new Vector2(50, 20)));
        Assert.Equal(0, clicks());
    }

    [Fact]
    public void Enter_and_space_press_the_focused_button()
    {
        var (gui, button, clicks) = OneButton();
        gui.SetFocus(button);
        Send(gui, new GuiInput().Key(GuiKey.Accept).Key(GuiKey.Space));
        Assert.Equal(2, clicks());
    }

    [Fact]
    public void Disabled_buttons_ignore_clicks_and_keys()
    {
        var (gui, button, clicks) = OneButton();
        button.Enabled = false;
        Send(gui, new GuiInput().Click(new Vector2(50, 20)).Key(GuiKey.Next).Key(GuiKey.Accept));
        Assert.Equal(0, clicks());
        Assert.Null(gui.Focused);
    }

    [Fact]
    public void The_gui_wants_the_pointer_only_over_its_widgets()
    {
        var panel = new Panel { Width = 200, Height = 100, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var gui = GuiLayoutTests.Layout(panel);

        Send(gui, new GuiInput().PointerMove(new Vector2(50, 50)));
        Assert.True(gui.WantsPointer);
        Send(gui, new GuiInput().PointerMove(new Vector2(500, 500)));
        Assert.False(gui.WantsPointer);
        Send(gui, new GuiInput().PointerMove(new Vector2(50, 50)).PointerLeave());
        Assert.False(gui.WantsPointer);
    }

    [Fact]
    public void A_slider_keeps_the_pointer_while_dragging_beyond_its_ends()
    {
        // 216 wide with an 18-unit knob: the knob centre travels from x = 9 to x = 207.
        var slider = new Slider(0, 10, 0) { Width = 216, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var changes = new List<float>();
        slider.ValueChanged += changes.Add;
        var gui = GuiLayoutTests.Layout(slider);

        Send(gui, new GuiInput().PointerMove(new Vector2(108, 16)).PointerDown(new Vector2(108, 16)));
        Assert.Equal(5, slider.Value);
        Send(gui, new GuiInput().PointerMove(new Vector2(1000, 300)));
        Assert.Equal(10, slider.Value);
        Assert.True(gui.WantsPointer);
        Send(gui, new GuiInput().PointerUp(new Vector2(1000, 300)).PointerMove(new Vector2(9, 16)));
        Assert.Equal(10, slider.Value);
        Assert.Equal([5f, 10f], changes);
    }

    [Fact]
    public void Slider_maps_positions_to_snapped_values_and_back()
    {
        var slider = new Slider(1, 10, 4.4f, step: 1) { Width = 216, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var gui = GuiLayoutTests.Layout(slider);
        Assert.Equal(4, slider.Value);
        Assert.Equal(1, slider.ValueAt(-50, gui.Theme));
        Assert.Equal(10, slider.ValueAt(207, gui.Theme));
        Assert.Equal(6, slider.ValueAt(9 + 198 * 5.4f / 9, gui.Theme));
        Assert.Equal(9 + 198 * 3f / 9, slider.PositionOf(4, gui.Theme), 3);
        Assert.Equal(10, slider.Snap(20));
    }

    [Fact]
    public void Slider_steps_with_left_and_right_and_stops_at_its_ends()
    {
        var slider = new Slider(1, 10, 4, step: 1);
        var gui = GuiLayoutTests.Layout(slider);
        var changes = 0;
        slider.ValueChanged += _ => changes++;
        gui.SetFocus(slider);

        Send(gui, new GuiInput().Key(GuiKey.Right));
        Assert.Equal(5, slider.Value);
        var input = new GuiInput();
        for (var i = 0; i < 10; i++) input.Key(GuiKey.Left);
        Send(gui, input);
        Assert.Equal(1, slider.Value);
        Assert.Equal(5, changes); // 4 to 5, then down to 1; presses at the end change nothing.
    }

    [Fact]
    public void Checkbox_and_toggle_flip_on_click_and_report_the_new_value()
    {
        var page = new Stack { HorizontalAlign = Align.Start, VerticalAlign = Align.Start, Spacing = 0 };
        var box = page.Add(new Checkbox("Subtitles"));
        var toggle = page.Add(new Toggle("Light"));
        var values = new List<bool>();
        box.ValueChanged += values.Add;
        toggle.ValueChanged += values.Add;
        var gui = GuiLayoutTests.Layout(page);

        Send(gui, new GuiInput().Click(box.Bounds.Center).Click(toggle.Bounds.Center).Click(toggle.Bounds.Center));
        Assert.Equal([true, true, false], values);
        Assert.True(box.Checked);
        Assert.False(toggle.Checked);
    }

    [Fact]
    public void A_modal_dialog_blocks_the_widgets_under_it_and_cancel_closes_it()
    {
        var (gui, button, clicks) = OneButton();
        gui.SetFocus(button);
        var dialog = new Dialog("Sure?");
        var ok = dialog.Buttons.Add(new Button("OK"));
        var closed = 0;
        dialog.Closed += () => closed++;
        gui.ShowModal(dialog);
        Send(gui, new GuiInput());

        Assert.Same(ok, gui.Focused);
        Send(gui, new GuiInput().Click(new Vector2(50, 20)).Key(GuiKey.Next));
        Assert.Equal(0, clicks());
        Assert.Same(ok, gui.Focused); // Tab stays inside the dialog.
        Assert.True(gui.WantsPointer);
        Assert.True(gui.WantsKeyboard);

        Send(gui, new GuiInput().Key(GuiKey.Cancel));
        Assert.Empty(gui.Modals);
        Assert.Equal(1, closed);
        Assert.Same(button, gui.Focused);
        Send(gui, new GuiInput().Click(new Vector2(50, 20)));
        Assert.Equal(1, clicks());
    }

    [Fact]
    public void A_dialog_is_centred_on_the_screen()
    {
        var gui = GuiLayoutTests.Layout(new Stack());
        var dialog = new Dialog("Title") { Width = 300, Height = 200 };
        gui.ShowModal(dialog);
        Send(gui, new GuiInput());
        Assert.Equal(new Rect(250, 200, 300, 200), dialog.Bounds);
    }

    [Fact]
    public void Wheel_scrolls_the_scroll_view_under_the_pointer_even_over_a_child()
    {
        var scroll = new ScrollView { Width = 200, Height = 100, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var list = scroll.Add(new Stack { Spacing = 0 });
        for (var i = 0; i < 10; i++) list.Add(new Button($"B{i}") { Height = 50 });
        var gui = GuiLayoutTests.Layout(scroll);

        Send(gui, new GuiInput().PointerMove(new Vector2(50, 25)).Wheel(-2));
        Assert.Equal(96, scroll.Offset);
    }

    [Fact]
    public void A_tooltip_appears_after_the_pointer_rests()
    {
        var (gui, button, _) = OneButton();
        button.Tooltip = "Confirms";
        // The rest starts in the frame the pointer arrives; the delay is 0.5 s.
        Send(gui, new GuiInput().PointerMove(new Vector2(50, 20)), 0.3f);
        Send(gui, new GuiInput(), 0.3f);
        Assert.Null(gui.ActiveTooltip);
        Send(gui, new GuiInput(), 0.3f);
        Assert.Equal("Confirms", gui.ActiveTooltip);

        var canvas = new RecordingCanvas();
        gui.Draw(canvas);
        Assert.Contains("Confirms", canvas.Texts);
        Send(gui, new GuiInput().PointerMove(new Vector2(500, 500)), 0.3f);
        Assert.Null(gui.ActiveTooltip);
    }
}

public class SelectTests
{
    private static readonly Vector2 Screen = new(800, 600);

    // 120 x 32 at the top left; the list opens 2 below with 4 of padding, rows 32 tall: row i spans y = 38 + 32 i.
    private static (Gui Gui, Select Select, List<int> Changes) Make(Align vertical = Align.Start)
    {
        var select = new Select("A", "B", "C") { Width = 120, HorizontalAlign = Align.Start, VerticalAlign = vertical };
        var changes = new List<int>();
        select.ValueChanged += changes.Add;
        return (GuiLayoutTests.Layout(select), select, changes);
    }

    private static Vector2 Row(int i) => new(60, 38 + 32 * i + 16);

    [Fact]
    public void Clicking_opens_the_list_and_clicking_an_option_selects_it()
    {
        var (gui, select, changes) = Make();
        gui.Update(new GuiInput().Click(new Vector2(60, 16)), Screen, 0);
        Assert.True(select.IsOpen);
        Assert.True(gui.WantsPointer);

        gui.Update(new GuiInput().Click(Row(2)), Screen, 0);
        Assert.False(select.IsOpen);
        Assert.Equal(2, select.SelectedIndex);
        Assert.Equal("C", select.SelectedText);
        Assert.Equal([2], changes);
    }

    [Fact]
    public void Clicking_outside_closes_the_list_without_choosing_or_clicking_through()
    {
        var (gui, select, changes) = Make();
        var behind = new Button("Behind") { Width = 100, Height = 40, HorizontalAlign = Align.End, VerticalAlign = Align.End };
        var clicks = 0;
        behind.Clicked += () => clicks++;
        gui.Root.Add(behind);
        gui.Update(new GuiInput(), Screen, 0);

        gui.Update(new GuiInput().Click(new Vector2(60, 16)), Screen, 0);
        gui.Update(new GuiInput().Click(behind.Bounds.Center), Screen, 0);
        Assert.False(select.IsOpen);
        Assert.Equal(-1, select.SelectedIndex);
        Assert.Empty(changes);
        Assert.Equal(0, clicks);

        // Clicking the select itself while open closes it too, rather than reopening.
        gui.Update(new GuiInput().Click(new Vector2(60, 16)), Screen, 0);
        gui.Update(new GuiInput().Click(new Vector2(60, 16)), Screen, 0);
        Assert.False(select.IsOpen);
    }

    [Fact]
    public void Keyboard_opens_moves_the_highlight_and_picks()
    {
        var (gui, select, changes) = Make();
        select.SelectedIndex = 2;
        gui.SetFocus(select);

        gui.Update(new GuiInput().Key(GuiKey.Accept), Screen, 0);
        Assert.True(select.IsOpen);
        Assert.Equal(2, select.HighlightedIndex);
        gui.Update(new GuiInput().Key(GuiKey.Up).Key(GuiKey.Up).Key(GuiKey.Up).Key(GuiKey.Accept), Screen, 0);
        Assert.False(select.IsOpen);
        Assert.Equal(0, select.SelectedIndex);
        Assert.Equal([0], changes);
        Assert.Same(select, gui.Focused);
    }

    [Fact]
    public void Cancel_closes_the_list_and_keeps_the_choice()
    {
        var (gui, select, changes) = Make();
        select.SelectedIndex = 1;
        gui.SetFocus(select);
        gui.Update(new GuiInput().Key(GuiKey.Space).Key(GuiKey.Down).Key(GuiKey.Cancel), Screen, 0);
        Assert.False(select.IsOpen);
        Assert.Equal(1, select.SelectedIndex);
        Assert.Empty(changes);
        Assert.Same(select, gui.Focused);
    }

    [Fact]
    public void Pointer_hover_moves_the_highlight()
    {
        var (gui, select, _) = Make();
        gui.Update(new GuiInput().Click(new Vector2(60, 16)).PointerMove(Row(1)), Screen, 0);
        Assert.Equal(1, select.HighlightedIndex);
    }

    [Fact]
    public void The_list_opens_upwards_at_the_bottom_of_the_screen()
    {
        var (gui, select, _) = Make(Align.End);
        Assert.Equal(568, select.Bounds.Y);
        gui.Update(new GuiInput().Click(new Vector2(60, 580)), Screen, 0);
        Assert.Equal(new Rect(0, 462, 120, 104), select.PopupBounds);
    }

    [Fact]
    public void A_long_list_scrolls_to_keep_the_highlight_visible()
    {
        var select = new Select([.. Enumerable.Range(0, 20).Select(i => $"Option {i}")]) { MaxVisibleItems = 5, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var gui = GuiLayoutTests.Layout(select);
        gui.SetFocus(select);
        var input = new GuiInput().Key(GuiKey.Accept);
        for (var i = 0; i < 7; i++) input.Key(GuiKey.Down);
        gui.Update(input, Screen, 0);

        // Row 4 of the visible five shows option 7.
        gui.Update(new GuiInput().Click(Row(4) with { X = 20 }), Screen, 0);
        Assert.Equal(7, select.SelectedIndex);
    }
}

public class TextEditingTests
{
    private sealed class FakeClipboard : IClipboard
    {
        public string Text { get; set; } = "";
    }

    private static TextEditState Edit(string text)
    {
        var state = new TextEditState { Text = text };
        return state;
    }

    [Fact]
    public void Typing_inserts_at_the_caret()
    {
        var e = Edit("helo");
        e.MoveTo(3, extend: false);
        e.Insert("l");
        Assert.Equal("hello", e.Text);
        Assert.Equal(4, e.Caret);
    }

    [Fact]
    public void Backspace_and_delete_remove_one_character_and_stop_at_the_ends()
    {
        var e = Edit("abc");
        e.Backspace();
        Assert.Equal("ab", e.Text);
        e.Home(extend: false);
        e.Backspace();
        Assert.Equal("ab", e.Text);
        e.Delete();
        Assert.Equal("b", e.Text);
        Assert.Equal(0, e.Caret);
        e.End(extend: false);
        e.Delete();
        Assert.Equal("b", e.Text);
    }

    [Fact]
    public void Shift_arrows_select_and_typing_replaces_the_selection()
    {
        var e = Edit("hello world");
        e.Home(extend: false);
        for (var i = 0; i < 5; i++) e.MoveRight(extend: true);
        Assert.Equal("hello", e.SelectedText);
        e.Insert("HI");
        Assert.Equal("HI world", e.Text);
        Assert.False(e.HasSelection);
        Assert.Equal(2, e.Caret);
    }

    [Fact]
    public void An_arrow_without_shift_collapses_the_selection_to_its_edge()
    {
        var e = Edit("abcdef");
        e.MoveTo(1, false);
        e.MoveTo(4, true);
        e.MoveLeft(extend: false);
        Assert.Equal(1, e.Caret);
        Assert.False(e.HasSelection);

        e.MoveTo(4, true);
        e.MoveRight(extend: false);
        Assert.Equal(4, e.Caret);
    }

    [Fact]
    public void Backspace_and_delete_remove_the_selection()
    {
        var e = Edit("abcdef");
        e.MoveTo(1, false);
        e.MoveTo(3, true);
        e.Delete();
        Assert.Equal("adef", e.Text);
        e.SelectAll();
        e.Backspace();
        Assert.Equal("", e.Text);
    }

    [Fact]
    public void Copy_cut_and_paste_go_through_the_clipboard()
    {
        var clipboard = new FakeClipboard();
        var e = Edit("one two");
        e.Copy(clipboard);
        Assert.Equal("", clipboard.Text); // Nothing selected: nothing copied.

        e.MoveTo(4, false);
        e.End(extend: true);
        e.Cut(clipboard);
        Assert.Equal("two", clipboard.Text);
        Assert.Equal("one ", e.Text);

        e.Home(false);
        e.Paste(clipboard);
        Assert.Equal("twoone ", e.Text);

        e.SelectAll();
        e.Copy(clipboard);
        Assert.Equal("twoone ", clipboard.Text);
    }

    [Fact]
    public void Max_length_and_control_characters_limit_what_is_inserted()
    {
        var e = new TextEditState { MaxLength = 5 };
        e.Insert("ab\ncd\tefgh");
        Assert.Equal("abcde", e.Text);
        e.MoveTo(1, false);
        e.MoveTo(3, true);
        e.Insert("XYZW");
        Assert.Equal("aXYde", e.Text);
    }

    [Fact]
    public void A_text_input_edits_from_gui_events_and_reports_changes_and_submit()
    {
        var input = new TextInput("hello") { Width = 200, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var clipboard = new FakeClipboard();
        var gui = GuiLayoutTests.Layout(input);
        gui.Clipboard = clipboard;
        var changes = new List<string>();
        var submits = new List<string>();
        input.ValueChanged += changes.Add;
        input.Submitted += submits.Add;

        // Text starts 12 in (the control padding); characters are 8 wide, so x = 12 + 3 * 8 + 1 is nearest caret 3.
        gui.Update(new GuiInput().Click(new Vector2(37, 16)).Text("X").Key(GuiKey.Right).Key(GuiKey.Backspace), Screen, 0);
        Assert.Equal("helXo", input.Text);
        Assert.Equal(["helXlo", "helXo"], changes);

        gui.Update(new GuiInput().Key(GuiKey.Home, shift: true).Key(GuiKey.Copy).Key(GuiKey.End).Key(GuiKey.Paste).Key(GuiKey.Accept), Screen, 0);
        Assert.Equal("helX", clipboard.Text);
        Assert.Equal("helXohelX", input.Text);
        Assert.Equal(["helXohelX"], submits);
    }

    [Fact]
    public void Dragging_in_a_text_input_selects()
    {
        var input = new TextInput("abcdefgh") { Width = 200, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var gui = GuiLayoutTests.Layout(input);
        gui.Update(new GuiInput().PointerDown(new Vector2(12 + 8, 16)).PointerMove(new Vector2(12 + 40, 16)).PointerUp(new Vector2(12 + 40, 16)), Screen, 0);
        Assert.Equal(1, input.SelectionStart);
        Assert.Equal(5, input.SelectionEnd);
    }

    [Fact]
    public void Up_down_and_tab_leave_a_text_input()
    {
        var page = new Stack();
        var field = page.Add(new TextInput());
        var next = page.Add(new Button("Next"));
        var gui = GuiLayoutTests.Layout(page);
        gui.SetFocus(field);
        gui.Update(new GuiInput().Key(GuiKey.Down), Screen, 0);
        Assert.Same(next, gui.Focused);
        gui.SetFocus(field);
        gui.Update(new GuiInput().Text(" ").Key(GuiKey.Space).Key(GuiKey.Next), Screen, 0);
        Assert.Equal(" ", field.Text);
        Assert.Same(next, gui.Focused);
    }

    private static readonly Vector2 Screen = new(800, 600);
}

public class GuiGalleryTests
{
    [Fact]
    public void The_gallery_draws_every_widget_with_balanced_clips_and_switches_theme()
    {
        var gui = new Gui(new MonospaceMetrics());
        gui.Root.Add(GuiGallery.Build(gui));
        gui.Update(new GuiInput(), new Vector2(1280, 720), 0);

        var canvas = new RecordingCanvas();
        gui.Draw(canvas);
        Assert.Equal(0, canvas.ClipDepth);
        Assert.Contains("GUI gallery", canvas.Texts);

        var focusables = FocusNavigation.Focusables(gui.Root);
        Assert.Contains(focusables, w => w is Select);
        Assert.Contains(focusables, w => w is TextInput);
        Assert.Contains(focusables, w => w is Slider);

        var toggle = focusables.OfType<Toggle>().Single();
        gui.SetFocus(toggle);
        gui.Update(new GuiInput().Key(GuiKey.Accept), new Vector2(1280, 720), 0);
        Assert.Equal("Light", gui.Theme.Name);

        var open = focusables.OfType<Button>().Single(b => b.Text.StartsWith("Open dialog"));
        open.Click();
        Assert.Single(gui.Modals);
        gui.Update(new GuiInput(), new Vector2(1280, 720), 0);
        canvas = new RecordingCanvas();
        gui.Draw(canvas);
        Assert.Contains("Quit to menu?", canvas.Texts);
        Assert.Equal(0, canvas.ClipDepth);
    }
}
