using System.Text.Json.Nodes;

namespace Vultured.Logic;

/// <summary>Runs a <see cref="BehaviourTreeGraph"/>. The nodes lie in the order a walk from the root meets them, so what is below a node follows it.</summary>
internal sealed class BehaviourTreeExecutor : LogicExecutor
{
    private sealed class Item
    {
        public required TreeNode Settings;
        public required string Label;
        /// <summary>One past the last node below this one.</summary>
        public int End;
        public int[] Children = [];
        public LogicTask? Task;
        public Check[] Checks = [];
        /// <summary>For a child of a selector: it may take over from a later one, so its guards are asked while that one runs.</summary>
        public bool Watched;
        /// <summary>What <see cref="Open"/> said last.</summary>
        public bool WasOpen;
        public LogicNodeState State;
        /// <summary>The child a sequence or a selector is at.</summary>
        public int Current;
        public int Runs;
        /// <summary>When a time limit ends, or a cooldown.</summary>
        public double Until;
        /// <summary>The task has lasted longer than one step, so its end is news.</summary>
        public bool Told;
    }

    private readonly List<Item> _items = [];
    private Time _time = new();
    private int _run;

    public BehaviourTreeExecutor(LogicRunner runner, string key, int depth, BehaviourTreeGraph graph) : base(runner, key, depth, graph)
    {
        if (graph.Find(graph.Root) is { } root) Build(graph, root);
        foreach (var item in _items)
            if (item.Settings.Kind == TreeNodeKind.Selector)
                foreach (var child in item.Children) _items[child].Watched = Watches(child);
    }

    private int Build(BehaviourTreeGraph graph, TreeNode node)
    {
        var index = _items.Count;
        var item = new Item { Settings = node, Label = node.Label };
        _items.Add(item);
        if (node.Task is { } task) item.Task = Task(task);
        item.Checks = Checks(node.Conditions);
        item.Children = [.. node.Children.Select(child => Build(graph, graph.Find(child)!))];
        item.End = _items.Count;
        return index;
    }

    /// <summary>The guards of a child are the decorators at its top. An inverter ends them, since a closed guard is a success above it.</summary>
    private bool Watches(int index)
    {
        for (; TreeNode.IsDecorator(_items[index].Settings.Kind) && _items[index].Settings.Kind != TreeNodeKind.Inverter; index = _items[index].Children[0])
        {
            if (_items[index].Settings is { Kind: TreeNodeKind.Guard, Abort: TreeAbort.LowerPriority or TreeAbort.Both }) return true;
            if (_items[index].Children.Length == 0) return false;
        }
        return false;
    }

    /// <summary>Whether the guards of a child would let it run now.</summary>
    private bool Open(int index)
    {
        while (true)
        {
            var item = _items[index];
            if (!TreeNode.IsDecorator(item.Settings.Kind) || item.Settings.Kind == TreeNodeKind.Inverter) return true;
            if (item.Settings.Kind == TreeNodeKind.Cooldown && Runner.Seconds < item.Until) return false;
            if (item.Settings.Kind == TreeNodeKind.Guard && !Hold(item.Checks)) return false;
            if (item.Children.Length == 0) return true;
            index = item.Children[0];
        }
    }

    /// <summary>What a node does, by its <see cref="TreeNode.Id"/>, for the live view.</summary>
    internal LogicNodeState StateOf(int id)
    {
        foreach (var item in _items) if (item.Settings.Id == id) return item.State;
        return LogicNodeState.Idle;
    }

    public IReadOnlyList<string> Running => [.. _items.Where(item => item.State == LogicNodeState.Running).Select(item => item.Label)];

    public override bool IsIn(string name)
    {
        foreach (var item in _items) if (item.State == LogicNodeState.Running && item.Label == name) return true;
        return false;
    }

    public override void Start()
    {
        foreach (var item in _items)
        {
            item.State = LogicNodeState.Idle;
            if (_run != Runner.Runs) (item.Until, item.WasOpen) = (0, false);
        }
        _run = Runner.Runs;
    }

    public override LogicStatus Step(Time time)
    {
        if (_items.Count == 0) return LogicStatus.Succeeded;
        _time = time;
        return Tick(0);
    }

