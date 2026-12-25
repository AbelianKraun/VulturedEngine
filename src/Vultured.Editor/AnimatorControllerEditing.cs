using System.Numerics;
using Vultured.Player;

namespace Vultured.Editor;

/// <summary>
/// A machine of a controller: the layer, 0 for the base, and the path of the nested machine, empty for the layer's own.
/// </summary>
internal readonly record struct MachinePlace(int Layer, string Path = "")
{
    // The default value of the struct is the base as well, so null means empty.
    private readonly string? _path = Path.Length == 0 ? null : Path;
    public string Path { get => _path ?? ""; init => _path = value.Length == 0 ? null : value; }

    public MachinePlace Into(string state) => this with { Path = Path.Length == 0 ? state : $"{Path}/{state}" };
    public string[] Steps => Path.Length == 0 ? [] : Path.Split('/');
}

/// <summary>What the Animator panel does to a controller. Each step returns a changed copy that is still valid, given a valid one.</summary>
internal static class AnimatorControllerEditing
{
    public static AnimatorMachineSettings? Machine(AnimatorController controller, MachinePlace place)
    {
        if (place.Layer < 0 || place.Layer > controller.Layers.Length) return null;
        var root = place.Layer == 0 ? controller.Base : controller.Layers[place.Layer - 1].Machine;
        return place.Path.Length == 0 ? root : root.Find(place.Path)?.Machine;
    }

    /// <summary>Changes a machine and leaves what is around it.</summary>
    public static AnimatorController With(AnimatorController controller, MachinePlace place, Func<AnimatorMachineSettings, AnimatorMachineSettings> change) =>
        WithRoot(controller, place.Layer, root => Descend(root, place.Steps, change));

    private static AnimatorController WithRoot(AnimatorController controller, int layer, Func<AnimatorMachineSettings, AnimatorMachineSettings> change) => layer == 0
        ? controller with { Base = change(controller.Base) }
        : controller with { Layers = Replace(controller.Layers, layer - 1, controller.Layers[layer - 1] with { Machine = change(controller.Layers[layer - 1].Machine) }) };

    private static AnimatorMachineSettings Descend(AnimatorMachineSettings machine, ReadOnlySpan<string> steps, Func<AnimatorMachineSettings, AnimatorMachineSettings> change)
    {
        if (steps.Length == 0) return change(machine);
        var name = steps[0];
        var index = Array.FindIndex(machine.States, state => state.Name == name);
        if (index < 0 || machine.States[index].Machine is not { } nested) throw new ArgumentException($"There is no machine '{name}'.");
        return machine with { States = Replace(machine.States, index, machine.States[index] with { Machine = Descend(nested, steps[1..], change) }) };
    }

    public static AnimatorController AddState(AnimatorController controller, MachinePlace place, AnimatorStateSettings state, out string name)
    {
        var chosen = name = Unused(state.Name, Machine(controller, place)!.States.Select(other => other.Name));
        return With(controller, place, machine => machine with { States = [.. machine.States, state with { Name = chosen }] });
    }

    public static AnimatorController ChangeState(AnimatorController controller, MachinePlace place, string name, Func<AnimatorStateSettings, AnimatorStateSettings> change) =>
        With(controller, place, machine => machine with { States = [.. machine.States.Select(state => state.Name == name ? change(state) with { Name = name } : state)] });

    /// <summary>Renames a state and everything that names it, in its machine and in those around it.</summary>
    public static AnimatorController RenameState(AnimatorController controller, MachinePlace place, string name, string next)
    {
        if (string.IsNullOrWhiteSpace(next) || next.Contains('/')) throw new ArgumentException("The name of a state cannot be empty or have a slash.");
        if (next == name) return controller;
        if (Machine(controller, place)!.States.Any(state => state.Name == next)) throw new ArgumentException($"There is already a state '{next}' here.");
        controller = WithRoot(controller, place.Layer, root => Refer(root, place.Steps, name, next));
        return With(controller, place, machine => machine with { States = [.. machine.States.Select(state => state.Name == name ? state with { Name = next } : state)] });
    }

