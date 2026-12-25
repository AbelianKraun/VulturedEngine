using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>What a parameter of an <see cref="AnimatorController"/> holds.</summary>
public enum AnimatorParameterKind
{
    Float,
    Int,
    Bool,
    /// <summary>On from <see cref="Animator.SetTrigger"/> until a transition uses it.</summary>
    Trigger,
}

/// <summary>A value scripts set and transitions and blend spaces read.</summary>
public sealed record AnimatorControllerParameter
{
    public string Name { get; init; } = "";
    public AnimatorParameterKind Kind { get; init; }
    /// <summary>What it starts with: a number, or 1 for a bool that starts on. The Animator component may start with another value.</summary>
    public float Value { get; init; }
}

/// <summary>How an <see cref="AnimatorCondition"/> looks at its parameter.</summary>
public enum AnimatorComparison
{
    Greater,
    Less,
    AtLeast,
    AtMost,
    /// <summary>For whole numbers only.</summary>
    Equal,
    /// <summary>For whole numbers only.</summary>
    NotEqual,
    /// <summary>A bool that is on, or a trigger that is set.</summary>
    On,
    /// <summary>A bool that is off.</summary>
    Off,
}

public sealed record AnimatorCondition
{
    public string Parameter { get; init; } = "";
    public AnimatorComparison Is { get; init; }
    public float Value { get; init; }

    internal bool Holds(float now) => Is switch
    {
        AnimatorComparison.Greater => now > Value,
        AnimatorComparison.Less => now < Value,
        AnimatorComparison.AtLeast => now >= Value,
        AnimatorComparison.AtMost => now <= Value,
        AnimatorComparison.Equal => now == Value,
        AnimatorComparison.NotEqual => now != Value,
        AnimatorComparison.On => now != 0,
        _ => now == 0,
    };

    /// <summary>The comparisons that make sense for a kind of parameter.</summary>
    internal static AnimatorComparison[] For(AnimatorParameterKind kind) => kind switch
    {
        AnimatorParameterKind.Float => [AnimatorComparison.Greater, AnimatorComparison.Less, AnimatorComparison.AtLeast, AnimatorComparison.AtMost],
        AnimatorParameterKind.Int => [AnimatorComparison.Greater, AnimatorComparison.Less, AnimatorComparison.AtLeast, AnimatorComparison.AtMost,
            AnimatorComparison.Equal, AnimatorComparison.NotEqual],
        AnimatorParameterKind.Bool => [AnimatorComparison.On, AnimatorComparison.Off],
        _ => [AnimatorComparison.On],
    };

    internal static string Sign(AnimatorComparison comparison) => comparison switch
    {
        AnimatorComparison.Greater => ">", AnimatorComparison.Less => "<", AnimatorComparison.AtLeast => ">=", AnimatorComparison.AtMost => "<=",
        AnimatorComparison.Equal => "=", AnimatorComparison.NotEqual => "not", AnimatorComparison.On => "is on", _ => "is off",
    };

    public override string ToString() => Is is AnimatorComparison.On or AnimatorComparison.Off ? $"{Parameter} {Sign(Is)}" : FormattableString.Invariant($"{Parameter} {Sign(Is)} {Value:0.##}");
}

/// <summary>What may start another transition while one is still blending.</summary>
public enum AnimatorInterruption
{
    /// <summary>Nothing: the next transition waits for the end of this one. A trigger set meanwhile is kept.</summary>
    None,
    /// <summary>The transitions of the state being left that stand before this one in its list and have no exit time.</summary>
    Source,
    /// <summary>The transitions of the state being entered.</summary>
    Destination,
    /// <summary>Both, the state being left first.</summary>
    Either,
}

/// <summary>
/// An arrow between two states of a machine. States are named from the machine that holds the transition; a slash goes into
/// a nested machine, as in <c>Air/Land</c>, and the name of a machine stands for any state in it, or for its entry.
/// </summary>
public sealed record AnimatorTransitionSettings
{
    /// <summary>The state it leaves, or null for any state of the machine.</summary>
    public string? From { get; init; }
    public string To { get; init; } = "";
    /// <summary>All of them must hold.</summary>
    public AnimatorCondition[] Conditions { get; init; } = [];
    /// <summary>
    /// How much of the state must have played first, in passes of its clip: 0.9 is shortly before the end, 2 the end of the
    /// second pass. Null does not wait. From then on the transition is open until its conditions hold.
    /// </summary>
    public float? ExitTime { get; init; }
    /// <summary>Seconds the blend takes.</summary>
    public float Duration { get; init; } = 0.2f;
    /// <summary>Starts at the same fraction of the pass and keeps the two in step while they blend, for a walk and a run.</summary>
    public bool Sync { get; init; }
    public AnimatorInterruption Interruption { get; init; }
    /// <summary>Lets a transition from any state, or from a whole machine, start again the state that plays.</summary>
    public bool ToSelf { get; init; }
}

