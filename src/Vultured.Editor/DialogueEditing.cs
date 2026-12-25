using System.Numerics;

namespace Vultured.Editor;

/// <summary>Changes to a dialogue as the graph view and the command line make them. Each returns a new dialogue.</summary>
internal static class DialogueEditing
{
    /// <summary>Sizes of the graph, in points at a scale of 1.</summary>
    public const float NodeWidth = 230, HeaderHeight = 24, RowHeight = 18, NodePadding = 6;

    public const string Starter = """
        speaker hero "Hero" #7fc8ff

        :: start
        hero: Hello!
        * Ask something. -> answer
        * Say goodbye. -> end

        :: answer
        hero: Good question.
        -> start

        """;

    public static float HeightOf(DialogueNode node) => HeaderHeight + NodePadding * 2 + Math.Max(1, node.Steps.Count) * RowHeight;

    /// <summary>The scroll that shows a node: the one there is while the node is in view, or the node in the middle.</summary>
    public static Vector2 IntoView(Vector2 scroll, Vector2 view, Vector2 place, Vector2 size)
    {
        var (from, to) = (place + scroll, place + scroll + size);
        return from.X >= 0 && from.Y >= 0 && to.X <= view.X && to.Y <= view.Y ? scroll : (view - size) / 2 - place;
    }

    /// <summary>Whether a box from <paramref name="low"/> to <paramref name="high"/> can be seen.</summary>
    public static bool InView(Vector2 scroll, Vector2 view, Vector2 low, Vector2 high) =>
        high.X + scroll.X >= 0 && high.Y + scroll.Y >= 0 && low.X + scroll.X <= view.X && low.Y + scroll.Y <= view.Y;