    /// <summary>Removes a state with the transitions from and to it. A machine that started in it starts in its first one.</summary>
    public static AnimatorController RemoveState(AnimatorController controller, MachinePlace place, string name)
    {
        controller = WithRoot(controller, place.Layer, root => Refer(root, place.Steps, name, null));
        return With(controller, place, machine => machine with { States = [.. machine.States.Where(state => state.Name != name)] });
    }

    /// <summary>Points what names a state from any machine on the way to it at its next name, or takes it out for null.</summary>
    private static AnimatorMachineSettings Refer(AnimatorMachineSettings machine, ReadOnlySpan<string> steps, string name, string? next)
    {
        var way = steps.Length == 0 ? "" : string.Join('/', steps!) + "/";
        var (target, replacement) = (way + name, next is null ? null : way + next);
        machine = machine with
        {
            Entry = Moved(machine.Entry),
            Transitions = [.. machine.Transitions.Where(transition => next is not null || !Names(transition.From) && !Names(transition.To))
                .Select(transition => transition with { From = Moved(transition.From), To = Moved(transition.To)! })],
        };
        if (steps.Length == 0) return machine;
        var (step, rest) = (steps[0], steps[1..].ToArray());
        return machine with { States = [.. machine.States.Select(state => state.Name == step && state.Machine is { } nested ? state with { Machine = Refer(nested, rest, name, next) } : state)] };

        bool Names(string? path) => path is not null && AnimatorGraph.Inside(path, target);
        string? Moved(string? path) => !Names(path) ? path : replacement is null ? null : replacement + path![target.Length..];
    }

    public static AnimatorController AddTransition(AnimatorController controller, MachinePlace place, string? from, string to, out int number)
    {
        number = Machine(controller, place)!.Transitions.Length;
        // Without conditions yet, it leaves when the state has played once, so that it is a working transition from the start.
        var transition = new AnimatorTransitionSettings { From = from, To = to, ExitTime = from is null ? null : 1 };
        return With(controller, place, machine => machine with { Transitions = [.. machine.Transitions, transition] });
    }

    public static AnimatorController ChangeTransition(AnimatorController controller, MachinePlace place, int number, Func<AnimatorTransitionSettings, AnimatorTransitionSettings> change) =>
        With(controller, place, machine => machine with { Transitions = Replace(machine.Transitions, number, change(machine.Transitions[number])) });

    public static AnimatorController RemoveTransition(AnimatorController controller, MachinePlace place, int number) =>
        With(controller, place, machine => machine with { Transitions = [.. machine.Transitions[..number], .. machine.Transitions[(number + 1)..]] });

    /// <summary>Makes a transition more or less urgent than the next one with the same start. Returns its new number.</summary>
    public static AnimatorController MoveTransition(AnimatorController controller, MachinePlace place, int number, bool earlier, out int moved)
    {
        var all = Machine(controller, place)!.Transitions;
        var step = earlier ? -1 : 1;
        var other = number + step;
        while (other >= 0 && other < all.Length && all[other].From != all[number].From) other += step;
        moved = number;
        if (other < 0 || other >= all.Length) return controller;
        moved = other;
        AnimatorTransitionSettings[] swapped = [.. all];
        (swapped[number], swapped[other]) = (swapped[other], swapped[number]);
        return With(controller, place, machine => machine with { Transitions = swapped });
    }

    /// <summary>Whether another transition from the same state comes before or after this one.</summary>
    public static bool CanMove(AnimatorMachineSettings machine, int number, bool earlier) =>
        (earlier ? machine.Transitions[..number] : machine.Transitions[(number + 1)..]).Any(item => item.From == machine.Transitions[number].From);

