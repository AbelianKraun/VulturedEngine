using System.Numerics;
using Vultured.Ui;

namespace Vultured;

/// <summary>
/// The ready-made box of a conversation: the speaker's name, the text as it appears and the choices. A click or a tap on
/// it, Enter, Space or a gamepad's A go on; choices are picked with the pointer, the arrow keys, 1 to 9 or a gamepad.
/// Change it in <see cref="Dialogues.BoxBuilt"/>: it follows the theme, and <see cref="Panel.Skin"/>, the labels and the
/// margins can be set.
/// </summary>
public sealed class DialogueBox : Dialog
{
    private readonly ContinueArea _continue;
    private SpokenLine? _line;
    private IReadOnlyList<SpokenChoice> _offered = [];

    internal DialogueBox(Conversation conversation) : base("")
    {
        Conversation = conversation;
        CloseOnCancel = false;
        DimsScreen = false;
        HorizontalAlign = Align.Center;
        VerticalAlign = conversation.Settings.Place == DialogueBoxPlace.Top ? Align.Start : Align.End;
        Margin = new(24);
        Clear();
        _continue = Add(new ContinueArea(this));
        _continue.Add(Column);
        Name = Column.Add(new Label { Style = LabelStyle.Title });
        Text = Column.Add(new TypewriterText());
        Choices = Column.Add(new Stack { Visible = false });
        MaxWidth = conversation.Settings.BoxWidth;
    }

    public Conversation Conversation { get; }
    /// <summary>The widest the box gets, in logical units.</summary>
    public float MaxWidth { get; set; }
    /// <summary>What the box holds, from top to bottom; a game can add widgets of its own.</summary>
    public Stack Column { get; } = new();
    /// <summary>The speaker's name. The box sets its text and colour with each line.</summary>
    public Label Name { get; }
    public TypewriterText Text { get; }
    /// <summary>The buttons of the choices, made anew each time some are offered.</summary>
    public Stack Choices { get; }
    /// <summary>Shows the names in the speakers' colours.</summary>
    public bool ColorNames { get; set; } = true;

    protected override Vector2 MeasureCore(Gui gui, Vector2 available)
    {
        var width = MathF.Min(MaxWidth, available.X);
        return base.MeasureCore(gui, available with { X = width }) with { X = width };
    }

    internal void Refresh(Gui gui)
    {
        if (Conversation.IsOver) return;
        if (Conversation.Line is { } line)
        {
            if (line != _line)
            {
                _line = line;
                Name.Text = line.Speaker;
                Name.Visible = line.Speaker.Length > 0;
                Name.Color = ColorNames && !gui.HighContrast && line.Color != Vector3.One ? new Vector4(line.Color, 1) : null;
                Text.Text = line.Text;
            }
            Text.Shown = Conversation.ShownCharacters;
            Text.ShowsMore = Conversation.State == ConversationState.Speaking && Conversation.IsRevealed && !Conversation.AutoAdvance;
        }
        Text.Visible = Conversation.Line is not null && Conversation.Settings.Presentation == DialoguePresentation.Box;
        Name.Visible = Text.Visible && Name.Text.Length > 0;
        if (Conversation.Choices != _offered)
        {
            _offered = Conversation.Choices;
            Choices.Clear();
            for (var index = 0; index < _offered.Count; index++) Choices.Add(new ChoiceButton(this, index, _offered[index].Text));
            Choices.Visible = _offered.Count > 0;
            gui.SetFocus(_offered.Count > 0 ? Choices.Children[0] : _continue, _offered.Count > 0 && gui.FocusVisible);
        }
        if (gui.Modals.Count == 0 || gui.Modals[^1] != this) return;
        // The pointer and the keys share one highlight, and a click beside the box does not lose it.
        if (gui.Hovered is ChoiceButton pointed && pointed != _pointed) gui.SetFocus(pointed, visible: false);
        _pointed = gui.Hovered as ChoiceButton;
        if (gui.Focused is null) gui.SetFocus(_offered.Count > 0 ? Choices.Children[0] : _continue, visible: false);
    }

