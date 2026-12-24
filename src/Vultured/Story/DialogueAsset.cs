using System.Numerics;

namespace Vultured;

/// <summary>Someone who talks: what the lines call them, the name the player reads and the colour it has.</summary>
public sealed record DialogueSpeaker(string Id, string Name)
{
    /// <summary>sRGB 0..1.</summary>
    public Vector3 Color { get; init; } = Vector3.One;
    /// <summary>The name's key in the translations; null uses one made from the file and the ID.</summary>
    public string? Key { get; init; }
    public string? Comment { get; init; }
    public int Line { get; init; }
}

/// <summary>A variable and the value it has until something sets it.</summary>
public sealed record DialogueVariable(string Name, DialogueValue Value)
{
    public string? Comment { get; init; }
    public int Line { get; init; }
}

/// <summary>One step of a node. They run from top to bottom.</summary>
public abstract record DialogueStep
{
    /// <summary>A <see cref="DialogueExpression"/>; the step is left out while it is false.</summary>
    public string? If { get; init; }
    /// <summary>The // lines above the step, which the game ignores.</summary>
    public string? Comment { get; init; }
    /// <summary>The line of the text file it was read from, or 0.</summary>
    public int Line { get; init; }
}

/// <summary>Something said. <c>{expressions}</c> in the text show their values, and {{ a brace.</summary>
/// <param name="Speaker">The ID of a <see cref="DialogueSpeaker"/>; null for a narrator.</param>
public sealed record DialogueLine(string? Speaker, string Text) : DialogueStep
{
    /// <summary>The line's key in the translations; null uses one made from the file, the node and the line's place.</summary>
    public string? Key { get; init; }
    /// <summary>The project path of the recording.</summary>
    public string? Voice { get; init; }
    /// <summary>The name of the node with the Virtual camera to show, or <c>none</c> for the game's own.</summary>
    public string? Shot { get; init; }
    /// <summary>Seconds to blend to <see cref="Shot"/>; zero cuts.</summary>
    public float Blend { get; init; }
    /// <summary>How long the line stays when nobody has to press a button; null uses the voice, or the time it takes to read.</summary>
    public float? Seconds { get; init; }
}

/// <summary>An answer the player can pick. Choices that follow one another are offered together.</summary>
/// <param name="Target">The node it leads to; null goes on below the choices.</param>
public sealed record DialogueChoice(string Text, string? Target = null) : DialogueStep
{
    public string? Key { get; init; }
}

/// <summary>Sets <paramref name="Variable"/> to the value of an expression.</summary>
public sealed record DialogueSet(string Variable, string Value) : DialogueStep;

/// <summary>Goes on in another node, or ends the conversation at <see cref="DialogueAsset.End"/>.</summary>
public sealed record DialogueJump(string Target) : DialogueStep;

/// <summary>Calls the game: <see cref="Behaviour.OnStoryEvent"/> and <see cref="Dialogues.EventRaised"/>.</summary>
public sealed record DialogueEvent(string Name, string Argument = "") : DialogueStep;

/// <summary>A named list of steps. After the last one the conversation ends.</summary>
public sealed record DialogueNode(string Name, IReadOnlyList<DialogueStep> Steps)
{
    /// <summary>Where the editor's graph view shows it; null is placed by the view.</summary>
    public Vector2? Position { get; init; }
    public string? Comment { get; init; }
    public int Line { get; init; }
}

/// <param name="Line">The line of the text file, or 0 for the whole dialogue.</param>
/// <param name="Level">Error breaks the conversation, Warning is a likely mistake, Info is only worth knowing.</param>
public readonly record struct DialogueProblem(int Line, LogLevel Level, string Message)
{
    public override string ToString() => Line > 0 ? $"line {Line}: {Message}" : Message;
}

/// <summary>A line that can be translated: its key and the text to show without a translation.</summary>
public readonly record struct DialogueText(string Key, string Text, int Line);

