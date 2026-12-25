using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Vultured.Logic;

/// <summary>Does nothing for a time.</summary>
[LogicNode("Wait", "Flow", Description = "Succeeds after a time.")]
public sealed class Wait : LogicTask
{
    [Range(0, 60)] public float Seconds = 1;
    [Range(0, 60), Tooltip("Up to this many seconds more or less, drawn anew each time. The same scene draws the same times.")]
    public float Spread;

    private double _until;
    private Random? _random;

    public override void Enter()
    {
        var seconds = Seconds;
        // Drawn from the node's name, so that a replayed game waits as long as the first time and two guards do not wait in step.
        if (Spread > 0) seconds += ((_random ??= new(Seed(Node.Name))).NextSingle() * 2 - 1) * Spread;
        _until = Runner.Seconds + Math.Max(0, seconds);
    }

    public override LogicStatus Update(Time time) => Runner.Seconds >= _until - 1e-4 ? LogicStatus.Succeeded : LogicStatus.Running;

    public override void Save(SaveSection state) => state.Set("left", _until - Runner.Seconds);
    public override void Load(SaveSection state) => _until = Runner.Seconds + state.Get("left", 0.0);

    private static int Seed(string name)
    {
        var seed = 17;
        foreach (var letter in name) seed = unchecked(seed * 31 + letter);
        return seed;
    }
}

/// <summary>Turns the node about the vertical until it faces a point or a node.</summary>
[LogicNode("Look at", "Movement", Description = "Turns to face a point or a node.")]
public sealed class LookAt : LogicTask
{
    [BlackboardKey(BlackboardType.Vector, BlackboardType.Node), Tooltip("The blackboard value with the point or the node to face. Empty uses Point.")]
    public string Target = "";
    [Tooltip("What to face without a Target, in world space.")]
    public Vector3 Point;
    [Range(0.1, 40), Tooltip("How quickly it turns; 12 is that of a Nav agent.")]
    public float TurnSpeed = 8;
    [Tooltip("Goes on facing the target until something else breaks the task off.")]
    public bool Keep;

    public override LogicStatus Update(Time time)
    {
        var target = Point;
        if (Target.Length > 0 && !Blackboard.TryGetPosition(Target, out target)) return LogicStatus.Failed;
        var left = MoveTo.Face(Node, target - Node.WorldMatrix.Translation, TurnSpeed, time.Delta);
        return !Keep && left < 0.035f ? LogicStatus.Succeeded : LogicStatus.Running;
    }
}

/// <summary>Plays a clip, a blend space or a state of the Animator on the node or on the model below it.</summary>
[LogicNode("Play animation", "Animation", Description = "Plays a clip or a blend space of the Animator.")]
public sealed class PlayAnimation : LogicTask
{
    [Tooltip("The name of the clip or the blend space.")]
    public string Motion = "";
    [Range(0, 5), Tooltip("Seconds of the crossfade.")]
    public float Fade = 0.2f;
    public bool Loop;
    [Tooltip("Ends with the clip. Otherwise the task succeeds at once and the clip plays on.")]
    public bool WaitForEnd = true;

    private Animator? _animator;

    public override void Enter()
    {
        _animator = AnimatorOf(App, Node);
        if (_animator is null)
        {
            App.Problems.Report($"{Runner.Graph}: Play animation finds no Animator on the node or below it.", Node);
            return;
        }
        try
        {
            _animator.Play(Motion, Fade);
            _animator.Loop = Loop;
            _animator.Playing = true;
        }
        catch (Exception error) when (error is ArgumentException or KeyNotFoundException or InvalidOperationException)
        {
            App.Problems.Report($"{Runner.Graph}: Play animation cannot play '{Motion}'. {error.Message}", Node);
            _animator = null;
        }
    }

    public override LogicStatus Update(Time time) =>
        _animator is null ? LogicStatus.Failed : !WaitForEnd || _animator.Base.Finished ? LogicStatus.Succeeded : LogicStatus.Running;

    public override void Load(SaveSection state)
    {
        // The clip of the character is not part of a save, so it begins again.
        Enter();
    }

    internal static Animator? AnimatorOf(AppServices app, Node node)
    {
        if (app.GetAnimator(node) is { } animator) return animator;
        for (var index = 0; index < node.Children.Count; index++)
            if (AnimatorOf(app, node.Children[index]) is { } below) return below;
        return null;
    }
}

/// <summary>Sets a parameter that the animator controller or a blend space of the node's Animator reads.</summary>
[LogicNode("Set animator parameter", "Animation", Description = "Sets a number, a bool or a trigger of the Animator.")]
public sealed class SetAnimatorParameter : LogicTask
{
    public string Parameter = "";
    [Tooltip("The number, or 1 and 0 for a bool. A trigger is set by anything but 0.")]
    public float Value = 1;
    [BlackboardKey(BlackboardType.Bool, BlackboardType.Int, BlackboardType.Float), Tooltip("Takes the value from the blackboard instead.")]
    public string From = "";