    /// <summary>Where a chosen transition is after an undo or a change from outside, or null when it is gone.</summary>
    public static int? SameTransition(AnimatorController before, AnimatorController after, MachinePlace place, int number)
    {
        if (Machine(before, place)?.Transitions is not { } old || number >= old.Length || Machine(after, place)?.Transitions is not { } now) return null;
        var same = Array.IndexOf(now, old[number]);
        if (same >= 0) return same;
        // One whose settings changed is still the one between the same states.
        return now.Length == old.Length && now[number].From == old[number].From && now[number].To == old[number].To ? number : null;
    }

    public static AnimatorController AddParameter(AnimatorController controller, AnimatorParameterKind kind) => controller with
    {
        Parameters = [.. controller.Parameters, new() { Name = Unused(kind.ToString().ToLowerInvariant(), controller.Parameters.Select(parameter => parameter.Name)), Kind = kind }],
    };

    public static AnimatorController RenameParameter(AnimatorController controller, string name, string next)
    {
        if (string.IsNullOrWhiteSpace(next) || controller.Parameters.Any(parameter => parameter.Name == next && next != name)) throw new ArgumentException($"There is already a parameter '{next}', or the name is empty.");
        return Machines(controller with { Parameters = [.. controller.Parameters.Select(parameter => parameter.Name == name ? parameter with { Name = next } : parameter)] }, machine => machine with
        {
            States = [.. machine.States.Select(state => state.Blend is not { } blend ? state : state with
            {
                Blend = blend with { ParameterX = blend.ParameterX == name ? next : blend.ParameterX, ParameterY = blend.ParameterY == name ? next : blend.ParameterY },
            })],
            Transitions = [.. machine.Transitions.Select(transition => transition with
            {
                Conditions = [.. transition.Conditions.Select(condition => condition.Parameter == name ? condition with { Parameter = next } : condition)],
            })],
        });
    }

    /// <summary>Removes a parameter with the conditions that read it.</summary>
    /// <exception cref="ArgumentException">A blend space reads it.</exception>
    public static AnimatorController RemoveParameter(AnimatorController controller, string name)
    {
        CheckBlends(controller, name);
        return Machines(controller with { Parameters = [.. controller.Parameters.Where(parameter => parameter.Name != name)] }, machine => machine with
        {
            Transitions = [.. machine.Transitions.Select(transition => transition with { Conditions = [.. transition.Conditions.Where(condition => condition.Parameter != name)] })],
        });
    }

    /// <summary>Changes what a parameter holds. Conditions that do not work with it get the first comparison that does.</summary>
    public static AnimatorController ChangeKind(AnimatorController controller, string name, AnimatorParameterKind kind)
    {
        if (kind is AnimatorParameterKind.Bool or AnimatorParameterKind.Trigger) CheckBlends(controller, name);
        var known = AnimatorCondition.For(kind);
        return Machines(controller with { Parameters = [.. controller.Parameters.Select(parameter => parameter.Name == name ? parameter with { Kind = kind, Value = 0 } : parameter)] }, machine => machine with
        {
            Transitions = [.. machine.Transitions.Select(transition => transition with
            {
                Conditions = [.. transition.Conditions.Select(condition => condition.Parameter == name && !known.Contains(condition.Is) ? condition with { Is = known[0], Value = 0 } : condition)],
            })],
        });
    }

    private static void CheckBlends(AnimatorController controller, string parameter)
    {
        foreach (var (layer, machine) in controller.Machines)
            foreach (var state in AnimatorGraph.Of(machine).States)
                if (state.Settings.Blend is { } blend && (blend.ParameterX == parameter || blend.ParameterY == parameter))
                    throw new ArgumentException($"The blend space of {layer}/{state.Path} reads '{parameter}'. Give it another parameter first.");
    }

    private static AnimatorController Machines(AnimatorController controller, Func<AnimatorMachineSettings, AnimatorMachineSettings> change)
    {
        return controller with { Base = All(controller.Base), Layers = [.. controller.Layers.Select(layer => layer with { Machine = All(layer.Machine) })] };

        AnimatorMachineSettings All(AnimatorMachineSettings machine)
        {
            machine = change(machine);
            return machine with { States = [.. machine.States.Select(state => state.Machine is { } nested ? state with { Machine = All(nested) } : state)] };
        }
    }

