using System.Globalization;
using System.Numerics;
using System.Text;

namespace Vultured;

public sealed partial record DialogueAsset
{
    /// <summary>Reads a dialogue. What <see cref="Check"/> finds, such as a link to a missing node, does not stop it.</summary>
    /// <exception cref="InvalidDataException">A line is none of the known kinds; the message has its number.</exception>
    public static DialogueAsset Parse(string text, string name = "dialogue")
    {
        var asset = Read(text, name, out var problems);
        return problems.Count == 0 ? asset : throw new InvalidDataException($"{name}: {problems[0]}");
    }

    /// <summary>Reads what it can of a dialogue and lists the lines it could not.</summary>
    public static DialogueAsset Read(string text, string name, out IReadOnlyList<DialogueProblem> problems)
    {
        var reader = new Reader();
        var number = 0;
        foreach (var line in text.TrimStart('\uFEFF').Split('\n'))
        {
            number++;
            try { reader.Take(line.Trim(), number); }
            catch (FormatException error) { reader.Problems.Add(new(number, LogLevel.Error, error.Message)); }
        }
        problems = reader.Problems;
        return reader.Finish(name);
    }

    private sealed class Reader
    {
        private readonly List<DialogueSpeaker> _speakers = [];
        private readonly List<DialogueVariable> _variables = [];
        private readonly List<DialogueNode> _nodes = [];
        private readonly List<string> _comments = [];
        private DialogueNode? _node;
        private List<DialogueStep> _steps = [];

        public List<DialogueProblem> Problems { get; } = [];

        public DialogueAsset Finish(string name)
        {
            CloseNode();
            return new() { Name = name, Speakers = _speakers, Variables = _variables, Nodes = _nodes, Comment = Comment() };
        }

        private void CloseNode()
        {
            if (_node is not null) _nodes.Add(_node with { Steps = _steps });
            _steps = [];
        }

        private string? Comment()
        {
            var comment = _comments.Count == 0 ? null : string.Join('\n', _comments);
            _comments.Clear();
            return comment;
        }

        public void Take(string line, int number)
        {
            if (line.Length == 0) return;
            if (line.StartsWith("//", StringComparison.Ordinal))
            {
                _comments.Add(line[2..].Trim());
                return;
            }
            if (line.StartsWith("::", StringComparison.Ordinal))
            {
                CloseNode();
                var (name, place) = Cut(line[2..], line.LastIndexOf('@') - 2, 1);
                _node = new(name, []) { Position = place is null ? null : ReadPosition(place), Comment = Comment(), Line = number };
                if (name.Length == 0) throw new FormatException("Give the node a name: ':: start'.");
                return;
            }
            if (Statement(line, "speaker") is { } speaker)
            {
                _speakers.Add(ReadSpeaker(speaker) with { Comment = Comment(), Line = number });
                return;
            }
            if (Statement(line, "var") is { } variable)
            {
                var (name, value) = Cut(variable, variable.IndexOf('='), 1);
                if (value is null) throw new FormatException("Give the variable a start value: 'var coins = 3'.");
                var expression = DialogueExpression.Parse(value);
                if (expression.Variables.Count > 0) throw new FormatException($"A start value cannot read another variable. Put a text in quotes: \"{value}\".");
                _variables.Add(new(name, expression.Evaluate(_ => false)) { Comment = Comment(), Line = number });
                return;
            }
            var step = ReadStep(line);
            if (_node is null) throw new FormatException("This step belongs to no node. Put ':: start' above it.");
            _steps.Add(step with { Comment = Comment(), Line = number });
        }

        private static DialogueStep ReadStep(string line)
        {
            if (Statement(line, "if") is { } condition)
            {
                var (when, goal) = Cut(condition, condition.LastIndexOf("->", StringComparison.Ordinal), 2);
                return new DialogueJump(Target(goal)) { If = Needed(when, "Write the condition after 'if'.") };
            }
            // Only the last [...] holds settings, so a text can have brackets of its own.
            var (body, settings) = Settings(line);
            if (line.StartsWith("->", StringComparison.Ordinal))
                return Leave(new DialogueJump(Target(body[2..])) { If = Take(settings, "if") }, settings);
            if (line[0] == '*')
            {
                var arrow = LastArrow(body);
                var (text, goal) = Cut(body[1..], arrow - 1, 2);
                return Leave(new DialogueChoice(Unescape(text), goal is null ? null : Target(goal)) { Key = Take(settings, "key"), If = Take(settings, "if") }, settings);
            }
            if (Statement(body, "set") is { } set)
            {
                var (name, value) = Cut(set, set.IndexOf('='), 1);
                return Leave(new DialogueSet(name, Needed(value, "Write a value: 'set coins = coins - 1'.")) { If = Take(settings, "if") }, settings);
            }
            if (Statement(body, "do") is { } call)
            {
                var (name, argument) = Cut(call, call.IndexOf(' '), 1);
                return Leave(new DialogueEvent(name, Unescape(argument ?? "")) { If = Take(settings, "if") }, settings);
            }
            var colon = body.IndexOf(':');
            var speaker = colon < 0 ? "" : body[..colon].Trim();
            if (colon < 0 || speaker.Length > 0 && !DialogueExpression.IsName(speaker))
                throw new FormatException("Did not understand the line. Write 'speaker: text', '* choice -> node', 'set', 'do', 'if ... -> node' or '-> node'.");
            return Leave(new DialogueLine(speaker.Length == 0 ? null : speaker, Unescape(body[(colon + 1)..].Trim()))
            {
                Voice = Take(settings, "voice"), Shot = Take(settings, "shot"), Blend = Seconds(settings, "blend") ?? 0,
                Key = Take(settings, "key"), Seconds = Seconds(settings, "time"), If = Take(settings, "if"),
            }, settings);
        }