    private LogicStatus Tick(int index)
    {
        var item = _items[index];
        var begins = item.State != LogicNodeState.Running;
        if (begins)
        {
            for (var below = index + 1; below < item.End; below++) _items[below].State = LogicNodeState.Idle;
            (item.Current, item.Runs, item.Told) = (0, 0, false);
            item.State = LogicNodeState.Running;
        }
        var status = item.Settings.Kind switch
        {
            TreeNodeKind.Sequence => Follow(item, LogicStatus.Failed, LogicStatus.Succeeded),
            TreeNodeKind.Selector => Select(item, begins),
            TreeNodeKind.Parallel => Together(item, begins),
            TreeNodeKind.Task => Do(item, begins),
            _ => Decorate(item, begins),
        };
        if (status != LogicStatus.Running) item.State = status == LogicStatus.Succeeded ? LogicNodeState.Succeeded : LogicNodeState.Failed;
        return status;
    }

    private LogicStatus Do(Item item, bool begins)
    {
        if (item.Task is not { } task) return LogicStatus.Failed;
        if (begins) task.Enter();
        var status = task.Update(_time);
        if (status == LogicStatus.Running)
        {
            if (!item.Told) Runner.Record(null, item.Label, "started");
            item.Told = true;
            return status;
        }
        task.Exit();
        if (item.Told) Runner.Record(item.Label, null, status == LogicStatus.Succeeded ? "succeeded" : "failed");
        return status;
    }

    /// <summary>Runs the children in order until one ends with <paramref name="stop"/>.</summary>
    private LogicStatus Follow(Item item, LogicStatus stop, LogicStatus all)
    {
        for (; item.Current < item.Children.Length; item.Current++)
        {
            var status = Tick(item.Children[item.Current]);
            if (status == LogicStatus.Running || status == stop) return status;
        }
        return all;
    }

    private LogicStatus Select(Item item, bool begins)
    {
        if (!begins)
            for (var earlier = 0; earlier < item.Current; earlier++)
            {
                var child = item.Children[earlier];
                if (!_items[child].Watched) continue;
                var open = Open(child);
                var opens = open && !_items[child].WasOpen;
                _items[child].WasOpen = open;
                if (!opens) continue;
                Abort(item.Children[item.Current], _items[child].Label);
                item.Current = earlier;
                break;
            }
        for (; item.Current < item.Children.Length; item.Current++)
        {
            var child = item.Children[item.Current];
            var status = Tick(child);
            if (status != LogicStatus.Failed) return status;
            // As it stands now that the child gave up: it takes over again once it has been closed in between.
            if (_items[child].Watched) _items[child].WasOpen = Open(child);
        }
        return LogicStatus.Failed;
    }

    private LogicStatus Together(Item item, bool begins)
    {
        var any = item.Settings.Parallel == TreeParallel.Any;
        var (running, succeeded, failed) = (0, 0, 0);
        foreach (var child in item.Children)
        {
            if (!begins && _items[child].State != LogicNodeState.Running)
            {
                if (_items[child].State == LogicNodeState.Succeeded) succeeded++;
                else failed++;
                continue;
            }
            switch (Tick(child))
            {
                case LogicStatus.Running: running++; break;
                case LogicStatus.Succeeded: succeeded++; break;
                default: failed++; break;
            }
        }
        LogicStatus? result = any ? succeeded > 0 ? LogicStatus.Succeeded : running == 0 ? LogicStatus.Failed : null
            : failed > 0 ? LogicStatus.Failed : running == 0 ? LogicStatus.Succeeded : null;
        if (result is not { } decided) return LogicStatus.Running;
        foreach (var child in item.Children) Abort(child, item.Label);
        return decided;
    }

