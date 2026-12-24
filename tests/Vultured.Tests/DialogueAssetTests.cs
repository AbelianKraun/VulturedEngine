using System.Numerics;

namespace Vultured.Tests;

/// <summary>The text form of a dialogue, its expressions and what its check finds.</summary>
public sealed class DialogueAssetTests
{
    private const string Bridge = """
        // A guard who wants money.
        speaker guard "Night guard" #ffcc66
        speaker hero "You"
        var coins = 3
        var met = false
        var name = "stranger"

        :: start @ 40, 60
        guard: Halt, {name}! It costs {coins + 1} coins. [voice: Audio/halt.ogg, shot: Guard close-up, blend: 0.5]
        : The river roars.
        * Pay the toll. -> pay [if: coins >= 3]
        * Turn back.

        // Reached by turning back.
        hero: Another day.
        -> end

        :: pay
        set coins = coins - 3
        set met = true
        do open_gate fast and loud
        if met and coins < 1 -> start
        guard: Through you go. [time: 2, key: guard.thanks]
        """;

    [Fact]
    public void A_hand_written_file_reads_as_written_and_writes_back_the_same()
    {
        var asset = DialogueAsset.Parse(Bridge, "Talk/bridge");
        Assert.Empty(asset.Check());
        Assert.Equal(("Night guard", new Vector3(1, 0.8f, 0.4f)), (asset.Speakers[0].Name, asset.Speakers[0].Color));
        Assert.Equal(new Vector2(40, 60), asset.Nodes[0].Position);
        var first = Assert.IsType<DialogueLine>(asset.Nodes[0].Steps[0]);
        Assert.Equal(("guard", "Audio/halt.ogg", "Guard close-up", 0.5f, 9), (first.Speaker, first.Voice, first.Shot, first.Blend, first.Line));
        Assert.Null(Assert.IsType<DialogueLine>(asset.Nodes[0].Steps[1]).Speaker);
        Assert.Equal(("Pay the toll.", "pay", "coins >= 3"), asset.Nodes[0].Steps[2] is DialogueChoice paid ? (paid.Text, paid.Target, paid.If) : default);
        Assert.Equal("Reached by turning back.", asset.Nodes[0].Steps[4].Comment);
        Assert.Equal(("open_gate", "fast and loud"), asset.Nodes[1].Steps[2] is DialogueEvent call ? (call.Name, call.Argument) : default);

        var text = asset.ToText();
        Assert.Equal(text, DialogueAsset.Parse(text, "Talk/bridge").ToText());
        Assert.Contains("guard: Halt, {name}! It costs {coins + 1} coins. [voice: Audio/halt.ogg, shot: Guard close-up, blend: 0.5]\n", text);
        Assert.Contains("* Pay the toll. -> pay [if: coins >= 3]\n", text);
        Assert.Contains("// Reached by turning back.\nhero: Another day.\n", text);
    }

    [Theory]
    [InlineData("ends with [brackets]")]
    [InlineData("a -> b")]
    [InlineData("two\nlines \\ and a \\n")]
    [InlineData("[note, x: y]")]
    [InlineData("{{not a value}}")]
    public void Texts_with_the_signs_of_the_format_survive(string text)
    {
        foreach (var key in new[] { null, "k, [1]" })
        {
            var asset = new DialogueAsset
            {
                Speakers = [new("a", text)],
                Nodes = [new("start", [new DialogueLine("a", text) { Key = key }, new DialogueChoice(text, "end") { Key = key }, new DialogueChoice(text), new DialogueEvent("e", text)])],
            };
            var again = DialogueAsset.Parse(asset.ToText());
            Assert.Equal(text, again.Speakers[0].Name);
            Assert.Equal((text, key), again.Nodes[0].Steps[0] is DialogueLine line ? (line.Text, line.Key) : default);
            Assert.Equal((text, "end", key), again.Nodes[0].Steps[1] is DialogueChoice choice ? (choice.Text, choice.Target, choice.Key) : default);
            Assert.Equal((text, null), again.Nodes[0].Steps[2] is DialogueChoice open ? (open.Text, open.Target) : default);
            Assert.Equal(text, again.Nodes[0].Steps[3] is DialogueEvent call ? call.Argument : null);
        }
    }