/// <summary>A state of a machine: a clip, a blend space, a machine of its own, or none of them for a layer that shows nothing.</summary>
public sealed record AnimatorStateSettings
{
    public string Name { get; init; } = "";
    public string? Clip { get; init; }
    /// <summary>Clips mixed by one or two parameters. Its own name is not used.</summary>
    public BlendSpaceSettings? Blend { get; init; }
    public AnimatorMachineSettings? Machine { get; init; }
    /// <summary>Playback rate, times those of the layer and the Animator.</summary>
    public float Speed { get; init; } = 1;
    /// <summary>Repeats the clip. A clip whose own <see cref="AnimationClip.Loop"/> is off plays once in any case.</summary>
    public bool Loop { get; init; } = true;
    /// <summary>Where the editor draws it.</summary>
    public Vector2 Position { get; init; }
}

/// <summary>States and the transitions between them.</summary>
public sealed record AnimatorMachineSettings
{
    /// <summary>The state it starts in. Null is the first.</summary>
    public string? Entry { get; init; }
    public AnimatorStateSettings[] States { get; init; } = [];
    /// <summary>In order of priority. Those from any state come before the others, and those of an outer machine before all.</summary>
    public AnimatorTransitionSettings[] Transitions { get; init; } = [];
    /// <summary>Where the editor draws the box of the transitions from any state.</summary>
    public Vector2 AnyPosition { get; init; } = new(0, -120);

    internal AnimatorStateSettings? Start => Entry is null ? States.FirstOrDefault() : Find(Entry);

    /// <summary>The state at a path from this machine, or null.</summary>
    internal AnimatorStateSettings? Find(string path)
    {
        var slash = path.IndexOf('/');
        var state = Array.Find(States, state => state.Name == (slash < 0 ? path : path[..slash]));
        return slash < 0 ? state : state?.Machine?.Find(path[(slash + 1)..]);
    }
}

/// <summary>A layer of a controller over its base, with a machine of its own.</summary>
public sealed record AnimatorControllerLayer
{
    public string Name { get; init; } = "Upper body";
    public float Weight { get; init; } = 1;
    /// <summary>Adds the difference from each clip's first frame to the pose below, instead of replacing that pose.</summary>
    public bool Additive { get; init; }
    /// <summary>The bones the layer moves, each with everything below it. Null or empty is the whole body.</summary>
    public string[]? Mask { get; init; }
    public AnimatorMachineSettings Machine { get; init; } = new();
}

/// <summary>Something in a controller that does not work as drawn.</summary>
/// <param name="Place">The layer and state or transition.</param>
internal readonly record struct AnimatorControllerProblem(string Place, string Message)
{
    public override string ToString() => $"{Place}: {Message}";
}

/// <summary>
/// A state machine for an <see cref="Animator"/>: which clips play is decided by transitions that read parameters, and scripts
/// only set those. Saved as an <c>.animator</c> asset that the Animator component names; a script can also make one, or change
/// one with <c>with</c>, and give it to <see cref="Animator.SetController(AnimatorController)"/>.
/// </summary>
public sealed record AnimatorController
{
    public const string Extension = ".animator";

    /// <summary>The model whose clips and bones the editor offers and checks. The game does not read it.</summary>
    public string? PreviewModel { get; init; }
    public AnimatorControllerParameter[] Parameters { get; init; } = [];
    /// <summary>The machine of the whole body.</summary>
    public AnimatorMachineSettings Base { get; init; } = new();
    /// <summary>Layers over the base, applied in order.</summary>
    public AnimatorControllerLayer[] Layers { get; init; } = [];