/// <summary>
/// A conversation: speakers, variables and a graph of nodes with lines, choices, conditions and actions. It is kept as a
/// text file with the extension .dialogue; see docs/DIALOGUE.md for how to write one.
/// </summary>
public sealed partial record DialogueAsset
{
    public const string Extension = ".dialogue";
    /// <summary>The target that ends the conversation. No node can have this name.</summary>
    public const string End = "end";

    private readonly Dictionary<string, DialogueExpression?> _expressions;
    private Dictionary<object, string>? _keys;

    /// <summary>The first part of the keys of its texts: the file's path without the extension.</summary>
    public string Name { get; init; } = "dialogue";
    public IReadOnlyList<DialogueSpeaker> Speakers { get; init; } = [];
    public IReadOnlyList<DialogueVariable> Variables { get; init; } = [];
    /// <summary>The conversation starts at the first one.</summary>
    public IReadOnlyList<DialogueNode> Nodes { get; init; } = [];
    /// <summary>Comments below the last step.</summary>
    public string? Comment { get; init; }

    public DialogueAsset() => _expressions = new(StringComparer.Ordinal);

    /// <summary>A copy forgets the keys and expressions this one has looked up, since the copy may have other texts.</summary>
    private DialogueAsset(DialogueAsset other) =>
        (Name, Speakers, Variables, Nodes, Comment, _expressions) = (other.Name, other.Speakers, other.Variables, other.Nodes, other.Comment, new(StringComparer.Ordinal));

    public DialogueNode? Node(string name) => Nodes.FirstOrDefault(node => node.Name == name);
    public DialogueSpeaker? Speaker(string? id) => id is null ? null : Speakers.FirstOrDefault(speaker => speaker.Id == id);

    /// <summary>The recordings the lines play, each once.</summary>
    public IEnumerable<string> Voices => Nodes.SelectMany(node => node.Steps).OfType<DialogueLine>().Select(line => line.Voice).OfType<string>().Distinct();

    /// <summary>The nodes a node leads to by a choice or a jump, with the step that does it.</summary>
    public static IEnumerable<(DialogueStep Step, string Target)> Links(DialogueNode node)
    {
        foreach (var step in node.Steps)
            if (step is DialogueChoice { Target: { } choice }) yield return (step, choice);
            else if (step is DialogueJump jump) yield return (step, jump.Target);
    }

    /// <summary>Every text the player reads, with its key, in the order of the file.</summary>
    public IEnumerable<DialogueText> Texts()
    {
        foreach (var speaker in Speakers) yield return new(speaker.Key ?? $"{Name}.speaker.{speaker.Id}", speaker.Name, speaker.Line);
        foreach (var (step, key) in Keyed())
            yield return new(key, step is DialogueLine line ? line.Text : ((DialogueChoice)step).Text, step.Line);
    }

    private IEnumerable<(DialogueStep Step, string Key)> Keyed()
    {
        foreach (var node in Nodes)
        {
            var number = 0;
            foreach (var step in node.Steps)
            {
                if (step is not (DialogueLine or DialogueChoice)) continue;
                number++;
                yield return (step, (step is DialogueLine line ? line.Key : ((DialogueChoice)step).Key) ?? $"{Name}.{node.Name}.{number}");
            }
        }
    }

    /// <summary>The key under which the texts of <paramref name="step"/> are translated.</summary>
    public string KeyOf(DialogueStep step)
    {
        if (_keys is null)
        {
            _keys = new(ReferenceEqualityComparer.Instance);
            foreach (var (keyed, key) in Keyed()) _keys[keyed] = key;
        }
        return _keys.GetValueOrDefault(step) ?? $"{Name}.unknown";
    }

    public string KeyOf(DialogueSpeaker speaker) => speaker.Key ?? $"{Name}.speaker.{speaker.Id}";