    /// <summary>
    /// Where each node stands. Nodes without a place of their own go in columns by the number of links from the first one,
    /// below those that have one.
    /// </summary>
    public static Vector2[] Places(DialogueAsset dialogue)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < dialogue.Nodes.Count; i++) index.TryAdd(dialogue.Nodes[i].Name, i);
        var depth = new int[dialogue.Nodes.Count];
        Array.Fill(depth, -1);
        var last = 0;
        for (var root = 0; root < depth.Length; root++)
        {
            if (depth[root] >= 0) continue;
            // What nothing leads to gets a column of its own at the left.
            depth[root] = 0;
            var pending = new Queue<int>([root]);
            while (pending.TryDequeue(out var from))
                foreach (var (_, target) in DialogueAsset.Links(dialogue.Nodes[from]))
                    if (index.TryGetValue(target, out var to) && depth[to] < 0)
                    {
                        depth[to] = depth[from] + 1;
                        last = Math.Max(last, depth[to]);
                        pending.Enqueue(to);
                    }
        }
        var top = 40f;
        foreach (var node in dialogue.Nodes)
            if (node.Position is { } place) top = MathF.Max(top, place.Y + HeightOf(node) + 40);
        var columns = new float[last + 1];
        Array.Fill(columns, dialogue.Nodes.Any(node => node.Position is not null) ? top : 40);
        var places = new Vector2[depth.Length];
        for (var i = 0; i < places.Length; i++)
        {
            var node = dialogue.Nodes[i];
            if (node.Position is { } place) { places[i] = place; continue; }
            places[i] = new(40 + depth[i] * (NodeWidth + 90), columns[depth[i]]);
            columns[depth[i]] += HeightOf(node) + 30;
        }
        return places;
    }

    /// <summary>The same dialogue with every node placed in columns.</summary>
    public static DialogueAsset Arrange(DialogueAsset dialogue)
    {
        var plain = dialogue with { Nodes = [.. dialogue.Nodes.Select(node => node with { Position = null })] };
        var places = Places(plain);
        return plain with { Nodes = [.. plain.Nodes.Select((node, index) => node with { Position = places[index] })] };
    }

    /// <summary>Moves one node and writes down the places of the others, so that they stay where they were shown.</summary>
    public static DialogueAsset Move(DialogueAsset dialogue, int node, Vector2 place)
    {
        var places = Places(dialogue);
        places[node] = place;
        return dialogue with { Nodes = [.. dialogue.Nodes.Select((each, index) => each with { Position = places[index] })] };
    }

    public static string FreeName(DialogueAsset dialogue, string name)
    {
        var free = name;
        for (var number = 2; free == DialogueAsset.End || dialogue.Node(free) is not null; number++) free = $"{name}_{number}";
        return free;
    }

    public static DialogueAsset AddNode(DialogueAsset dialogue, out string name, Vector2? place = null)
    {
        name = FreeName(dialogue, dialogue.Nodes.Count == 0 ? "start" : "node");
        // Beside a node with a place, those without one would move below it. So they stay where they are shown.
        if (place is not null && Places(dialogue) is var places) dialogue = dialogue with { Nodes = [.. dialogue.Nodes.Select((each, index) => each with { Position = places[index] })] };
        return dialogue with { Nodes = [.. dialogue.Nodes, new(name, []) { Position = place }] };
    }

    /// <summary>Takes a node away. What led to it dangles, and the check says so.</summary>
    public static DialogueAsset RemoveNode(DialogueAsset dialogue, int node) =>
        dialogue with { Nodes = [.. dialogue.Nodes.Where((_, index) => index != node)] };

    /// <summary>Renames a node and every choice and jump that leads to it.</summary>
    /// <exception cref="ArgumentException">The name is not one, or another node has it.</exception>
    public static DialogueAsset Rename(DialogueAsset dialogue, int node, string name)
    {
        var old = dialogue.Nodes[node].Name;
        if (name == old) return dialogue;
        if (name == DialogueAsset.End || !DialogueExpression.IsName(name)) throw new ArgumentException($"'{name}' cannot name a node: use letters, digits, _ and dots, and not '{DialogueAsset.End}'.");
        if (dialogue.Node(name) is not null) throw new ArgumentException($"There is already a node '{name}'.");
        return dialogue with
        {
            Nodes = [.. dialogue.Nodes.Select((each, index) => each with
            {
                Name = index == node ? name : each.Name,
                Steps = [.. each.Steps.Select(step => step switch
                {
                    DialogueChoice choice when choice.Target == old => choice with { Target = name },
                    DialogueJump jump when jump.Target == old => jump with { Target = name },
                    _ => step,
                })],
            })],
        };
    }

    /// <summary>A typed name without the spaces around it.</summary>
    /// <param name="what">What it names, such as "a variable".</param>
    /// <exception cref="ArgumentException">It is not a name.</exception>
    public static string Name(string typed, string what) => DialogueExpression.IsName(typed.Trim()) ? typed.Trim()
        : throw new ArgumentException($"'{typed.Trim()}' cannot name {what}: use letters, digits, _ and dots.");

    /// <exception cref="ArgumentException">The name is not one, or another speaker has it.</exception>
    public static DialogueAsset AddSpeaker(DialogueAsset dialogue, string typed)
    {
        var id = Name(typed, "a speaker");
        if (dialogue.Speaker(id) is not null) throw new ArgumentException($"There is already a speaker '{id}'.");
        return dialogue with { Speakers = [.. dialogue.Speakers, new(id, id)] };
    }

    /// <exception cref="ArgumentException">The name is not one, or another variable has it.</exception>
    public static DialogueAsset AddVariable(DialogueAsset dialogue, string typed)
    {
        var name = Name(typed, "a variable");
        if (dialogue.Variables.Any(each => each.Name == name)) throw new ArgumentException($"There is already a variable '{name}'.");
        return dialogue with { Variables = [.. dialogue.Variables, new(name, 0)] };
    }

    /// <summary>Makes a node the one the conversation starts at.</summary>
    public static DialogueAsset MakeFirst(DialogueAsset dialogue, int node) =>
        dialogue with { Nodes = [dialogue.Nodes[node], .. dialogue.Nodes.Where((_, index) => index != node)] };

    public static DialogueAsset WithSteps(DialogueAsset dialogue, int node, IEnumerable<DialogueStep> steps) =>
        dialogue with { Nodes = [.. dialogue.Nodes.Select((each, index) => index == node ? each with { Steps = [.. steps] } : each)] };

    /// <summary>Changes one step. A node or a step that is gone meanwhile changes nothing.</summary>
    public static DialogueAsset ChangeStep(DialogueAsset dialogue, string node, int step, Func<DialogueStep, DialogueStep> change)
    {
        var at = IndexOf(dialogue, node);
        if (at < 0 || step >= dialogue.Nodes[at].Steps.Count) return dialogue;
        var steps = dialogue.Nodes[at].Steps.ToArray();
        steps[step] = change(steps[step]);
        return WithSteps(dialogue, at, steps);
    }

    public static int IndexOf(DialogueAsset dialogue, string node) => dialogue.Nodes.ToList().FindIndex(each => each.Name == node);

    /// <summary>Leads a choice or a jump of a node to another one; null lets a choice go on below.</summary>
    public static DialogueAsset Link(DialogueAsset dialogue, int node, int step, string? target)
    {
        var steps = dialogue.Nodes[node].Steps.ToArray();
        steps[step] = steps[step] switch
        {
            DialogueChoice choice => choice with { Target = target },
            DialogueJump jump => jump with { Target = target ?? DialogueAsset.End },
            _ => throw new ArgumentException("Only a choice or a jump leads to a node."),
        };
        return WithSteps(dialogue, node, steps);
    }

    /// <summary>A step in one line, as the graph shows it.</summary>
    public static string Describe(DialogueAsset dialogue, DialogueStep step)
    {
        var text = step switch
        {
            DialogueLine line => $"{(line.Speaker is { } id ? dialogue.Speaker(id)?.Name ?? id : "—")}: {line.Text}",
            DialogueChoice choice => $"• {choice.Text}",
            DialogueSet set => $"{set.Variable} = {set.Value}",
            DialogueEvent call => $"do {call.Name} {call.Argument}",
            DialogueJump { If: { } condition } jump => $"if {condition} go to {jump.Target}",
            _ => $"go to {((DialogueJump)step).Target}",
        };
        if (step is not DialogueJump && step.If is { } shown) text = $"[{shown}] {text}";
        return text.ReplaceLineEndings(" ").TrimEnd();
    }

    /// <summary>What the command line shows of a dialogue.</summary>
    public static object Describe(string key, DialogueAsset dialogue, IEnumerable<DialogueProblem> problems) => new
    {
        asset = key,
        speakers = dialogue.Speakers.Select(speaker => new { speaker.Id, speaker.Name, color = DialogueAsset.WriteColor(speaker.Color) }),
        variables = dialogue.Variables.ToDictionary(variable => variable.Name, variable => variable.Value.Literal),
        nodes = dialogue.Nodes.Select(node => new { node.Name, node.Line, steps = node.Steps.Count, leadsTo = DialogueAsset.Links(node).Select(link => link.Target).Distinct() }),
        voices = dialogue.Voices,
        texts = dialogue.Texts().Select(text => new { text.Key, text.Text }),
        problems = problems.Select(problem => new { problem.Line, level = problem.Level.ToString(), problem.Message }),
    };
}