    /// <exception cref="InvalidDataException">The text is not an animator controller.</exception>
    public static AnimatorController Parse(string json)
    {
        try
        {
            var controller = JsonSerializer.Deserialize(json, AnimatorControllerJson.Default.AnimatorController) ?? throw new InvalidDataException("The animator controller is empty.");
            controller.Validate();
            return controller;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new InvalidDataException($"The animator controller cannot be read. {error.Message}", error);
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, AnimatorControllerJson.Default.AnimatorController);

    /// <summary>Reads each controller once, so that a crowd shares it.</summary>
    internal static Func<string, AnimatorController> Cached(Func<string, Stream> open)
    {
        var loaded = new Dictionary<string, AnimatorController>(StringComparer.Ordinal);
        return key =>
        {
            if (loaded.TryGetValue(key, out var controller)) return controller;
            using var reader = new StreamReader(open(key));
            return loaded[key] = Parse(reader.ReadToEnd());
        };
    }

    /// <summary>The machines with the names of their layers, from the base up.</summary>
    internal IEnumerable<(string Layer, AnimatorMachineSettings Machine)> Machines => Layers.Select(layer => (layer.Name, layer.Machine)).Prepend((BaseName, Base));
    internal const string BaseName = "Base";

    /// <exception cref="ArgumentException">A name is missing or used twice, a transition names a state or a parameter that is not there, or a value is out of range.</exception>
    public void Validate()
    {
        if (Parameters is null || Base is null || Layers is null) throw new ArgumentException("The parameters, the base and the layers cannot be null.");
        Distinct("parameter", Parameters.Select(parameter => parameter?.Name));
        foreach (var parameter in Parameters)
            if (!Enum.IsDefined(parameter.Kind) || !float.IsFinite(parameter.Value)) throw new ArgumentException($"Parameter '{parameter.Name}' has no valid kind or value.");
        Distinct("layer", Layers.Select(layer => layer?.Name).Prepend(BaseName));
        foreach (var layer in Layers)
            if (!(layer.Weight is >= 0 and <= 1)) throw new ArgumentException($"The weight of layer '{layer.Name}' goes from 0 to 1.");
        var kinds = Parameters.ToDictionary(parameter => parameter.Name, parameter => parameter.Kind, StringComparer.Ordinal);
        foreach (var (layer, machine) in Machines) Check(machine, layer);

        void Check(AnimatorMachineSettings machine, string place)
        {
            if (machine?.States is null || machine.Transitions is null) throw new ArgumentException($"{place}: the states and transitions cannot be null.");
            Distinct($"state of {place}", machine.States.Select(state => state?.Name));
            if (machine.Entry is { } entry && machine.Find(entry) is null) throw new ArgumentException($"{place} starts in '{entry}', which is not one of its states.");
            foreach (var state in machine.States)
            {
                var name = $"{place}/{state.Name}";
                if (state.Name.Contains('/')) throw new ArgumentException($"The name of state '{state.Name}' cannot have a slash.");
                if (new object?[] { state.Clip, state.Blend, state.Machine }.Count(content => content is not null) > 1) throw new ArgumentException($"{name} takes one of a clip, a blend space and a machine.");
                if (!(state.Speed >= 0) || !float.IsFinite(state.Speed)) throw new ArgumentException($"The speed of {name} cannot be negative.");
                if (state.Blend is { } blend) CheckBlend(blend, name);
                if (state.Machine is { } nested) Check(nested, name);
            }
            foreach (var transition in machine.Transitions)
            {
                if (transition?.Conditions is null) throw new ArgumentException($"{place}: a transition and its conditions cannot be null.");
                var name = $"{place}, {Name(transition)}";
                if (transition.From is { } from && machine.Find(from) is null) throw new ArgumentException($"{name}: there is no state '{from}'.");
                if (machine.Find(transition.To ?? "") is null) throw new ArgumentException($"{name}: there is no state '{transition.To}'.");
                if (!(transition.Duration >= 0) || !float.IsFinite(transition.Duration)) throw new ArgumentException($"{name}: the duration cannot be negative.");
                if (transition.ExitTime is { } exit && !(exit >= 0 && float.IsFinite(exit))) throw new ArgumentException($"{name}: the exit time cannot be negative.");
                if (!Enum.IsDefined(transition.Interruption)) throw new ArgumentException($"{name}: choose a valid interruption.");
                foreach (var condition in transition.Conditions)
                {
                    if (condition is null || !kinds.TryGetValue(condition.Parameter ?? "", out var kind)) throw new ArgumentException($"{name}: there is no parameter '{condition?.Parameter}'.");
                    if (!AnimatorCondition.For(kind).Contains(condition.Is)) throw new ArgumentException($"{name}: '{condition.Is}' does not work with the {kind.ToString().ToLowerInvariant()} '{condition.Parameter}'.");
                    if (!float.IsFinite(condition.Value)) throw new ArgumentException($"{name}: the value for '{condition.Parameter}' must be finite.");
                }
            }
        }

        void CheckBlend(BlendSpaceSettings blend, string name)
        {
            if (blend.Points is not { Length: > 0 }) throw new ArgumentException($"The blend space of {name} needs a clip.");
            if (blend.Points.Any(point => point is null || !float.IsFinite(point.X + point.Y))) throw new ArgumentException($"The clips of {name} need finite places.");
            foreach (var parameter in new[] { blend.ParameterX, string.IsNullOrEmpty(blend.ParameterY) ? null : blend.ParameterY })
                if (parameter is not null && !(kinds.TryGetValue(parameter, out var kind) && kind is AnimatorParameterKind.Float or AnimatorParameterKind.Int))
                    throw new ArgumentException($"The blend space of {name} reads '{parameter}', which is not a number parameter.");
            if (blend.ParameterX is null) throw new ArgumentException($"The blend space of {name} needs a parameter.");
        }

        static void Distinct(string kind, IEnumerable<string?> names)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in names)
                if (string.IsNullOrWhiteSpace(name) || !seen.Add(name)) throw new ArgumentException($"Each {kind} needs a name of its own; '{name}' does not work.");
        }
    }

    internal static string Name(AnimatorTransitionSettings transition) => $"{transition.From ?? "Any state"} to {transition.To}";

    /// <summary>What a valid controller has that does nothing: states no transition leads to, and transitions that never start.</summary>
    internal IEnumerable<AnimatorControllerProblem> Problems()
    {
        foreach (var (layer, machine) in Machines)
        {
            foreach (var problem in Idle(machine, layer)) yield return problem;
            var graph = AnimatorGraph.Of(machine);
            var reached = graph.Reached();
            foreach (var state in graph.States)
                if (!reached.Contains(state)) yield return new($"{layer}/{state.Path}", "No transition leads to this state, so only a script can play it.");
        }

        static IEnumerable<AnimatorControllerProblem> Idle(AnimatorMachineSettings machine, string place)
        {
            foreach (var transition in machine.Transitions)
                if (transition is { Conditions.Length: 0, ExitTime: null }) yield return new(place, $"The transition {Name(transition)} has no condition and no exit time, so it never starts.");
            foreach (var state in machine.States)
                if (state.Machine is { } nested)
                {
                    if (nested.States.Length == 0) yield return new($"{place}/{state.Name}", "The nested machine has no states.");
                    foreach (var problem in Idle(nested, $"{place}/{state.Name}")) yield return problem;
                }
        }
    }

    /// <summary>The clips it plays, with those of other models by the names they are shared by.</summary>
    internal IEnumerable<string> Clips => Machines.SelectMany(static pair => AnimatorGraph.Of(pair.Machine).States).SelectMany(static state => Used(state.Settings)).Distinct();

    private static string[] Used(AnimatorStateSettings state) => state.Clip is { } clip ? [clip] : [.. (state.Blend?.Points ?? []).Select(static point => point.Clip).Distinct()];

    /// <summary>The clips and bones it names that a model does not have.</summary>
    /// <param name="shared">What is wrong with a clip of another model, or null when it plays.</param>
    internal IEnumerable<AnimatorControllerProblem> Missing(IReadOnlyCollection<string> clips, IReadOnlyCollection<string> bones, Func<string, string?>? shared = null)
    {
        foreach (var layer in Layers)
            foreach (var bone in layer.Mask ?? [])
                if (!bones.Contains(bone)) yield return new(layer.Name, $"The model has no bone '{bone}' for the mask.");
        foreach (var (layer, machine) in Machines)
            foreach (var state in AnimatorGraph.Of(machine).States)
                foreach (var name in Used(state.Settings))
                    if (!clips.Contains(name) && (AnimationLibrary.Split(name) is null ? $"The model has no clip '{name}'." : shared?.Invoke(name)) is { } problem) yield return new($"{layer}/{state.Path}", problem);
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true, WriteIndented = true, IncludeFields = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AnimatorController))]
internal sealed partial class AnimatorControllerJson : JsonSerializerContext;
