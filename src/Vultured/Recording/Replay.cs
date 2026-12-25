using System.Numerics;

namespace Vultured;

/// <summary>What a <see cref="Replay"/> plays on.</summary>
public enum ReplayMode
{
    /// <summary>Copies of the recorded nodes that only look like them: they collide with nothing and run no behaviours.</summary>
    Ghost,
    /// <summary>The recorded nodes themselves, while the rest of the game goes on. Their bodies are moved, and push what they meet.</summary>
    InPlace,
    /// <summary>The recorded nodes while the game stands still, as an instant replay. The present comes back at the end.</summary>
    WholeScene,
}

/// <summary>How <see cref="AppServices.Replay"/> plays a recording.</summary>
public sealed record ReplaySettings
{
    public ReplayMode Mode { get; init; }
    /// <summary>Seconds of the recording per second: 0.25 is slow motion, a negative speed plays it backwards.</summary>
    public float Speed { get; init; } = 1;
    public bool Loop { get; init; }
    /// <summary>
    /// The node that plays the part of the first recorded one, with its children by their names. Null finds the recorded
    /// nodes themselves, by their IDs. A ghost is a copy of it.
    /// </summary>
    public Node? Source { get; init; }
    /// <summary>Drawn instead of the materials of a ghost.</summary>
    public Material? Material { get; init; }
    /// <summary>Where a ghost goes; null is beside the node it is a copy of.</summary>
    public Node? Parent { get; init; }
    /// <summary>
    /// Moves the main camera and virtual cameras as they were recorded too. Without it they are left to the game, so that the
    /// player or a virtual camera can look at the replay from elsewhere.
    /// </summary>
    public bool Cameras { get; init; }
    /// <summary>Stays at the last moment until <see cref="Replay.Stop"/> instead of ending there.</summary>
    public bool StayAtEnd { get; init; }

    internal void Validate()
    {
        if (!Enum.IsDefined(Mode)) throw new ArgumentException("Unknown replay mode.");
        if (!float.IsFinite(Speed)) throw new ArgumentException("The speed of a replay must be a finite number.");
    }
}

/// <summary>A recording that plays, from <see cref="AppServices.Replay"/>.</summary>
public sealed class Replay
{
    private readonly RecorderHost _host;
    private readonly ReplaySettings _settings;
    private readonly StateStage _stage = null!;
    private readonly RecordWriter? _presentState;
    private readonly (StateLayout Layout, int[] Words)? _present;
    private readonly Dictionary<Guid, Node> _nodes = [];
    private readonly List<Node> _roots = [];
    private readonly List<Node> _ghosts = [];
    private readonly List<Action> _pinned = [];
    private float _speed;
    private double _cursor;
    private bool _started, _waits;

    internal Replay(RecorderHost host, Recording recording, ReplaySettings settings)
    {
        (_host, Recording, _settings, _speed, Loop) = (host, recording, settings, settings.Speed, settings.Loop);
        Resolve();
        if (_roots.Count == 0)
            throw new ArgumentException(settings.Source is null ? "None of the recorded nodes is in the scene. Name a node to play on with ReplaySettings.Source."
                : "The node to play on is not in the scene.", nameof(settings));
        try
        {
            if (settings.Mode == ReplayMode.Ghost) MakeGhosts();
            _stage = new(host.App, host.Scene, host) { Roots = [.. _roots], Ghosts = settings.Mode == ReplayMode.Ghost };
            if (settings.Mode == ReplayMode.WholeScene)
            {
                host.GiveWay(_stage);
                _presentState = new(new());
                var layout = _stage.Take(_presentState, static _ => { });
                _present = (layout, _presentState.Words.ToArray());
                host.App.Time.Hold();
            }
            if (settings.Mode == ReplayMode.InPlace)
                foreach (var subject in _stage.Subjects)
                    if (_nodes.ContainsValue(subject.Node) && subject.Pin() is { } release) _pinned.Add(release);
            _cursor = _speed < 0 ? recording.Duration : 0;
            Playing = true;
            Show();
        }
        catch
        {
            Release();
            throw;
        }
    }