    /// <summary>The same dialogue with every key written down, so that moving a line does not lose its translations.</summary>
    public DialogueAsset WithKeys()
    {
        var used = Texts().GroupBy(text => text.Key).ToDictionary(group => group.Key, _ => false, StringComparer.Ordinal);
        string Unique(string key)
        {
            var name = key;
            for (var number = 2; used.TryGetValue(name, out var taken) && taken; number++) name = $"{key}_{number}";
            used[name] = true;
            return name;
        }
        // Keys someone wrote stay theirs, also when a made-up one before them is the same.
        foreach (var speaker in Speakers) if (speaker.Key is { } key) used[key] = true;
        foreach (var step in Nodes.SelectMany(node => node.Steps))
            if ((step as DialogueLine)?.Key is { } line) used[line] = true;
            else if ((step as DialogueChoice)?.Key is { } choice) used[choice] = true;
        return this with
        {
            Speakers = [.. Speakers.Select(speaker => speaker.Key is null ? speaker with { Key = Unique(KeyOf(speaker)) } : speaker)],
            Nodes = [.. Nodes.Select(node => node with
            {
                Steps = [.. node.Steps.Select(step => step switch
                {
                    DialogueLine { Key: null } line => line with { Key = Unique(KeyOf(line)) },
                    DialogueChoice { Key: null } choice => choice with { Key = Unique(KeyOf(choice)) },
                    _ => step,
                })],
            })],
        };
    }

    /// <summary>The value of an expression of this dialogue; one that cannot be read counts as false.</summary>
    internal DialogueValue Evaluate(string source, Func<string, DialogueValue> read)
    {
        if (!_expressions.TryGetValue(source, out var expression))
        {
            try { expression = DialogueExpression.Parse(source); }
            catch (FormatException error) { Log.Warning($"{Name}: '{source}' is not an expression. {error.Message}"); }
            _expressions[source] = expression;
        }
        return expression?.Evaluate(read) ?? false;
    }

    internal bool Holds(DialogueStep step, Func<string, DialogueValue> read) => step.If is null || Evaluate(step.If, read).Flag;

    /// <summary>The text with the values of its <c>{expressions}</c>.</summary>
    internal string Fill(string text, Func<string, DialogueValue> read)
    {
        if (!text.Contains('{', StringComparison.Ordinal) && !text.Contains('}', StringComparison.Ordinal)) return text;
        var result = new System.Text.StringBuilder(text.Length + 16);
        foreach (var (part, isExpression) in Parts(text)) result.Append(isExpression ? Evaluate(part, read).Text : part);
        return result.ToString();
    }

    /// <summary>The plain parts of a text and the expressions in its braces. A brace that nothing closes stays as it is.</summary>
    private static IEnumerable<(string Part, bool IsExpression)> Parts(string text)
    {
        var plain = new System.Text.StringBuilder();
        for (var at = 0; at < text.Length; at++)
        {
            var letter = text[at];
            var twice = at + 1 < text.Length && text[at + 1] == letter;
            if (letter is '{' or '}' && twice) at++;
            else if (letter == '{' && text.IndexOf('}', at) is var close and > 0)
            {
                if (plain.Length > 0) yield return (plain.ToString(), false);
                plain.Clear();
                yield return (text[(at + 1)..close], true);
                at = close;
                continue;
            }
            plain.Append(letter);
        }
        if (plain.Length > 0) yield return (plain.ToString(), false);
    }

