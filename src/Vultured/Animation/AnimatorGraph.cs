using System.Runtime.CompilerServices;

namespace Vultured;

/// <summary>
/// The states of a machine that play something, without the nesting: each has the transitions that may leave it, in order of
/// priority. Made once for each machine and shared by every animator that runs it.
/// </summary>
internal sealed class AnimatorGraph
{
    /// <summary>A state with its path from the layer's machine, as in <c>Air/Fall</c>.</summary>
    internal sealed class State(string path, AnimatorStateSettings settings, int index)
    {
        public readonly string Path = path;
        public readonly AnimatorStateSettings Settings = settings;
        public readonly int Index = index;
        public Transition[] Transitions = [];
    }

    /// <param name="Goal">The path it names, which may be that of a machine whose entry <paramref name="Target"/> is.</param>
    /// <param name="Machine">The path of the machine it is drawn in, empty for the layer's own, and its number there.</param>
    internal sealed record Transition(State Target, string Goal, AnimatorTransitionSettings Settings, string Machine, int Number)
    {
        /// <summary>Whether it goes from <paramref name="state"/> to a place that state is not in already, unless it may repeat it.</summary>
        public bool Moves(State state) => Settings.ToSelf || !Inside(state.Path, Goal);
    }

    private static readonly ConditionalWeakTable<AnimatorMachineSettings, AnimatorGraph> Known = new();

    private readonly AnimatorMachineSettings _root;

    private AnimatorGraph(AnimatorMachineSettings root)
    {
        _root = root;
        var states = new List<State>();
        var machines = new List<List<(string Prefix, AnimatorMachineSettings Machine)>>();
        Collect(root, "", []);
        States = [.. states];
        Entry = root.Start is { } start ? Resolve(root.Entry ?? start.Name) : null;
        for (var index = 0; index < States.Length; index++) States[index].Transitions = [.. machines[index].SelectMany(owner => Leaving(States[index], owner.Prefix, owner.Machine))];

        void Collect(AnimatorMachineSettings machine, string prefix, List<(string, AnimatorMachineSettings)> outer)
        {
            List<(string, AnimatorMachineSettings)> chain = [.. outer, (prefix, machine)];
            foreach (var settings in machine.States)
            {
                var path = prefix + settings.Name;
                if (settings.Machine is { } nested)
                {
                    Collect(nested, path + "/", chain);
                    continue;
                }
                states.Add(new(path, settings, states.Count));
                machines.Add(chain);
            }
        }

        IEnumerable<Transition> Leaving(State state, string prefix, AnimatorMachineSettings machine)
        {
            foreach (var any in new[] { true, false })
                for (var number = 0; number < machine.Transitions.Length; number++)
                {
                    var settings = machine.Transitions[number];
                    if (settings.From is null != any || settings.From is { } from && !Inside(state.Path, prefix + from)) continue;
                    // An arrow drawn from a state to itself means to repeat it.
                    if (settings.From is { } own && own == settings.To && prefix + own == state.Path) settings = settings with { ToSelf = true };
                    var goal = prefix + settings.To;
                    if (Resolve(goal) is { } target) yield return new(target, goal, settings, prefix.TrimEnd('/'), number);
                }
        }
    }

    public State[] States { get; }

    /// <summary>The state the layer starts in, or null for a machine without states.</summary>
    public State? Entry { get; }

    public static AnimatorGraph Of(AnimatorMachineSettings machine) => Known.GetValue(machine, static settings => new(settings));

    /// <summary>The state at a path, or the one a machine there starts in.</summary>
    public State? Resolve(string path) => _root.Find(path) is not { } settings ? null
        : settings.Machine is not { } nested ? Array.Find(States, state => state.Path == path)
        : nested.Start is { } start ? Resolve($"{path}/{nested.Entry ?? start.Name}") : null;

    /// <summary>Whether <paramref name="path"/> is the state <paramref name="group"/> or one in the machine of that name.</summary>
    public static bool Inside(string path, string group) => path.StartsWith(group, StringComparison.Ordinal) && (path.Length == group.Length || path[group.Length] == '/');

    /// <summary>The states that transitions can lead to from the entry.</summary>
    public HashSet<State> Reached()
    {
        var reached = new HashSet<State>();
        var pending = new Stack<State>();
        if (Entry is not null) pending.Push(Entry);
        while (pending.TryPop(out var state))
        {
            if (!reached.Add(state)) continue;
            foreach (var transition in state.Transitions)
                if (transition.Settings.Conditions.Length > 0 || transition.Settings.ExitTime is not null) pending.Push(transition.Target);
        }
        return reached;
    }
}