    public Recording Recording { get; }
    /// <summary>False once it ended or was stopped.</summary>
    public bool Playing { get; private set; }
    public bool Loop { get; set; }
    /// <summary>Seconds of the recording per second, negative for backwards. 0 pauses.</summary>
    public float Speed
    {
        get => _speed;
        set => _speed = float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>The moment that is shown, in seconds from the start of the recording.</summary>
    public double Cursor => _cursor;
    public double Duration => Recording.Duration;
    /// <summary>The topmost nodes it plays on: the ghosts, or the recorded nodes.</summary>
    public IReadOnlyList<Node> Nodes => _roots;

    /// <summary>It showed its first frame of the game.</summary>
    public event Action? Started;
    /// <summary>It reached its end, or its start when it plays backwards. Not when it is stopped, and with a loop never.</summary>
    public event Action? Ended;

    /// <summary>Goes to a moment and plays on from there.</summary>
    public void Seek(double seconds)
    {
        if (!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (!Playing) return;
        (_cursor, _waits) = (Math.Clamp(seconds, 0, Duration), false);
        Show();
    }

    /// <summary>Ends it: a ghost goes, nodes that were moved in place are left where they are, and a held game goes on from the present.</summary>
    public void Stop()
    {
        if (!Playing) return;
        _host.Forget(this);
        Release();
    }

    private void Release()
    {
        Playing = false;
        foreach (var release in _pinned) release();
        _pinned.Clear();
        if (_present is { } present)
        {
            // Also when what follows fails, so that the game never stands still for good.
            _host.App.Time.Release();
            var moment = new StateMoment(present.Layout, present.Words);
            moment.Show(Live, _presentState!.Names, StateParts.Look | StateParts.Bodies);
            moment.Continue(Live, _presentState.Names);
        }
        if (_settings.Mode != ReplayMode.Ghost) return;
        foreach (var ghost in _ghosts)
        {
            Mark(ghost, false);
            if (_host.InScene(ghost)) _host.App.Destroy(ghost);
        }

        StateSubject? Live(int index) => present.Layout.Nodes[index] is { Live: { } live } node && live.Id == node.Id ? _stage.Find(live) : null;
    }

    /// <summary>Ends it when it shows nodes that something else is about to hold.</summary>
    internal void GiveWay(StateStage next)
    {
        if (_present is not null && _stage != next && _stage.Meets(next)) Stop();
    }

    internal void Close()
    {
        if (Playing && _present is not null) _host.App.Time.Release();
        Playing = false;
    }

    internal void Update(Time time)
    {
        if (!Playing) return;
        if (!_started)
        {
            _started = true;
            Started?.Invoke();
            if (!Playing) return;
        }
        else _cursor += (double)(_present is null ? time.Delta : time.UnscaledDelta) * _speed;
        var over = _speed > 0 && _cursor >= Duration || _speed < 0 && _cursor <= 0;
        if (over && Loop && Duration > 0) _cursor -= Math.Floor(_cursor / Duration) * Duration;
        _cursor = Math.Clamp(_cursor, 0, Duration);
        Show();
        if (!over || Loop || _waits) return;
        _waits = true;
        if (!_settings.StayAtEnd) Stop();
        Ended?.Invoke();
    }

    private void Show()
    {
        var moment = new StateMoment(Recording.Log, _cursor / Recording.FrameSeconds);
        var nodes = moment.Layout.Nodes;
        moment.Show(index => _nodes.TryGetValue(nodes[index].Id, out var node) ? _stage.Find(node) : null, Recording.Names,
            _settings.Mode == ReplayMode.Ghost ? StateParts.Look : StateParts.Look | StateParts.Bodies);
        // What was gone by then, or not there yet.
        foreach (var (id, node) in _nodes)
            if (!moment.Layout.Ids.Contains(id)) node.Visible = false;
    }

    // ---- Which nodes ------------------------------------------------------------------------------------------

    /// <summary>Finds the node in the scene for every recorded one.</summary>
    private void Resolve()
    {
        var known = _settings.Source is null ? new Dictionary<Guid, Node>() : null;
        if (known is not null) Index(_host.Scene.Root);
        foreach (var segment in Recording.Log.Segments)
        {
            var layout = segment.Layout;
            for (var index = 0; index < layout.Nodes.Length; index++)
            {
                var recorded = layout.Nodes[index];
                if (_nodes.ContainsKey(recorded.Id)) continue;
                var above = recorded.Parent < 0 ? null : _nodes.GetValueOrDefault(layout.Nodes[recorded.Parent].Id);
                Node? node;
                if (_settings.Source is { } source && recorded.Parent < 0) node = _roots.Count == 0 && _host.InScene(source) ? source : null;
                else if (known is not null && known.TryGetValue(recorded.Id, out node)) { }
                // What the engine made has another ID in every run.
                else node = above?.Children.FirstOrDefault(child => child.Name == recorded.Name && !_nodes.ContainsValue(child));
                if (node is null || !_settings.Cameras && _settings.Mode != ReplayMode.Ghost && IsCamera(node)) continue;
                _nodes.Add(recorded.Id, node);
                if (above is null) _roots.Add(node);
            }
        }

        void Index(Node node)
        {
            known.TryAdd(node.Id, node);
            foreach (var child in node.Children) Index(child);
        }
    }

    private bool IsCamera(Node node) => node == _host.Scene.MainCameraNode || node.Components?.VirtualCamera is not null;

    private void MakeGhosts()
    {
        var copies = new Dictionary<Node, Node>();
        foreach (var source in _roots)
        {
            var copy = new NodeCopy(source);
            (Node From, Node To)[] pairs = [.. Scene.AuthoredNodes(source).Zip(copy.Nodes)];
            foreach (var (from, to) in pairs)
            {
                copies[from] = to;
                Strip(from, to);
            }
            foreach (var (from, to) in pairs)
                foreach (var made in from.Children)
                    if (made.Transient) AddMade(made, to);
        }
        for (var index = 0; index < _roots.Count; index++)
        {
            var source = _roots[index];
            var ghost = copies[source];
            ghost.Name = $"{source.Name} ghost";
            _ghosts.Add(ghost);
            Mark(ghost, true);
            _host.App.Spawn(ghost, _settings.Parent ?? source.Parent);
            // Those of a component that the copy has too were made again just now.
            Mark(ghost, true);
            _roots[index] = ghost;
        }
        foreach (var (id, node) in _nodes.ToArray())
            if (copies.TryGetValue(node, out var copy)) _nodes[id] = copy;
            else _nodes.Remove(id);

        void AddMade(Node from, Node above)
        {
            // Debris and the like come and go, but wheels and hulls belong to the node.
            var to = new Node(from.Name) { Transient = true, LayerMask = from.LayerMask, Visible = from.Visible, MotionCut = true };
            (to.Transform.Position, to.Transform.Rotation, to.Transform.Scale) = (from.Transform.Position, from.Transform.Rotation, from.Transform.Scale);
            copies[from] = to;
            if (from.Components is { } components) to.Components = components;
            Strip(from, to);
            above.Add(to);
            foreach (var child in from.Children) AddMade(child, to);
        }

        void Strip(Node from, Node to)
        {
            to.Behaviours.Clear();
            to.BehaviourFields = null;
            (to.Tag, to.PrefabSource) = (null, null);
            if (to.Components is not { } all) return;
            to.Components = new()
            {
                MeshRenderer = all.MeshRenderer is { } drawn && _settings.Material is not null ? drawn with { Overrides = null } : all.MeshRenderer,
                Surface = _settings.Material is null ? all.Surface : null, Sprite = all.Sprite, SpriteAnimator = all.SpriteAnimator, SpriteRig = all.SpriteRig,
                Animator = all.Animator is { } animator ? animator with { Constraints = null } : null, MorphTargets = all.MorphTargets,
            };
            if (from.MeshRenderer is not { } renderer || to.MeshRenderer is not { } copy) return;
            copy.CopyFrom(renderer);
            if (_settings.Material is { } material) copy.Material = material;
        }
    }

    private void Mark(Node node, bool ghost)
    {
        _host.SetGhost(node, ghost);
        foreach (var child in node.Children) Mark(child, ghost);
    }
}