        private static DialogueSpeaker ReadSpeaker(string line)
        {
            var (body, settings) = Settings(line);
            var (id, rest) = Cut(body, body.IndexOf(' '), 1);
            var color = Vector3.One;
            if (rest is not null && rest.LastIndexOf('#') is var hash and >= 0 && ReadColor(rest[hash..]) is { } own) (color, rest) = (own, rest[..hash].TrimEnd());
            var name = rest is { Length: > 0 } ? rest : id;
            if (name.Length > 1 && name[0] == '"' && name[^1] == '"') name = name[1..^1];
            return Leave(new DialogueSpeaker(id, Unescape(name)) { Color = color, Key = Take(settings, "key") }, settings);
        }

        /// <summary>What follows a word that starts a line, or null when the line starts otherwise.</summary>
        private static string? Statement(string line, string word) =>
            line.Length > word.Length && line.StartsWith(word, StringComparison.Ordinal) && char.IsWhiteSpace(line[word.Length]) ? line[word.Length..].Trim() : null;

        private static (string Before, string? After) Cut(string text, int at, int length) =>
            at < 0 ? (text.Trim(), null) : (text[..at].Trim(), text[(at + length)..].Trim());

        private static string Needed(string? text, string message) => text is { Length: > 0 } ? text : throw new FormatException(message);
        private static string Target(string? text) => Needed(text?.Trim(), $"Write where it goes after ->: a node, or '{End}'.");

        private static int LastArrow(string text)
        {
            var at = text.LastIndexOf("->", StringComparison.Ordinal);
            while (at > 0 && Escaped(text, at)) at = text.LastIndexOf("->", at - 1, StringComparison.Ordinal);
            return at;
        }

        private static bool Escaped(string text, int at)
        {
            var slashes = 0;
            while (at - slashes > 0 && text[at - slashes - 1] == '\\') slashes++;
            return slashes % 2 == 1;
        }

        private static (string Body, Dictionary<string, string> Settings) Settings(string line)
        {
            var settings = new Dictionary<string, string>(StringComparer.Ordinal);
            if (line[^1] != ']' || Escaped(line, line.Length - 1)) return (line, settings);
            var open = line.LastIndexOf('[');
            while (open > 0 && Escaped(line, open)) open = line.LastIndexOf('[', open - 1);
            if (open < 0) return (line, settings);
            var start = open + 1;
            for (var at = start; at < line.Length; at++)
            {
                if (at < line.Length - 1 && (line[at] != ',' || Escaped(line, at))) continue;
                var (name, value) = Cut(line[start..at], line[start..at].IndexOf(':'), 1);
                if (value is null || !Names.Contains(name))
                    throw new FormatException($"'{name}' is not a setting. In [...] go {string.Join(", ", Names)}; end the text with \\] to show brackets.");
                if (!settings.TryAdd(name, Unescape(value))) throw new FormatException($"'{name}' is set twice.");
                start = at + 1;
            }
            return (line[..open].Trim(), settings);
        }

        private static readonly string[] Names = ["voice", "shot", "blend", "time", "key", "if"];

        private static string? Take(Dictionary<string, string> settings, string name) =>
            settings.Remove(name, out var value) && value.Length > 0 ? value : null;

        private static float? Seconds(Dictionary<string, string> settings, string name) => Take(settings, name) is not { } text ? null
            : float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0 && float.IsFinite(seconds) ? seconds
            : throw new FormatException($"'{text}' is not a number of seconds for '{name}'.");

        /// <summary>Refuses the settings that this kind of line does not have.</summary>
        private static T Leave<T>(T element, Dictionary<string, string> settings) =>
            settings.Count == 0 ? element : throw new FormatException($"'{settings.Keys.First()}' does not go on this kind of line.");

        private static Vector2 ReadPosition(string text)
        {
            var parts = text.Split(',');
            return parts.Length == 2 && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && float.IsFinite(x) && float.IsFinite(y)
                ? new(x, y) : throw new FormatException("Write the place in the graph as '@ 40, 60'.");
        }
    }