    private ChoiceButton? _pointed;

    internal bool TryChoose(int index)
    {
        if (Conversation.State != ConversationState.Choosing || index >= Conversation.Choices.Count) return false;
        Conversation.Choose(index);
        return true;
    }

    /// <summary>The box's whole surface: a press anywhere on it goes on.</summary>
    private sealed class ContinueArea(DialogueBox box) : Panel
    {
        public override bool Focusable => box.Conversation.State == ConversationState.Speaking;
        protected internal override bool HitTestVisible => true;

        // The dialog around it draws the box.
        protected override void DrawBackground(Gui gui, IGuiCanvas canvas) { }

        protected override Vector2 MeasureCore(Gui gui, Vector2 available)
        {
            Padding = default(Thickness);
            return base.MeasureCore(gui, available);
        }

        protected internal override void OnPointerUp(Gui gui, Vector2 position, bool inside)
        {
            if (inside) box.Conversation.Advance();
        }

        protected internal override bool OnKey(Gui gui, GuiKey key, bool shift)
        {
            if (key is GuiKey.Accept or GuiKey.Space) box.Conversation.Advance();
            // Nothing else takes the focus while a line is read.
            return key is not (GuiKey.Next or GuiKey.Prev);
        }
    }

    /// <summary>A choice: its number and a text that wraps.</summary>
    private sealed class ChoiceButton(DialogueBox box, int index, string text) : Button(text)
    {
        private readonly WrappedText _lines = new();

        private string Shown => $"{index + 1}. {Text}";

        protected override Vector2 MeasureCore(Gui gui, Vector2 available)
        {
            var theme = gui.ActiveTheme;
            _lines.Wrap(gui, Shown, theme.FontSize, MathF.Max(1, available.X - theme.ControlPadding.Horizontal));
            return new(available.X, MathF.Max(theme.ControlHeight, _lines.Lines.Count * gui.LineHeight(theme.FontSize) + theme.ControlPadding.Vertical));
        }

        protected internal override void Draw(Gui gui, IGuiCanvas canvas)
        {
            var theme = gui.ActiveTheme;
            var focused = gui.IsFocused(this);
            var fill = gui.IsPressed(this) ? theme.ControlPressed : focused ? theme.Accent : theme.Control;
            if ((Skin ?? theme.ButtonSkin) is { } skin) skin.Draw(canvas, Bounds, fill * skin.Tint);
            else gui.DrawBox(canvas, Bounds, fill, focused ? theme.AccentHover : theme.ControlBorder);
            var height = gui.LineHeight(theme.FontSize);
            var at = new Vector2(Bounds.X + theme.ControlPadding.Left, Bounds.Y + (Bounds.Height - height * _lines.Lines.Count) / 2);
            foreach (var line in _lines.Lines)
            {
                canvas.DrawText(line.Text, at, theme.FontSize, focused ? theme.TextOnAccent : theme.Text);
                at.Y += height;
            }
        }

        protected internal override void OnPointerUp(Gui gui, Vector2 position, bool inside)
        {
            if (inside) box.TryChoose(index);
        }

        protected internal override bool OnKey(Gui gui, GuiKey key, bool shift)
        {
            if (key is GuiKey.Accept or GuiKey.Space) return box.TryChoose(index);
            // Cancel would clear the focus, and there is nothing to go back to.
            return key is GuiKey.Cancel or GuiKey.Left or GuiKey.Right;
        }

        protected internal override void OnText(Gui gui, char character)
        {
            if (character is >= '1' and <= '9') box.TryChoose(character - '1');
        }
    }
}

/// <summary>A text that appears letter by letter. It takes the room of the whole text from the start, so that nothing jumps.</summary>
public sealed class TypewriterText : Widget
{
    private readonly WrappedText _lines = new();

    public string Text { get; set; } = "";
    /// <summary>How many characters are drawn.</summary>
    public int Shown { get; set; } = int.MaxValue;
    /// <summary>Overrides the theme's size; the player's text scale still applies.</summary>
    public float? FontSize { get; set; }
    public Vector4? Color { get; set; }
    /// <summary>The lines it keeps room for, also when the text is shorter.</summary>
    public int MinLines { get; set; } = 2;
    /// <summary>Draws a small mark below the text that says there is more.</summary>
    public bool ShowsMore { get; set; }