    [Theory]
    [InlineData(":: start\nhello there", 2, "Did not understand")]
    [InlineData("guard: hi", 1, "belongs to no node")]
    [InlineData(":: start\na: hi [voise: x]", 2, "'voise' is not a setting")]
    [InlineData(":: start\n* go -> x [voice: y]", 2, "'voice' does not go")]
    [InlineData(":: start\na: hi [time: soon]", 2, "'soon' is not a number")]
    [InlineData("var coins = ", 1, "ends too early")]
    [InlineData("var coins = other", 1, "cannot read another variable")]
    [InlineData(":: start\n->", 2, "Write where it goes")]
    public void A_line_it_cannot_read_is_named(string text, int line, string message)
    {
        var error = Assert.Throws<InvalidDataException>(() => DialogueAsset.Parse(text, "talk"));
        Assert.Contains($"line {line}: ", error.Message);
        Assert.Contains(message, error.Message);
        DialogueAsset.Read(text, "talk", out var problems);
        Assert.Contains(problems, problem => problem.Line == line);
    }

    [Fact]
    public void The_check_finds_dangling_links_unknown_names_and_broken_expressions_with_their_lines()
    {
        var problems = DialogueAsset.Parse("""
            speaker a "A"
            var x = 1
            :: start
            b: Hello {y}
            * Go -> nowhere
            * Stay -> start [if: x >]
            :: lost
            -> gone
            a: never said
            :: lost
            set x = 2
            """).Check();
        string At(int line, LogLevel level) => Assert.Single(problems, problem => problem.Line == line && problem.Level == level).Message;
        Assert.Contains("'nowhere'", At(5, LogLevel.Error));
        Assert.Contains("Speaker 'b'", At(4, LogLevel.Error));
        Assert.Contains("'y' has no start value", At(4, LogLevel.Warning));
        Assert.Contains("not an expression", At(6, LogLevel.Error));
        Assert.Contains("'gone'", At(8, LogLevel.Error));
        Assert.Contains("Nothing gets here", At(9, LogLevel.Warning));
        Assert.Contains("two nodes called 'lost'", At(10, LogLevel.Error));
        Assert.Contains("only a script or a component", At(7, LogLevel.Info));
        Assert.Contains(new DialogueAsset().Check(), problem => problem.Message.Contains("no nodes"));
    }

    [Theory]
    [InlineData("1 + 2 * 3", "7")]
    [InlineData("(1 + 2) * 3 - -1", "10")]
    [InlineData("coins >= 3 and not met", "true")]
    [InlineData("coins < 3 or name == \"Ann\"", "true")]
    [InlineData("!met && coins != 4", "true")]
    [InlineData("\"Dear \" + name", "Dear Ann")]
    [InlineData("coins / 0", "0")]
    [InlineData("coins / 2", "1.5")]
    [InlineData("0.1 + 0.2", "0.3")]
    [InlineData("nothing", "false")]
    [InlineData("nothing + 1", "1")]
    [InlineData("quest.done == true", "true")]
    public void Expressions_work_like_arithmetic(string source, string expected) =>
        Assert.Equal(expected, DialogueExpression.Parse(source).Evaluate(name => name switch
        {
            "coins" => 3, "name" => "Ann", "quest.done" => true, _ => false,
        }).Text);

    [Theory]
    [InlineData("coins = 3", "==")]
    [InlineData("(1", ")")]
    [InlineData("1 2", "2")]
    [InlineData("and x", "'and'")]
    [InlineData("\"open", "\"")]
    [InlineData("1..2", "not a number")]
    [InlineData("", "too early")]
    public void A_broken_expression_says_what_is_wrong(string source, string message) =>
        Assert.Contains(message, Assert.Throws<FormatException>(() => DialogueExpression.Parse(source)).Message);

    [Fact]
    public void Keys_name_every_text_and_freezing_them_keeps_them_when_lines_move()
    {
        var asset = DialogueAsset.Parse(Bridge, "Talk/bridge");
        Assert.Equal(["Talk/bridge.speaker.guard", "Talk/bridge.speaker.hero", "Talk/bridge.start.1", "Talk/bridge.start.2", "Talk/bridge.start.3",
            "Talk/bridge.start.4", "Talk/bridge.start.5", "guard.thanks"], asset.Texts().Select(text => text.Key));

        var frozen = asset.WithKeys();
        var start = frozen.Nodes[0];
        var moved = frozen with { Nodes = [start with { Steps = [new DialogueLine("hero", "New."), .. start.Steps] }, .. frozen.Nodes.Skip(1)] };
        moved = DialogueAsset.Parse(moved.ToText(), "Talk/bridge");
        Assert.Equal("Another day.", moved.Texts().Single(text => text.Key == "Talk/bridge.start.5").Text);
        // The new line would get the key of the first one, which freezing it avoids.
        Assert.Equal(moved.Texts().Count(), moved.WithKeys().Texts().Select(text => text.Key).Distinct().Count());
    }
}