    private LogicStatus Decorate(Item item, bool begins)
    {
        var settings = item.Settings;
        if (item.Children.Length == 0) return LogicStatus.Failed;
        var child = item.Children[0];
        switch (settings.Kind)
        {
            case TreeNodeKind.Guard when (begins || settings.Abort is TreeAbort.Self or TreeAbort.Both) && !Hold(item.Checks):
                Abort(child, item.Label);
                return LogicStatus.Failed;
            case TreeNodeKind.Cooldown when begins && Runner.Seconds < item.Until:
                return LogicStatus.Failed;
            case TreeNodeKind.TimeLimit when begins:
                item.Until = Runner.Seconds + settings.Seconds;
                break;
            case TreeNodeKind.TimeLimit when Runner.Seconds >= item.Until - 1e-4:
                Abort(child, item.Label);
                return LogicStatus.Failed;
        }
        var status = Tick(child);
        if (status == LogicStatus.Running) return status;
        switch (settings.Kind)
        {
            case TreeNodeKind.Inverter: return status == LogicStatus.Succeeded ? LogicStatus.Failed : LogicStatus.Succeeded;
            case TreeNodeKind.Succeed: return LogicStatus.Succeeded;
            case TreeNodeKind.Cooldown:
                item.Until = Runner.Seconds + settings.Seconds;
                return status;
            case TreeNodeKind.Repeat:
                item.Runs++;
                if (settings.Until != TreeUntil.Never && status == (settings.Until == TreeUntil.Success ? LogicStatus.Succeeded : LogicStatus.Failed)) return LogicStatus.Succeeded;
                if (settings.Count == 0 || item.Runs < settings.Count) return LogicStatus.Running;
                return settings.Until == TreeUntil.Never ? LogicStatus.Succeeded : LogicStatus.Failed;
            default: return status;
        }
    }

    public override void Abort(string reason)
    {
        if (_items.Count > 0) Abort(0, reason);
    }

    /// <summary>Breaks off a node and what runs below it, the innermost first.</summary>
    private void Abort(int index, string reason)
    {
        var item = _items[index];
        if (item.State != LogicNodeState.Running) return;
        foreach (var child in item.Children) Abort(child, reason);
        item.State = LogicNodeState.Aborted;
        if (item.Settings.Kind == TreeNodeKind.Cooldown) item.Until = Runner.Seconds + item.Settings.Seconds;
        if (item.Task is not { } task) return;
        task.Exit();
        if (item.Told) Runner.Record(item.Label, null, $"broken off, {reason}");
    }

    public override JsonObject Write()
    {
        var nodes = new JsonObject();
        foreach (var item in _items)
        {
            var node = new JsonObject();
            if (item.State != LogicNodeState.Idle) node["state"] = item.State.ToString();
            if (item.Current != 0) node["current"] = item.Current;
            if (item.Runs != 0) node["runs"] = item.Runs;
            if (item.Until > Runner.Seconds) node["left"] = item.Until - Runner.Seconds;
            if (item.WasOpen) node["open"] = true;
            if (item.Task is { } task && item.State == LogicNodeState.Running)
            {
                node["type"] = item.Settings.Task!.Type;
                if (Saved(task) is { } data) node["data"] = data;
            }
            if (node.Count > 0) nodes[item.Settings.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)] = node;
        }
        return new() { ["nodes"] = nodes };
    }

    public override bool Read(JsonObject saved)
    {
        if (saved["nodes"] is not JsonObject nodes) return false;
        Start();
        var known = 0;
        foreach (var item in _items)
        {
            var node = nodes[item.Settings.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)] as JsonObject;
            if (node is not null) known++;
            item.State = Enum.TryParse<LogicNodeState>((string?)node?["state"], out var state) ? state : LogicNodeState.Idle;
            item.Current = (int?)node?["current"] ?? 0;
            item.Runs = (int?)node?["runs"] ?? 0;
            item.Until = Runner.Seconds + ((double?)node?["left"] ?? 0);
            item.WasOpen = (bool?)node?["open"] ?? false;
            if (item.State == LogicNodeState.Running && ((string?)node!["type"] != item.Settings.Task?.Type || item.Children.Length > 0 && item.Current >= item.Children.Length))
            {
                // Nothing before this one is to be ended that never went on.
                Start();
                return false;
            }
        }
        if (known != nodes.Count || !Consistent())
        {
            Start();
            return false;
        }
        for (var index = 0; index < _items.Count; index++)
        {
            var item = _items[index];
            if (item.State != LogicNodeState.Running || item.Task is not { } task) continue;
            item.Told = true;
            Resume(task, nodes[item.Settings.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)]!["data"]);
        }
        return true;
    }

    /// <summary>Whether everything that runs is below something that runs.</summary>
    private bool Consistent()
    {
        foreach (var item in _items)
            foreach (var child in item.Children)
                if (_items[child].State == LogicNodeState.Running && item.State != LogicNodeState.Running) return false;
        return true;
    }
}
