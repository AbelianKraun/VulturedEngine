using System.Globalization;

namespace Vultured;

public enum DialogueValueKind { Flag, Number, Text }

/// <summary>A dialogue variable's value: a flag, a number or a text. A bool, an int, a double and a string convert to one.</summary>
public readonly struct DialogueValue : IEquatable<DialogueValue>
{
    private readonly double _number;
    private readonly string? _text;

    private DialogueValue(DialogueValueKind kind, double number, string? text) => (Kind, _number, _text) = (kind, number, text);

    public DialogueValueKind Kind { get; }

    /// <summary>What a condition sees: a flag as it is, a number other than zero and a text with characters.</summary>
    public bool Flag => Kind == DialogueValueKind.Text ? _text is { Length: > 0 } : _number != 0;

    /// <summary>A number as it is, 1 or 0 for a flag, and for a text the number it spells or 0.</summary>
    public double Number => Kind != DialogueValueKind.Text ? _number
        : double.TryParse(_text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : 0;

    /// <summary>What a line shows for it.</summary>
    public string Text => Kind switch
    {
        DialogueValueKind.Text => _text ?? "",
        DialogueValueKind.Flag => _number != 0 ? "true" : "false",
        _ => Math.Round(_number, 6).ToString("0.######", CultureInfo.InvariantCulture),
    };

    public static implicit operator DialogueValue(bool value) => new(DialogueValueKind.Flag, value ? 1 : 0, null);
    public static implicit operator DialogueValue(int value) => new(DialogueValueKind.Number, value, null);
    public static implicit operator DialogueValue(double value) => new(DialogueValueKind.Number, double.IsFinite(value) ? value : 0, null);
    public static implicit operator DialogueValue(string value) => new(DialogueValueKind.Text, 0, value ?? "");

    public bool Equals(DialogueValue other) => Kind == DialogueValueKind.Text || other.Kind == DialogueValueKind.Text
        ? string.Equals(Text, other.Text, StringComparison.Ordinal) : _number == other._number;
    public override bool Equals(object? other) => other is DialogueValue value && Equals(value);
    public override int GetHashCode() => Text.GetHashCode(StringComparison.Ordinal);
    public static bool operator ==(DialogueValue left, DialogueValue right) => left.Equals(right);
    public static bool operator !=(DialogueValue left, DialogueValue right) => !left.Equals(right);

    /// <summary>The value as an expression writes it: a text in quotes, a number in full.</summary>
    public string Literal => Kind switch
    {
        DialogueValueKind.Text => $"\"{Text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"",
        DialogueValueKind.Number => _number.ToString("0.###############", CultureInfo.InvariantCulture),
        _ => Text,
    };

    public override string ToString() => Text;
}