    public override LogicStatus Update(Time time)
    {
        if (PlayAnimation.AnimatorOf(App, Node) is not { } animator) return LogicStatus.Failed;
        var value = From.Length == 0 ? Value
            : Blackboard.TypeOf(From) == BlackboardType.Bool ? Blackboard.Get<bool>(From) ? 1 : 0 : Blackboard.Get<float>(From);
        if (animator.ParameterKind(Parameter) != AnimatorParameterKind.Trigger) animator.SetFloat(Parameter, value);
        else if (value != 0) animator.SetTrigger(Parameter);
        else animator.ResetTrigger(Parameter);
        return LogicStatus.Succeeded;
    }
}

/// <summary>Plays a sound once.</summary>
[LogicNode("Play sound", "Sound", Description = "Plays a sound once, where the node is or without a place.")]
public sealed class PlaySound : LogicTask
{
    [Asset(AssetKind.Audio)] public string Sound = "";
    [Range(0, 4)] public float Volume = 1;
    [Tooltip("Heard from where the node is, and quieter further away.")]
    public bool AtNode = true;
    public string Bus = AudioMixer.SfxBus;
    [Tooltip("Ends with the sound. Otherwise the task succeeds at once and the sound plays on.")]
    public bool WaitForEnd;

    private AudioSource? _source;
    private bool _failed;

    public override void Enter()
    {
        if (_failed) return;
        try
        {
            _source ??= new(App.Audio, App.SceneAudio!.Load(Sound));
            (_source.Gain, _source.Bus, _source.Position) = (Volume, Bus, AtNode ? Node.WorldMatrix.Translation : null);
            _source.Play();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or KeyNotFoundException or UnauthorizedAccessException)
        {
            _failed = true;
            App.Problems.Report($"{Runner.Graph}: Play sound cannot play '{Sound}'. {error.Message}", Node);
        }
    }

    public override LogicStatus Update(Time time)
    {
        if (_failed) return LogicStatus.Failed;
        if (!WaitForEnd || !_source!.IsPlaying) return LogicStatus.Succeeded;
        if (AtNode) _source.Position = Node.WorldMatrix.Translation;
        return LogicStatus.Running;
    }

    public override void Exit()
    {
        if (WaitForEnd && _source is { IsPlaying: true } source) source.Stop();
    }

    public override void Released() => _source?.Dispose();
}

/// <summary>Starts a conversation of <see cref="AppServices.Dialogue"/> with the node as the one who talks. Another one that goes on ends.</summary>
[LogicNode("Start dialogue", "Story", Description = "Starts a conversation with this node, and waits for its end if you want.")]
public sealed class StartDialogue : LogicTask
{
    [Asset(AssetKind.Dialogue), Tooltip("Empty starts the one of the node's Dialogue component.")]
    public string Dialogue = "";
    [Tooltip("The node of the dialogue to begin at. Empty begins at its start.")]
    public string At = "";
    [Tooltip("Ends with the conversation, and ends it when the task is broken off. Otherwise the task succeeds at once.")]
    public bool WaitForEnd = true;

    private Conversation? _talk;

    public override void Enter()
    {
        _talk = null;
        try
        {
            _talk = Dialogue.Length == 0 && At.Length == 0 ? App.Dialogue.Start(Node)
                : App.Dialogue.Start(Dialogue.Length > 0 ? Dialogue : Node.Components?.Dialogue?.Asset ?? "", At.Length > 0 ? At : null, Node, Node.Components?.Dialogue);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or KeyNotFoundException or UnauthorizedAccessException)
        {
            App.Problems.Report($"{Runner.Graph}: Start dialogue cannot start '{Dialogue}'. {error.Message}", Node);
        }
    }

    public override LogicStatus Update(Time time) =>
        _talk is null ? LogicStatus.Failed : WaitForEnd && !_talk.IsOver ? LogicStatus.Running : LogicStatus.Succeeded;

    public override void Exit()
    {
        if (WaitForEnd && _talk is { IsOver: false } talk) talk.Stop();
        _talk = null;
    }

    // A save keeps the variables of a conversation and not its line, so it begins again.
    public override void Load(SaveSection state) => Enter();
}

/// <summary>What a <see cref="SetValue"/> task writes.</summary>
public enum ValueSource
{
    /// <summary>The text in Value.</summary>
    Value,
    /// <summary>Another value of the blackboard.</summary>
    Key,
    /// <summary>The node that runs the graph.</summary>
    Self,
    /// <summary>Where the node, or the node of another value, stands now.</summary>
    Position,
    /// <summary>The number that is there plus the one in Value.</summary>
    Add,
    /// <summary>Nothing: the value is empty again.</summary>
    Empty,
}

/// <summary>Writes a value of the blackboard.</summary>
[LogicNode("Set value", "Blackboard", Description = "Writes, counts, copies or empties a value of the blackboard.")]
public sealed class SetValue : LogicTask
{
    [BlackboardKey] public string Key = "";
    public ValueSource Source;
    [Tooltip("true, 3, 0.5, some text or x y z, as the type of the value asks.")]
    public string Value = "";
    [BlackboardKey, Tooltip("The value to copy, or the node whose position to take.")]
    public string From = "";

    private BlackboardType _type;
    private bool _on;
    private int _whole;
    private float _number;
    private Vector3 _vector;

