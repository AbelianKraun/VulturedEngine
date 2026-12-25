using System.Text.Json.Nodes;

namespace Vultured.Logic;

/// <summary>Runs a <see cref="StateMachineGraph"/>.</summary>
internal sealed class StateMachineExecutor : LogicExecutor
{
    private sealed class Machine
    {
        public required State? Owner;
        public required State[] States;
        public required Transition[] Any;
        public required State Entry;
        public State? Active;
        public State? Last;
    }

    private sealed class State
    {
        public required LogicState Settings;
        public required string Path;
        public required Machine Parent;
        public Machine? Inner;
        public LogicTask[] Enter = [], Update = [], Exit = [];
        public LogicNodeState[] Progress = [];
        public Transition[] Transitions = [];
        public double Since;
    }

    private sealed record Transition(LogicTransition Settings, Check[] Checks, State Target, string Reason);

    private readonly StateMachineGraph _graph;
    private readonly Machine? _top;
    private Time _time = new();

    public StateMachineExecutor(LogicRunner runner, string key, int depth, StateMachineGraph graph) : base(runner, key, depth, graph)
    {
        _graph = graph;
        if (graph.Machine.States.Length > 0) _top = Build(graph.Machine, null, "");
        if (_top is not null) Connect(_top, graph.Machine);
    }

    private Machine Build(LogicMachine settings, State? owner, string path)
    {
        var machine = new Machine { Owner = owner, States = new State[settings.States.Length], Any = [], Entry = null! };
        for (var index = 0; index < machine.States.Length; index++)
        {
            var state = settings.States[index];
            var built = machine.States[index] = new()
            {
                Settings = state, Path = path + state.Name, Parent = machine,
                Enter = Tasks(state.Enter), Update = Tasks(state.Update), Exit = Tasks(state.Exit), Progress = new LogicNodeState[state.Update.Length],
            };
            if (state.Machine is { } inner) built.Inner = Build(inner, built, built.Path + "/");
        }
        machine.Entry = machine.States.FirstOrDefault(state => state.Settings.Name == settings.Entry) ?? machine.States[0];
        return machine;
    }

    // Once every state exists, because a transition may go into another state's machine.
    private void Connect(Machine machine, LogicMachine settings)
    {
        machine.Any = From(null);
        foreach (var state in machine.States)
        {
            state.Transitions = From(state.Settings.Name);
            if (state.Inner is { } inner) Connect(inner, state.Settings.Machine!);
        }

        Transition[] From(string? name) => [.. settings.Transitions.Where(transition => transition.From == name)
            .Select(transition => new Transition(transition, Checks(transition.Conditions), Resolve(machine, transition.To), ReasonOf(transition)))];
    }

    private static State Resolve(Machine machine, string path)
    {
        State? found = null;
        foreach (var name in path.Split('/')) found = (found is null ? machine : found.Inner!).States.First(state => state.Settings.Name == name);
        return found!;
    }

