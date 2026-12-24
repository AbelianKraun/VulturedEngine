using System.Globalization;

namespace Vultured.Ui;

/// <summary>
/// Single-line text being edited: the text, the caret and the selection. The selection runs from
/// <see cref="Anchor"/> to <see cref="Caret"/>; it is empty when they are equal. No GPU, no font.
/// </summary>
public sealed class TextEditState
{
    private string _text = "";

    public string Text
    {
        get => _text;
        set
        {
            _text = Limit(Clean(value));
            Caret = Anchor = _text.Length;
        }
    }

    /// <summary>Caret position, 0..<c>Text.Length</c>, before the character with that index.</summary>
    public int Caret { get; private set; }

    /// <summary>The end of the selection that stays put while Shift extends it.</summary>
    public int Anchor { get; private set; }

    /// <summary>Longest text accepted; longer input is cut.</summary>
    public int MaxLength { get; set; } = int.MaxValue;

    public bool HasSelection => Caret != Anchor;
    public int SelectionStart => Math.Min(Caret, Anchor);
    public int SelectionEnd => Math.Max(Caret, Anchor);
    public string SelectedText => _text[SelectionStart..SelectionEnd];

    /// <summary>Replaces the selection (or inserts at the caret) with <paramref name="input"/>. Line breaks and control characters are dropped.</summary>
    public void Insert(string input)
    {
        var clean = Clean(input);
        var room = MaxLength - (_text.Length - (SelectionEnd - SelectionStart));
        if (clean.Length > room) clean = clean[..Math.Max(0, room)];
        var start = SelectionStart;
        _text = _text[..start] + clean + _text[SelectionEnd..];
        Caret = Anchor = start + clean.Length;
    }

    /// <summary>Deletes the selection, or the character before the caret, one accent at a time.</summary>
    public void Backspace()
    {
        if (!HasSelection && Caret > 0) Anchor = Caret - (Caret > 1 && char.IsSurrogatePair(_text, Caret - 2) ? 2 : 1);
        Insert("");
    }

    /// <summary>Deletes the selection, or the character after the caret.</summary>
    public void Delete()
    {
        if (!HasSelection && Caret < _text.Length) Anchor = After(Caret);
        Insert("");
    }

    /// <summary>Moves the caret one character, with its accents, in reading order. Without <paramref name="extend"/>, a selection collapses to its edge in that direction.</summary>
    public void MoveLeft(bool extend) =>
        MoveTo(!extend && HasSelection ? SelectionStart : Before(Caret), extend);

    public void MoveRight(bool extend) =>
        MoveTo(!extend && HasSelection ? SelectionEnd : After(Caret), extend);

    public void Home(bool extend) => MoveTo(0, extend);
    public void End(bool extend) => MoveTo(_text.Length, extend);

    /// <summary>Puts the caret at <paramref name="index"/>; with <paramref name="extend"/> the anchor stays, selecting the range between.</summary>
    public void MoveTo(int index, bool extend)
    {
        Caret = Math.Clamp(index, 0, _text.Length);
        if (!extend) Anchor = Caret;
    }

    public void SelectAll()
    {
        Anchor = 0;
        Caret = _text.Length;
    }

    /// <summary>Copies the selection to <paramref name="clipboard"/>; does nothing without a selection.</summary>
    public void Copy(IClipboard clipboard)
    {
        if (HasSelection) clipboard.Text = SelectedText;
    }

    public void Cut(IClipboard clipboard)
    {
        if (!HasSelection) return;
        clipboard.Text = SelectedText;
        Insert("");
    }

    public void Paste(IClipboard clipboard) => Insert(clipboard.Text);

    private int After(int index) => index >= _text.Length ? index : index + StringInfo.GetNextTextElementLength(_text, index);

    private int Before(int index)
    {
        var start = 0;
        for (var next = After(start); next < index; next = After(start)) start = next;
        return start;
    }

    private static string Clean(string text) =>
        text.Any(char.IsControl) ? new string([.. text.Where(c => !char.IsControl(c))]) : text;

    private string Limit(string text) => text.Length > MaxLength ? text[..MaxLength] : text;
}
