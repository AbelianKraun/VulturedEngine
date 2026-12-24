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
    private readonly SkipButton _skip;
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
        _skip = _continue.Add(new SkipButton(this) { HorizontalAlign = Align.End, VerticalAlign = Align.Start, Visible = false });
        _skip.Clicked += () =>
        {
            if (!Conversation.IsHeld) Conversation.Cutscene?.Skip();
        };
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
        _skip.Visible = Conversation.Cutscene is { CanSkip: true, IsSkipping: false };
        if (_skip.Visible) _skip.Text = Conversation.Cutscene!.SkipLabel;
        if (Conversation.Choices != _offered)
        {
            // The same choices in another language keep the one the player was at.
            var at = Conversation.Choices.Select(choice => choice.Source).SequenceEqual(_offered.Select(choice => choice.Source))
                ? Math.Max(0, Choices.Children.ToList().IndexOf(gui.Focused!)) : 0;
            _offered = Conversation.Choices;
            Choices.Clear();
            for (var index = 0; index < _offered.Count; index++) Choices.Add(new ChoiceButton(this, index, _offered[index].Text));
            Choices.Visible = _offered.Count > 0;
            gui.SetFocus(_offered.Count > 0 ? Choices.Children[at] : _continue, _offered.Count > 0 && gui.FocusVisible);
        }
        if (gui.Modals.Count == 0 || gui.Modals[^1] != this) return;
        // The pointer and the keys share one highlight, and a click beside the box does not lose it.
        if (gui.Hovered is ChoiceButton pointed && pointed != _pointed) gui.SetFocus(pointed, visible: false);
        _pointed = gui.Hovered as ChoiceButton;
        if (gui.Focused is null) gui.SetFocus(_offered.Count > 0 ? Choices.Children[0] : _continue, visible: false);
    }

    private ChoiceButton? _pointed;

    private void Advance()
    {
        if (!Conversation.IsHeld) Conversation.Advance();
    }

    internal bool TryChoose(int index)
    {
        if (Conversation.IsHeld || Conversation.State != ConversationState.Choosing || index >= Conversation.Choices.Count) return false;
        Conversation.Choose(index);
        return true;
    }

    /// <summary>The first press goes to the button, so that one press by mistake loses nothing.</summary>
    private void OfferSkip(Gui gui)
    {
        if (_skip.Visible) gui.SetFocus(_skip, visible: true);
    }

    /// <summary>Skips the cutscene that the conversation belongs to.</summary>
    private sealed class SkipButton(DialogueBox box) : Button
    {
        protected internal override bool OnKey(Gui gui, GuiKey key, bool shift)
        {
            if (key == GuiKey.Cancel) Click();
            else if (key is GuiKey.Accept or GuiKey.Space) return base.OnKey(gui, key, shift);
            else if (key is not (GuiKey.Next or GuiKey.Prev)) gui.SetFocus(box._offered.Count > 0 ? box.Choices.Children[0] : box._continue, visible: false);
            return key is not (GuiKey.Next or GuiKey.Prev);
        }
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
            if (inside) box.Advance();
        }

        protected internal override bool OnKey(Gui gui, GuiKey key, bool shift)
        {
            if (key is GuiKey.Accept or GuiKey.Space) box.Advance();
            else if (key == GuiKey.Cancel) box.OfferSkip(gui);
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
                canvas.DrawText(line.Text, at with { X = _lines.Start(gui, line.Text, theme.FontSize, Bounds.X + theme.ControlPadding.Left, Bounds.Right - theme.ControlPadding.Right) }, theme.FontSize, focused ? theme.TextOnAccent : theme.Text);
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
            if (key == GuiKey.Cancel) box.OfferSkip(gui);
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
            var part = text[..count];
            canvas.DrawText(part, at with { X = _lines.Start(gui, part, size, Bounds.X, Bounds.Right) }, size, gui.Fade(Color ?? gui.ActiveTheme.Text, this));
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
    private (string Text, float Size, float Width, IFontMetrics Font, int Version)? _of;

    /// <summary>Each line with the place of its first character in the text, and its width.</summary>
    public List<(string Text, int Start, float Width)> Lines { get; } = [];

    /// <summary>Whether the text begins at the right.</summary>
    public bool RightToLeft { get; private set; }

    /// <summary>Where a line, or its first characters, is drawn between two edges.</summary>
    public float Start(Gui gui, string line, float size, float left, float right) => RightToLeft ? right - gui.MeasureText(line, size).X : left;

    public void Wrap(Gui gui, string text, float size, float width)
    {
        var of = (text, size, width, gui.Font, gui.Font.Version);
        if (_of == of) return;
        _of = of;
        RightToLeft = TextDirection.IsRightToLeft(text);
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