    private static string ReasonOf(LogicTransition transition)
    {
        var parts = new List<string>();
        if (transition.Event is { Length: > 0 } sent) parts.Add($"event {sent}");
        parts.AddRange(transition.Conditions.Select(condition => (condition.Not ? "not " : "") + condition.ShortType));
        if (transition.Outcome != StateOutcome.Any) parts.Add(transition.Outcome.ToString().ToLowerInvariant());
        if (transition.After > 0) parts.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"after {transition.After:0.##} s"));
        return parts.Count == 0 ? "at once" : string.Join(", ", parts);
    }

    private State? Innermost
    {
        get
        {
            var state = _top?.Active;
            while (state?.Inner?.Active is { } inner) state = inner;
            return state;
        }
    }

    public string? ActiveState => Innermost?.Path;
    public double StateSeconds => Innermost is { } state ? Runner.Seconds - state.Since : 0;

    public override bool IsIn(string name)
    {
        for (var state = _top?.Active; state is not null; state = state.Inner?.Active)
            if (state.Path == name) return true;
        return false;
    }

    /// <summary>What the state at a path does, for the live view.</summary>
    internal LogicNodeState StateOf(string path) => IsIn(path) ? LogicNodeState.Running : LogicNodeState.Idle;

    public override void Start()
    {
        if (_top is null) return;
        Forget(_top);
        EnterState(_top.Entry, deep: false);
        Runner.Record(null, ActiveState, "start");
    }

    private static void Forget(Machine machine)
    {
        machine.Active = machine.Last = null;
        foreach (var state in machine.States) if (state.Inner is { } inner) Forget(inner);
    }

    public override LogicStatus Step(Time time)
    {
        if (_top is null) return LogicStatus.Succeeded;
        _time = time;
        for (var index = 0; index < Runner.Events.Count; index++) Leave(_top, Runner.Events[index]);
        Leave(_top, null);
        for (var state = _top.Active; state is not null; state = state.Inner?.Active)
            for (var index = 0; index < state.Update.Length; index++)
            {
                if (state.Progress[index] != LogicNodeState.Running) continue;
                var status = state.Update[index].Update(time);
                if (status == LogicStatus.Running) continue;
                state.Progress[index] = status == LogicStatus.Succeeded ? LogicNodeState.Succeeded : LogicNodeState.Failed;
                state.Update[index].Exit();
            }
        if (_top.Active is not { Settings.Final: true } final || Outcome(final) is not { } outcome) return LogicStatus.Running;
        Abort("ended");
        return outcome;
    }

    /// <summary>Takes the first transition that is due: those of the outer machines before the inner ones, and from any state before the others.</summary>
    private bool Leave(Machine machine, string? sent)
    {
        if (machine.Active is not { } active) return false;
        foreach (var transition in machine.Any)
            if ((transition.Settings.ToSelf || !Active(transition.Target)) && Due(transition, active, sent)) return Go(machine, transition);
        foreach (var transition in active.Transitions)
            if (Due(transition, active, sent)) return Go(machine, transition);
        return active.Inner is { } inner && Leave(inner, sent);
    }

    private static bool Active(State target)
    {
        // A history state in a machine that is active stands for what already runs.
        if (target.Settings.History != StateHistory.None) return target.Parent.Active is not null;
        for (var state = target; state is not null; state = state.Parent.Owner)
            if (state.Parent.Active != state) return false;
        return true;
    }

    private bool Due(Transition transition, State state, string? sent)
    {
        var settings = transition.Settings;
        if ((settings.Event is { Length: > 0 } name ? name : null) != sent) return false;
        // Half a step off, because a step is no exact fraction of a second.
        if (settings.After > 0 && Runner.Seconds - state.Since < settings.After - 1e-4) return false;
        if (settings.Outcome != StateOutcome.Any
            && (Outcome(state) is not { } outcome || settings.Outcome != StateOutcome.Done && (settings.Outcome == StateOutcome.Succeeded) != (outcome == LogicStatus.Succeeded))) return false;
        return Hold(transition.Checks);
    }

    /// <summary>How a state ended, or null while it still has something to do.</summary>
    private static LogicStatus? Outcome(State state)
    {
        var failed = false;
        foreach (var progress in state.Progress)
        {
            if (progress == LogicNodeState.Running) return null;
            failed |= progress == LogicNodeState.Failed;
        }
        if (state.Inner is { } inner)
        {
            if (inner.Active is not { Settings.Final: true } final || Outcome(final) is not { } outcome) return null;
            failed |= outcome == LogicStatus.Failed;
        }
        return failed ? LogicStatus.Failed : LogicStatus.Succeeded;
    }

    private bool Go(Machine machine, Transition transition)
    {
        var from = ActiveState;
        ExitState(machine.Active!);
        EnterBelow(machine, transition.Target);
        Runner.Record(from, ActiveState, transition.Reason);
        return true;
    }

    /// <summary>Enters the states around <paramref name="target"/> up to <paramref name="machine"/>, then the target.</summary>
    private void EnterBelow(Machine machine, State target)
    {
        if (target.Parent != machine) Surround(machine, target.Parent.Owner!);
        EnterState(target, deep: false);
    }

    private void Surround(Machine machine, State state)
    {
        if (state.Parent != machine) Surround(machine, state.Parent.Owner!);
        Activate(state);
    }

    private void EnterState(State state, bool deep)
    {
        if (state.Settings.History != StateHistory.None)
        {
            deep = state.Settings.History == StateHistory.Deep;
            state = state.Parent.Last ?? First(state.Parent);
        }
        Activate(state);
        if (state.Inner is not { } inner) return;
        EnterState(deep && inner.Last is { } last ? last : inner.Entry, deep);
    }

    private static State First(Machine machine)
    {
        if (machine.Entry.Settings.History == StateHistory.None) return machine.Entry;
        return Array.Find(machine.States, state => state.Settings.History == StateHistory.None)!;
    }

    private void Activate(State state)
    {
        state.Parent.Active = state;
        state.Since = Runner.Seconds;
        Array.Clear(state.Progress);
        foreach (var task in state.Enter) RunOnce(task, _time);
        for (var index = 0; index < state.Update.Length; index++)
        {
            state.Progress[index] = LogicNodeState.Running;
            state.Update[index].Enter();
        }
    }

    private void ExitState(State state)
    {
        if (state.Inner?.Active is { } inner) ExitState(inner);
        // First, so that a task that throws leaves no state behind that would be left a second time.
        (state.Parent.Active, state.Parent.Last) = (null, state);
        for (var index = 0; index < state.Update.Length; index++)
        {
            if (state.Progress[index] != LogicNodeState.Running) continue;
            state.Progress[index] = LogicNodeState.Aborted;
            state.Update[index].Exit();
        }
        foreach (var task in state.Exit) RunOnce(task, _time);
    }

    public override void Abort(string reason)
    {
        if (_top?.Active is not { } active) return;
        var from = ActiveState;
        ExitState(active);
        Runner.Record(from, null, reason);
    }

    public override JsonObject Write()
    {
        var states = new JsonArray();
        for (var state = _top?.Active; state is not null; state = state.Inner?.Active)
        {
            var tasks = new JsonArray();
            for (var index = 0; index < state.Update.Length; index++)
                tasks.Add((JsonNode)new JsonObject
                {
                    ["type"] = state.Settings.Update[index].Type, ["state"] = state.Progress[index].ToString(),
                    ["data"] = state.Progress[index] == LogicNodeState.Running ? Saved(state.Update[index]) : null,
                });
            states.Add((JsonNode)new JsonObject { ["name"] = state.Settings.Name, ["for"] = Runner.Seconds - state.Since, ["tasks"] = tasks });
        }
        var last = new JsonArray();
        if (_top is not null) Remember(_top);
        return new() { ["states"] = states, ["last"] = last };

        void Remember(Machine machine)
        {
            if (machine.Last is { } state) last.Add((JsonNode)state.Path);
            foreach (var inner in machine.States) if (inner.Inner is { } below) Remember(below);
        }
    }

    public override bool Read(JsonObject saved)
    {
        if (_top is null) return true;
        Forget(_top);
        foreach (var path in saved["last"] as JsonArray ?? [])
            if (_graph.Machine.Find((string)path!) is not null) { var state = Resolve(_top, (string)path!); state.Parent.Last = state; }
        var machine = _top;
        foreach (var item in saved["states"] as JsonArray ?? [])
        {
            if (Array.Find(machine?.States ?? [], state => state.Settings.Name == (string?)item!["name"]) is not { } state) return false;
            if (item!["tasks"] is not JsonArray tasks || tasks.Count != state.Update.Length) return false;
            state.Parent.Active = state;
            state.Since = Runner.Seconds - ((double?)item["for"] ?? 0);
            Array.Clear(state.Progress);
            for (var index = 0; index < tasks.Count; index++)
            {
                if ((string?)tasks[index]!["type"] != state.Settings.Update[index].Type) return false;
                state.Progress[index] = Enum.TryParse<LogicNodeState>((string?)tasks[index]!["state"], out var progress) ? progress : LogicNodeState.Succeeded;
                if (state.Progress[index] == LogicNodeState.Running) Resume(state.Update[index], tasks[index]!["data"]);
            }
            machine = state.Inner;
        }
        // Every machine on the way down needs an active state.
        return _top.Active is not null && Innermost is { Inner: null };
    }
}