    /// <summary>Every path that a transition of a machine can name: its states, and those of the machines in it.</summary>
    public static IEnumerable<string> Paths(AnimatorMachineSettings machine, string prefix = "")
    {
        foreach (var state in machine.States)
        {
            yield return prefix + state.Name;
            if (state.Machine is { } nested)
                foreach (var path in Paths(nested, $"{prefix}{state.Name}/")) yield return path;
        }
    }

    internal static string Unused(string name, IEnumerable<string> taken)
    {
        var names = taken.ToHashSet(StringComparer.Ordinal);
        var candidate = name;
        for (var number = 2; names.Contains(candidate); number++) candidate = $"{name} {number}";
        return candidate;
    }

    private static T[] Replace<T>(T[] items, int index, T item) => [.. items[..index], item, .. items[(index + 1)..]];

    /// <summary>The controller a new asset starts with: standing, moving at a speed and jumping, with the clips to be chosen.</summary>
    public static AnimatorController Starter(string? model, IReadOnlyList<string> clips)
    {
        string? Like(params string[] words) => clips.FirstOrDefault(clip => words.Any(word => clip.Contains(word, StringComparison.OrdinalIgnoreCase)));
        var idle = Like("idle", "stand") ?? clips.FirstOrDefault();
        return new()
        {
            PreviewModel = model, Parameters = [new() { Name = "speed" }],
            Base = new() { States = idle is null ? [new() { Name = "Idle" }] : [new() { Name = idle.Contains('/') ? "Idle" : idle, Clip = idle }] },
        };
    }
}

internal static class AnimatorControllerProblems
{
    /// <summary>
    /// What will not work in the controllers of a project: states nothing leads to, transitions that never start, and clips and
    /// bones that the preview model lacks. A controller that cannot be read is an import problem.
    /// </summary>
    public static IEnumerable<Problem> Assets(ProjectAssets assets)
    {
        foreach (var key in assets.ListAnimatorControllers())
        {
            AnimatorController controller;
            try { controller = assets.ReadAnimatorController(key); }
            catch (Exception error) when (error is not OutOfMemoryException) { continue; }
            foreach (var problem in Check(controller, assets))
                yield return new(ProblemOrigin.Scan, ProblemSource.Assets, LogLevel.Warning, problem.ToString()) { Asset = key };
        }
    }

    public static IEnumerable<AnimatorControllerProblem> Check(AnimatorController controller, ProjectAssets assets) =>
        controller.Problems().Concat(controller.PreviewModel is { } model ? Missing(controller, model, assets) : []);

    /// <summary>The clips and bones an object's model lacks for its controller, unless the controller was checked with that model already.</summary>
    public static IEnumerable<Problem> Object(AnimatorSettings settings, ProjectAssets assets)
    {
        if (settings is not { Controller: { } key, Asset: { } model } || !ProjectAssets.IsAnimatorController(key)) yield break;
        AnimatorController controller;
        try { controller = assets.ReadAnimatorController(key); }
        catch (Exception error) when (error is not OutOfMemoryException) { yield break; }
        if (controller.PreviewModel == model) yield break;
        foreach (var problem in Missing(controller, model, assets))
            yield return new(ProblemOrigin.Scan, ProblemSource.Scenes, LogLevel.Warning, $"{key}, {problem}");
    }

    private static IEnumerable<AnimatorControllerProblem> Missing(AnimatorController controller, string model, ProjectAssets assets)
    {
        ImportedModel read;
        // A model that is missing or does not import has its own entry.
        try { read = assets.Read(model); }
        catch (Exception error) when (error is not OutOfMemoryException) { return []; }
        return controller.Missing([.. read.Animations.Select(clip => clip.Name)], [.. read.Nodes.Select(node => node.Name)], name => assets.SharedClipProblem(name, read));
    }
}
