using System.Numerics;

namespace Vultured;

/// <summary>Sums up the state of the running scenes after a frame, so that a replay can tell whether it still does the same.</summary>
internal sealed class SessionSum(IReadOnlyCollection<Guid> only)
{
    /// <summary>The most nodes a sample holds.</summary>
    private const int SampledNodes = 64;

    private readonly HashSet<Guid> _only = [.. only];
    private readonly RecordWriter _state = new(new());
    private readonly List<Node> _nodes = [];
    private readonly HashSet<Node> _covered = [];
    private readonly HashSet<Guid> _found = [];
    private readonly Dictionary<Node, Vector3> _last = [];
    private ulong _hash;

    /// <summary>A node to check that the scenes did not have at the last <see cref="Sum"/>, or null.</summary>
    public Guid? Missing
    {
        get
        {
            foreach (var id in _only) if (!_found.Contains(id)) return id;
            return null;
        }
    }

    /// <summary>
    /// The nodes with the bodies of their ragdolls, the state machines and behaviour trees with their blackboards, what the
    /// behaviours with <see cref="IRecordable"/> write of theirs, and the input actions.
    /// </summary>
    public ushort Sum(IReadOnlyList<AppServices> scenes)
    {
        _hash = 14695981039346656037;
        Collect(scenes);
        foreach (var node in _nodes)
        {
            var (place, turn, size) = (node.Transform.Position, node.Transform.Rotation, node.Transform.Scale);
            Add(place.X, place.Y);
            Add(place.Z, turn.X);
            Add(turn.Y, turn.Z);
            Add(turn.W, size.X);
            Add(size.Y, size.Z);
            Add(node.Visible ? 1u : 0u);
            node.Runtime.CharacterRagdoll?.AddTo(this);
        }
        // Without this a replay that lacks a checked node would agree about nothing.
        foreach (var id in _only) if (_found.Contains(id)) Add((ulong)(uint)id.GetHashCode());
        foreach (var scene in scenes)
            foreach (var graph in scene.RunningGraphs)
                if (_only.Count == 0 || _covered.Contains(graph.Node)) graph.AddTo(this);
        foreach (var scene in scenes)
            foreach (var script in scene.RunningScripts)
            {
                if (script is not IRecordable recordable || _only.Count > 0 && !_covered.Contains(script.Node)) continue;
                _state.Clear();
                using (ScriptContext.Enter(script.Context)) recordable.Record(_state);
                foreach (var word in _state.Words) Add((uint)word);
            }
        if (scenes.Count > 0)
            foreach (var action in scenes[0].Input.Actions) Add(action.Vector.X, action.Vector.Y);
        return (ushort)(_hash ^ _hash >> 16 ^ _hash >> 32 ^ _hash >> 48);
    }

    /// <summary>Where the nodes are that moved since the last call. Call it after <see cref="Sum"/>.</summary>
    public SessionRecord.Sample Sample()
    {
        var moved = new List<(int, Vector3)>();
        for (var index = 0; index < _nodes.Count && moved.Count < SampledNodes; index++)
        {
            var place = _nodes[index].Transform.Position;
            if (_last.TryGetValue(_nodes[index], out var before) && before == place) continue;
            _last[_nodes[index]] = place;
            moved.Add((index, place));
        }
        return new(_nodes.Count, [.. moved]);
    }

    /// <summary>The first node that is not where the recording has it, with where it is.</summary>
    public (Node Node, Vector3 Recorded)? Compare(SessionRecord.Sample sample, float tolerance = 0)
    {
        foreach (var (index, place) in sample.Moved)
            if (index < _nodes.Count && !(Vector3.Distance(_nodes[index].Transform.Position, place) <= tolerance)) return (_nodes[index], place);
        return null;
    }

    private void Collect(IReadOnlyList<AppServices> scenes)
    {
        _nodes.Clear();
        _covered.Clear();
        _found.Clear();
        foreach (var scene in scenes) Visit(scene.SceneRoot, _only.Count == 0);

        void Visit(Node node, bool covered)
        {
            if (_only.Count > 0 && _only.Contains(node.Id))
            {
                covered = true;
                _found.Add(node.Id);
            }
            if (covered)
            {
                _nodes.Add(node);
                if (_only.Count > 0) _covered.Add(node);
            }
            var children = node.Children;
            for (var index = 0; index < children.Count; index++)
                if (!children[index].Transient) Visit(children[index], covered);
        }
    }

    /// <summary>The same number for the same text in every process, unlike its hash code.</summary>
    public void Add(string? text)
    {
        Add((ulong)(text?.Length ?? -1));
        foreach (var letter in text ?? "") Add((ulong)letter);
    }

    public void Add(Vector3 place)
    {
        Add(place.X, place.Y);
        Add(place.Z, 0);
    }

    public void Add(float first, float second) => Add(BitConverter.SingleToUInt32Bits(first) | (ulong)BitConverter.SingleToUInt32Bits(second) << 32);

    public void Add(ulong value)
    {
        _hash = (_hash ^ value) * 1099511628211;
        _hash ^= _hash >> 29;
    }
}