    private float Size(Gui gui) => FontSize * gui.TextScale ?? gui.ActiveTheme.FontSize * 1.15f;

    protected override Vector2 MeasureCore(Gui gui, Vector2 available)
    {
        _lines.Wrap(gui, Text, Size(gui), MathF.Max(1, available.X));
        return new(available.X, Math.Max(MinLines, _lines.Lines.Count) * gui.LineHeight(Size(gui)) + gui.ActiveTheme.Spacing);
    }

    protected internal override void Draw(Gui gui, IGuiCanvas canvas)
    {
        var size = Size(gui);
        var at = Bounds.Position;
        foreach (var (text, start, _) in _lines.Lines)
        {
            var count = Math.Min(text.Length, Shown - start);
            if (count <= 0) break;
            // Half of a pair of surrogates is no character.
            if (count < text.Length && char.IsHighSurrogate(text[count - 1])) count--;
            canvas.DrawText(text[..count], at, size, gui.Fade(Color ?? gui.ActiveTheme.Text, this));
            at.Y += gui.LineHeight(size);
        }
        if (!ShowsMore) return;
        var mark = MathF.Round(size * 0.55f);
        for (var row = 0; row < mark / 2; row++)
            canvas.DrawRect(new(Bounds.Right - mark + row, Bounds.Bottom - mark / 2 + row), new(mark - row * 2, 1), gui.ActiveTheme.Accent);
    }
}

/// <summary>The lines of a wrapped text as strings, made again only when the text, the size or the width change.</summary>
internal sealed class WrappedText
{
    private readonly TextBlock _block = new();
    private (string Text, float Size, float Width, IFontMetrics Font)? _of;

    /// <summary>Each line with the place of its first character in the text, and its width.</summary>
    public List<(string Text, int Start, float Width)> Lines { get; } = [];

    public void Wrap(Gui gui, string text, float size, float width)
    {
        if (_of == (text, size, width, gui.Font)) return;
        _of = (text, size, width, gui.Font);
        Lines.Clear();
        var paragraph = 0;
        foreach (var part in text.Split('\n'))
        {
            Add(gui, part.TrimEnd('\r'), paragraph, size, width);
            paragraph += part.Length + 1;
        }
    }

    private void Add(Gui gui, string text, int offset, float size, float width)
    {
        TextLayout.Layout(_block, gui.Font, text, size, width);
        if (_block.Lines.Count <= 1)
        {
            Lines.Add((text, offset, _block.Width));
            return;
        }
        // The layout places every character but the spaces, so counting them finds where its lines begin.
        var places = new List<int>(text.Length);
        for (var index = 0; index < text.Length; index++)
            if (text[index] != ' ' && !char.IsLowSurrogate(text[index])) places.Add(index);
        if (places.Count != _block.Glyphs.Count)
        {
            // Joined letters have fewer glyphs than characters: break between words by measuring them.
            var from = 0;
            for (var space = text.IndexOf(' '); ; space = text.IndexOf(' ', space + 1))
            {
                var end = space < 0 ? text.Length : space;
                if (gui.MeasureText(text[from..end], size).X > width && text.LastIndexOf(' ', end - 1, end - from) is var cut && cut > from)
                {
                    Lines.Add((text[from..cut], offset + from, gui.MeasureText(text[from..cut], size).X));
                    from = cut + 1;
                }
                if (space < 0) break;
            }
            Lines.Add((text[from..], offset + from, gui.MeasureText(text[from..], size).X));
            return;
        }
        foreach (var line in _block.Lines)
        {
            if (line.GlyphCount == 0) continue;
            var (first, last) = (places[line.FirstGlyph], places[line.FirstGlyph + line.GlyphCount - 1]);
            if (char.IsHighSurrogate(text[last])) last++;
            Lines.Add((text[first..(last + 1)], offset + first, line.Width));
        }
    }
}