    public override void Created()
    {
        if (Blackboard.TypeOf(Key) is not { } type) return;
        _type = type;
        if (Source is not (ValueSource.Value or ValueSource.Add)) return;
        if (Source == ValueSource.Add && type is not (BlackboardType.Int or BlackboardType.Float)) throw new ArgumentException($"Set value can only add to a number, and '{Key}' is a {type}.");
        switch (ScriptValue.Read(BlackboardEntry.KindOf(type), Parse(type, Value)))
        {
            case bool on: _on = on; break;
            case int whole: _whole = whole; break;
            case float number: _number = number; break;
            case Vector3 vector: _vector = vector; break;
        }
    }

    public override LogicStatus Update(Time time)
    {
        switch (Source)
        {
            case ValueSource.Empty: Blackboard.Clear(Key); break;
            case ValueSource.Self: Blackboard.Set(Key, Node); break;
            case ValueSource.Key: Blackboard.Copy(From, Key); break;
            case ValueSource.Position:
                var position = Node.WorldMatrix.Translation;
                if (From.Length > 0 && !Blackboard.TryGetPosition(From, out position)) return LogicStatus.Failed;
                Blackboard.Set(Key, position);
                break;
            case ValueSource.Add when _type == BlackboardType.Int: Blackboard.Set(Key, Blackboard.Get<int>(Key) + _whole); break;
            case ValueSource.Add: Blackboard.Set(Key, Blackboard.Get<float>(Key) + _number); break;
            default:
                if (_type == BlackboardType.Bool) Blackboard.Set(Key, _on);
                else if (_type == BlackboardType.Int) Blackboard.Set(Key, _whole);
                else if (_type == BlackboardType.Float) Blackboard.Set(Key, _number);
                else if (_type == BlackboardType.Vector) Blackboard.Set(Key, _vector);
                else Blackboard.Set(Key, Value);
                break;
        }
        return LogicStatus.Succeeded;
    }

    /// <summary>The text of a value in its saved form.</summary>
    /// <exception cref="ArgumentException">It does not fit the type.</exception>
    internal static JsonNode Parse(BlackboardType type, string text)
    {
        try
        {
            switch (type)
            {
                case BlackboardType.Bool: return bool.Parse(text);
                case BlackboardType.Int: return int.Parse(text, CultureInfo.InvariantCulture);
                case BlackboardType.Float: return float.Parse(text, CultureInfo.InvariantCulture);
                case BlackboardType.Text: return text;
                case BlackboardType.Vector when text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries) is [var x, var y, var z]:
                    return ScriptValue.Write(ScriptFieldKind.Vector3, new Vector3(float.Parse(x, CultureInfo.InvariantCulture), float.Parse(y, CultureInfo.InvariantCulture), float.Parse(z, CultureInfo.InvariantCulture)));
            }
        }
        catch (Exception error) when (error is FormatException or OverflowException) { }
        throw new ArgumentException($"'{text}' is no {type}.");
    }
}

/// <summary>
/// Sends an event to a node: to the state machine and the behaviour tree on it, which see it in the next step, and to its scripts as
/// <see cref="Behaviour.OnLogicEvent"/>.
/// </summary>
[LogicNode("Send event", "Flow", Description = "Sends an event to the graphs and the scripts of this node or another.")]
public sealed class SendEvent : LogicTask
{
    public string Event = "";
    [BlackboardKey(BlackboardType.Node), Tooltip("The blackboard value with the node to tell. Empty tells this one.")]
    public string To = "";

    public override LogicStatus Update(Time time)
    {
        var node = To.Length == 0 ? Node : Blackboard.IsSet(To) ? Blackboard.Get<Node>(To) : null;
        if (node is null) return LogicStatus.Failed;
        App.GetStateMachine(node)?.Send(Event);
        App.GetBehaviourTree(node)?.Send(Event);
        App.Dispatch(node, new(Event, Runner));
        return LogicStatus.Succeeded;
    }
}

/// <summary>
/// Runs another state machine or behaviour tree inside this one, on the same blackboard, and ends as it does. A value both declare
/// is one value.
/// </summary>
[LogicNode("Run graph", "Flow", Description = "Runs another state machine or behaviour tree as a part of this one.")]
public sealed class RunGraph : LogicTask
{
    [Asset(AssetKind.Graph)] public string Graph = "";

    internal int Depth { get; set; }
    internal LogicExecutor? Inner { get; private set; }

    // Here and not on the first Enter, so that a missing file shows when the game starts.
    public override void Created() => Inner = Runner.Make(Graph, Depth + 1);
    public override void Enter() => Inner!.Start();
    public override LogicStatus Update(Time time) => Inner!.Step(time);
    public override void Exit() => Inner!.Abort("the graph around it went on");
    public override void Released() => Inner?.Release();
    public override void Save(SaveSection state) => state.Section("graph").Json["at"] = Inner!.Write();

    public override void Load(SaveSection state)
    {
        if (state.Has("graph") && state.Section("graph").Json["at"] is JsonObject at && Inner!.Read(at)) return;
        Inner!.Abort("changed");
        Inner.Start();
    }
}
