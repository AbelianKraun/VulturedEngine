using System.Globalization;
using System.Text;

namespace Vultured;

/// <summary>
/// A condition or a value of a dialogue: numbers, "texts", true, false and variables, with + - * /, comparisons,
/// and, or, not and parentheses. Evaluating never fails: an unknown variable is false and a division by zero gives 0.
/// </summary>
public sealed class DialogueExpression
{
    private delegate DialogueValue Term(Func<string, DialogueValue> read);

    private const int MaxDepth = 64;
    private readonly Term _root;

    private DialogueExpression(string source, Term root, IReadOnlyList<string> variables) => (Source, _root, Variables) = (source, root, variables);

    public string Source { get; }

    /// <summary>The variables it reads, each once.</summary>
    public IReadOnlyList<string> Variables { get; }

    public DialogueValue Evaluate(Func<string, DialogueValue> read) => _root(read);

    /// <exception cref="FormatException">The text is not an expression; the message says why.</exception>
    public static DialogueExpression Parse(string source)
    {
        var parser = new Parser(source);
        var root = parser.Or();
        parser.End();
        return new(source.Trim(), root, parser.Variables);
    }

    public override string ToString() => Source;

    /// <summary>A name that a variable, a speaker, a node or an event can have: letters, digits, _ and ., not starting with a digit.</summary>
    internal static bool IsName(string text) => text.Length > 0 && !char.IsDigit(text[0]) && text[0] != '.' && text.All(IsNamePart);

    private static bool IsNamePart(char character) => char.IsLetterOrDigit(character) || character is '_' or '.';

    private ref struct Parser(string text)
    {
        private readonly string _text = text;
        private int _at;
        private int _depth;
        public List<string> Variables { get; } = [];

        public Term Or()
        {
            if (++_depth > MaxDepth) throw new FormatException("The expression has too many nested parts.");
            var left = And();
            while (Word("or") || Symbol("||"))
            {
                var (first, second) = (left, And());
                left = read => first(read).Flag || second(read).Flag;
            }
            _depth--;
            return left;
        }

        public void End()
        {
            Space();
            if (_at < _text.Length) throw new FormatException($"Did not expect '{_text[_at..]}'.");
        }

        private Term And()
        {
            var left = Not();
            while (Word("and") || Symbol("&&"))
            {
                var (first, second) = (left, Not());
                left = read => first(read).Flag && second(read).Flag;
            }
            return left;
        }

        private Term Not()
        {
            var turns = 0;
            while (Word("not") || Peek("!=") is false && Symbol("!")) turns++;
            var value = Compare();
            if (turns == 0) return value;
            var flip = turns % 2 == 1;
            return read => value(read).Flag != flip;
        }

        private Term Compare()
        {
            var left = Sum();
            foreach (var symbol in (ReadOnlySpan<string>)["==", "!=", "<=", ">=", "<", ">"])
                if (Symbol(symbol))
                {
                    var right = Sum();
                    return symbol switch
                    {
                        "==" => read => left(read) == right(read),
                        "!=" => read => left(read) != right(read),
                        "<=" => read => left(read).Number <= right(read).Number,
                        ">=" => read => left(read).Number >= right(read).Number,
                        "<" => read => left(read).Number < right(read).Number,
                        _ => read => left(read).Number > right(read).Number,
                    };
                }
            Space();
            if (Peek("=")) throw new FormatException("Compare with == instead of =.");
            return left;
        }

        private Term Sum()
        {
            var left = Product();
            while (true)
            {
                var plus = Symbol("+");
                if (!plus && !Symbol("-")) return left;
                var (first, second) = (left, Product());
                left = plus ? read => Add(first(read), second(read)) : read => first(read).Number - second(read).Number;
            }
        }

        private static DialogueValue Add(DialogueValue left, DialogueValue right) =>
            left.Kind == DialogueValueKind.Text || right.Kind == DialogueValueKind.Text ? left.Text + right.Text : left.Number + right.Number;

        private Term Product()
        {
            var left = Unary();
            while (true)
            {
                var times = Symbol("*");
                if (!times && !Symbol("/")) return left;
                var (first, second) = (left, Unary());
                left = times ? read => first(read).Number * second(read).Number
                    : read => second(read).Number is var by && by == 0 ? 0 : first(read).Number / by;
            }
        }

        private Term Unary()
        {
            var negative = false;
            while (Symbol("-")) negative = !negative;
            var value = Primary();
            return negative ? read => -value(read).Number : value;
        }

        private Term Primary()
        {
            Space();
            if (_at >= _text.Length) throw new FormatException("The expression ends too early.");
            if (Symbol("("))
            {
                var inner = Or();
                if (!Symbol(")")) throw new FormatException("A ) is missing.");
                return inner;
            }
            var first = _text[_at];
            if (first == '"') return Constant(Quoted());
            var start = _at;
            if (char.IsAsciiDigit(first) || first == '.')
            {
                while (_at < _text.Length && (char.IsAsciiDigit(_text[_at]) || _text[_at] == '.')) _at++;
                var digits = _text[start.._at];
                return double.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
                    ? Constant(number) : throw new FormatException($"'{digits}' is not a number.");
            }
            while (_at < _text.Length && IsNamePart(_text[_at])) _at++;
            var name = _text[start.._at];
            switch (name)
            {
                case "": throw new FormatException($"Did not expect '{first}'.");
                case "true": return Constant(true);
                case "false": return Constant(false);
                case "and" or "or" or "not": throw new FormatException($"'{name}' needs a value before it.");
            }
            if (!Variables.Contains(name)) Variables.Add(name);
            return read => read(name);
        }

        private static Term Constant(DialogueValue value) => _ => value;

        private string Quoted()
        {
            var text = new StringBuilder();
            for (_at++; _at < _text.Length; _at++)
            {
                if (_text[_at] == '"')
                {
                    _at++;
                    return text.ToString();
                }
                if (_text[_at] == '\\' && _at + 1 < _text.Length) _at++;
                text.Append(_text[_at]);
            }
            throw new FormatException("A text needs a \" at its end.");
        }

        private void Space()
        {
            while (_at < _text.Length && char.IsWhiteSpace(_text[_at])) _at++;
        }

        private readonly bool Peek(string symbol) => string.CompareOrdinal(_text, _at, symbol, 0, symbol.Length) == 0;

        private bool Symbol(string symbol)
        {
            Space();
            if (!Peek(symbol)) return false;
            _at += symbol.Length;
            return true;
        }

        private bool Word(string word)
        {
            Space();
            if (!Peek(word) || _at + word.Length < _text.Length && IsNamePart(_text[_at + word.Length])) return false;
            _at += word.Length;
            return true;
        }
    }
}
