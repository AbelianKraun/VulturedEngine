namespace Vultured;

/// <summary>The nodes whose state is read or shown, with what the engine runs for each, looked up again when the tree changes.</summary>
internal sealed class StateStage(AppServices app, Scene scene, RecorderHost host)
{
    private readonly List<StateSubject> _order = [];
    private readonly Dictionary<Node, StateSubject> _subjects = [];
    private readonly List<StateSlot> _slots = [];
    private readonly Dictionary<Node, StateNode> _known = [];
    private Node[] _roots = [];
    private long _edits = -1;
    private int _ghosts = -1;
    private StateLayout? _layout;
    // Some node was edited since the layout was made, which need not be one of these.
    private bool _changed;

    /// <summary>The nodes that count, with all below them. Null is the whole scene.</summary>
    public Node[]? Roots { get; init; }
    /// <summary>The nodes are those of a ghost, which others pass over.</summary>
    public bool Ghosts { get; init; }

    public bool Covers(Node? node)
    {
        if (Roots is null) return true;
        for (; node is not null; node = node.Parent)
            if (Roots.Contains(node)) return true;
        return false;
    }

    public StateSubject? Find(Node node)
    {
        Refresh();
        return _subjects.GetValueOrDefault(node);
    }

    public IReadOnlyList<StateSubject> Subjects
    {
        get
        {
            Refresh();
            return _order;
        }
    }

    private void Refresh()
    {
        if (_edits == Node.Edits && _ghosts == host.GhostEdits) return;
        (_edits, _ghosts, _changed) = (Node.Edits, host.GhostEdits, true);
        _order.Clear();
        _subjects.Clear();
        _roots = Roots is null ? [.. scene.Root.Children] : [.. Roots.Where(root => host.InScene(root) && !Roots.Any(other => other != root && RecorderHost.IsBelow(root, other)))];
        if (Roots is null && app.RecordableScripts(scene.Root).Length > 0)
        {
            var top = new StateSubject(app, scene.Root, null);
            _order.Add(top);
            _subjects.Add(scene.Root, top);
        }
        foreach (var root in _roots) Add(root, null);

        void Add(Node node, StateSubject? parent)
        {
            if (!Ghosts && host.IsGhost(node)) return;
            var subject = new StateSubject(app, node, parent);
            _order.Add(subject);
            _subjects.Add(node, subject);
            foreach (var child in node.Children) Add(child, subject);
        }
    }

    /// <summary>Writes the state of all nodes after a step. The same layout comes back while nothing appears or goes.</summary>
    /// <param name="own">Writes what belongs to no node.</param>
    public StateLayout Take(RecordWriter state, Action<RecordWriter> own)
    {
        Refresh();
        state.Clear();
        _slots.Clear();
        own(state);
        _slots.Add(new(StateKind.Clock, -1, 0, state.Count));
        for (var index = 0; index < _order.Count; index++) _order[index].Write(state, _slots, index);
        var same = _layout is { } last && last.Words == state.Count && last.Slots.AsSpan().SequenceEqual(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_slots));
        if (same && !_changed) return _layout!;
        _changed = false;
        var numbers = new Dictionary<Node, int>(_order.Count);
        var nodes = new StateNode[_order.Count];
        var made = 0;
        for (var index = 0; index < nodes.Length; index++)
        {
            var node = _order[index].Node;
            numbers.Add(node, index);
            var entry = new StateNode(node.Id, node.Name, node.Parent is { } parent && parent != scene.Root && numbers.TryGetValue(parent, out var above) ? above : -1, node, node.Parent, node.Transient);
            // Most nodes are as they were, and layouts share what describes them.
            if (_known.TryGetValue(node, out var known) && known == entry) entry = known;
            else made++;
            nodes[index] = entry;
        }
        if (same && _layout!.Nodes.AsSpan().SequenceEqual(nodes)) return _layout;
        _known.Clear();
        foreach (var entry in nodes) _known.Add(entry.Live!, entry);
        return _layout = new(nodes, [.. _slots], state.Count, made);
    }

    /// <summary>Whether some node counts for both.</summary>
    public bool Meets(StateStage other) => Roots is null || other.Roots is null || Roots.Any(other.Covers) || other.Roots.Any(Covers);
}

/// <summary>A moment of a recording: a frame, and how far on the way to the one after it.</summary>
internal readonly struct StateMoment
{
    private const float Near = 0.0005f;

    public StateMoment(StateLog log, double frame)
    {
        frame = Math.Clamp(frame, log.First, log.Last);
        // A hair before a frame is that frame.
        Frame = Math.Min((long)Math.Floor(frame + Near), log.Last);
        Words = log.Read(Frame, out var layout);
        Layout = layout;
        var part = (float)(frame - Frame);
        if (part < Near || Frame == log.Last) return;
        var next = log.Read(Frame + 1, out var after);
        if (after == layout) (Next, Blend) = (next, part);
    }

    public StateMoment(StateLayout layout, int[] words) => (Layout, Words) = (layout, words);

    public long Frame { get; }
    public StateLayout Layout { get; }
    public int[] Words { get; }
    public int[]? Next { get; }
    public float Blend { get; }

    /// <summary>Shows it on the nodes that <paramref name="resolve"/> finds.</summary>
    public void Show(Func<int, StateSubject?> resolve, RecordNames names, StateParts parts)
    {
        var (last, subject) = (-1, (StateSubject?)null);
        // The nodes above come first, so that every body finds its node in place.
        foreach (var slot in Layout.Slots)
        {
            if (slot.Node < 0) continue;
            if (slot.Node != last) (last, subject) = (slot.Node, resolve(slot.Node));
            subject?.Show(slot, Words, Next, Blend, names, parts);
        }
    }

    public void Continue(Func<int, StateSubject?> resolve, RecordNames names)
    {
        foreach (var slot in Layout.Slots)
            if (slot.Node >= 0) resolve(slot.Node)?.Continue(slot, Words, names);
    }
}