    /// <summary>What is wrong with the conversation: links to nodes that do not exist, unknown speakers and variables, and broken expressions.</summary>
    public IReadOnlyList<DialogueProblem> Check()
    {
        var problems = new List<DialogueProblem>();
        void Error(int line, string message) => problems.Add(new(line, LogLevel.Error, message));
        void Warn(int line, string message) => problems.Add(new(line, LogLevel.Warning, message));

        if (Nodes.Count == 0) Error(0, "The dialogue has no nodes. Start one with ':: start'.");
        var nodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in Nodes)
        {
            if (node.Name == End) Error(node.Line, $"A node cannot be called '{End}': that target ends the conversation.");
            else if (!DialogueExpression.IsName(node.Name)) Error(node.Line, $"'{node.Name}' is not a node name: use letters, digits, _ and dots.");
            if (!nodes.Add(node.Name)) Error(node.Line, $"There are two nodes called '{node.Name}'.");
            if (node.Steps.Count == 0) Warn(node.Line, $"Node '{node.Name}' is empty.");
        }
        var speakers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var speaker in Speakers)
        {
            if (!DialogueExpression.IsName(speaker.Id)) Error(speaker.Line, $"'{speaker.Id}' is not a speaker ID: use letters, digits, _ and dots.");
            if (!speakers.Add(speaker.Id)) Error(speaker.Line, $"There are two speakers called '{speaker.Id}'.");
        }
        var variables = new HashSet<string>(StringComparer.Ordinal);
        foreach (var variable in Variables)
        {
            if (!DialogueExpression.IsName(variable.Name)) Error(variable.Line, $"'{variable.Name}' is not a variable name: use letters, digits, _ and dots.");
            if (!variables.Add(variable.Name)) Error(variable.Line, $"There are two variables called '{variable.Name}'.");
        }

        void Expression(int line, string source)
        {
            try
            {
                foreach (var name in DialogueExpression.Parse(source).Variables)
                    if (!variables.Contains(name)) Warn(line, $"Variable '{name}' has no start value. Declare it with 'var {name} = 0'.");
            }
            catch (FormatException error) { Error(line, $"'{source}' is not an expression. {error.Message}"); }
        }

        void Text(int line, string text)
        {
            foreach (var (part, isExpression) in Parts(text))
                if (isExpression) Expression(line, part);
        }

        var reached = new HashSet<string>(StringComparer.Ordinal);
        if (Nodes.Count > 0) reached.Add(Nodes[0].Name);
        var keys = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var text in Texts())
            if (!keys.TryAdd(text.Key, text.Line)) Warn(text.Line, $"The key '{text.Key}' is also used on line {keys[text.Key]}.");
        foreach (var node in Nodes)
        {
            foreach (var (step, target) in Links(node))
            {
                if (target != End && !nodes.Contains(target)) Error(step.Line, $"There is no node '{target}' to go to.");
                if (target != node.Name) reached.Add(target);
            }
            var over = false;
            foreach (var step in node.Steps)
            {
                if (over)
                {
                    Warn(step.Line, "Nothing gets here: the step above always goes elsewhere.");
                    break;
                }
                over = step is DialogueJump { If: null };
                if (step.If is { } condition) Expression(step.Line, condition);
                switch (step)
                {
                    case DialogueLine line:
                        if (line.Speaker is { } speaker && !speakers.Contains(speaker))
                            Error(line.Line, $"Speaker '{speaker}' is not declared. Add 'speaker {speaker} \"Name\"' at the top.");
                        if (!(line.Blend >= 0) || !float.IsFinite(line.Blend) || line.Seconds is { } seconds && (!(seconds >= 0) || !float.IsFinite(seconds)))
                            Error(line.Line, "Blend and time must be zero or a positive number of seconds.");
                        Text(line.Line, line.Text);
                        break;
                    case DialogueChoice choice: Text(choice.Line, choice.Text); break;
                    case DialogueSet set:
                        Expression(set.Line, set.Value);
                        if (!DialogueExpression.IsName(set.Variable)) Error(set.Line, $"'{set.Variable}' is not a variable name: use letters, digits, _ and dots.");
                        else if (!variables.Contains(set.Variable)) Warn(set.Line, $"Variable '{set.Variable}' has no start value. Declare it with 'var {set.Variable} = 0'.");
                        break;
                    case DialogueEvent called when !DialogueExpression.IsName(called.Name):
                        Error(called.Line, $"'{called.Name}' is not an event name: use letters, digits, _ and dots.");
                        break;
                }
            }
        }
        foreach (var node in Nodes)
            if (!reached.Contains(node.Name))
                problems.Add(new(node.Line, LogLevel.Info, $"No choice or jump leads to node '{node.Name}': only a script or a component can start it."));
        return problems;
    }
}