    /// <summary>A colour written as #rrggbb, or null.</summary>
    internal static Vector3? ReadColor(string text) =>
        text.Length == 7 && text[0] == '#' && int.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb)
            ? new Vector3(rgb >> 16 & 255, rgb >> 8 & 255, rgb & 255) / 255 : null;

    internal static string WriteColor(Vector3 color)
    {
        var bytes = Vector3.Clamp(color, Vector3.Zero, Vector3.One) * 255;
        return $"#{(int)MathF.Round(bytes.X):x2}{(int)MathF.Round(bytes.Y):x2}{(int)MathF.Round(bytes.Z):x2}";
    }

    private static string Unescape(string text)
    {
        if (!text.Contains('\\', StringComparison.Ordinal)) return text;
        var result = new StringBuilder(text.Length);
        for (var at = 0; at < text.Length; at++)
        {
            if (text[at] == '\\' && at + 1 < text.Length) result.Append(text[++at] == 'n' ? '\n' : text[at]);
            else result.Append(text[at]);
        }
        return result.ToString();
    }

    private static string Escape(string text) => text.Trim().Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\r", "", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    /// <summary>A value as it stands inside [...].</summary>
    internal static string EscapeSetting(string text) => Escape(text).Replace(",", "\\,", StringComparison.Ordinal)
        .Replace("[", "\\[", StringComparison.Ordinal).Replace("]", "\\]", StringComparison.Ordinal);

    /// <summary>The file: reading it again gives the same dialogue.</summary>
    public string ToText()
    {
        var text = new StringBuilder();
        void Comments(string? comment, string indent = "")
        {
            foreach (var line in comment?.Split('\n') ?? []) text.Append(indent).Append("// ").Append(line).Append('\n');
        }

        foreach (var speaker in Speakers)
        {
            Comments(speaker.Comment);
            text.Append("speaker ").Append(speaker.Id).Append(" \"").Append(Escape(speaker.Name)).Append('"');
            if (speaker.Color != Vector3.One) text.Append(' ').Append(WriteColor(speaker.Color));
            Settings(("key", speaker.Key));
            text.Append('\n');
        }
        foreach (var variable in Variables)
        {
            Comments(variable.Comment);
            text.Append("var ").Append(variable.Name).Append(" = ").Append(variable.Value.Literal).Append('\n');
        }
        foreach (var node in Nodes)
        {
            if (text.Length > 0) text.Append('\n');
            Comments(node.Comment);
            text.Append(":: ").Append(node.Name);
            if (node.Position is { } place) text.Append(CultureInfo.InvariantCulture, $" @ {MathF.Round(place.X):0}, {MathF.Round(place.Y):0}");
            text.Append('\n');
            foreach (var step in node.Steps)
            {
                Comments(step.Comment);
                Write(step);
                text.Append('\n');
            }
        }
        if (Comment is not null)
        {
            if (text.Length > 0) text.Append('\n');
            Comments(Comment);
        }
        return text.ToString();

        void Write(DialogueStep step)
        {
            switch (step)
            {
                case DialogueLine line:
                    text.Append(line.Speaker).Append(": ").Append(Escape(line.Text));
                    Settings(("voice", line.Voice), ("shot", line.Shot), ("blend", line.Blend > 0 ? Number(line.Blend) : null),
                        ("time", line.Seconds is { } seconds ? Number(seconds) : null), ("key", line.Key), ("if", line.If));
                    break;
                case DialogueChoice choice:
                    text.Append("* ").Append(Escape(choice.Text).Replace("->", "\\->", StringComparison.Ordinal));
                    if (choice.Target is not null) text.Append(" -> ").Append(choice.Target);
                    Settings(("key", choice.Key), ("if", choice.If));
                    break;
                case DialogueSet set:
                    text.Append("set ").Append(set.Variable).Append(" = ").Append(set.Value);
                    Settings(("if", set.If));
                    break;
                case DialogueEvent call:
                    text.Append("do ").Append(call.Name);
                    if (call.Argument.Length > 0) text.Append(' ').Append(Escape(call.Argument));
                    Settings(("if", call.If));
                    break;
                case DialogueJump { If: { } condition } jump: text.Append("if ").Append(condition).Append(" -> ").Append(jump.Target); break;
                case DialogueJump jump: text.Append("-> ").Append(jump.Target); break;
            }
        }

        void Settings(params (string Name, string? Value)[] settings)
        {
            var written = settings.Where(setting => setting.Value is { Length: > 0 })
                .Select(setting => $"{setting.Name}: {EscapeSetting(setting.Value!)}").ToArray();
            if (written.Length > 0) text.Append(" [").AppendJoin(", ", written).Append(']');
            // A text that ends with a bracket would read as settings.
            else if (text[^1] == ']') text.Insert(text.Length - 1, '\\');
        }

        static string Number(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
