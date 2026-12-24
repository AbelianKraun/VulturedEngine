using System.Numerics;

namespace Vultured;

/// <summary>
/// The runtime half of the Cable component, from <c>App.GetCable(node)</c>. It exists while the node has
/// <see cref="NodeComponents.Cable"/> settings and follows them. A script changes the length, holds and lets go of the ends,
/// pins joints in between, cuts the cable and reads its points and pull.
/// </summary>
public sealed class Cable
{
    /// <summary>A node that holds a joint, found once and kept.</summary>
    private struct Grip
    {
        public string? Id;
        public Guid Key;
        public Node? Node;
        public Node? BodyNode;
        public object? BodySettings;
        public ICableBody? Body;
        /// <summary><see cref="Vultured.Node.Edits"/> when the search found nothing, which holds until a node changes.</summary>
        public long? MissedAt;
    }

    private struct PinnedJoint
    {
        public int Joint;
        public Vector3 Offset;
        public Grip Grip;
    }

    private CableSettings? _checked;
    private bool _valid;
    private Grip _start, _end;
    private readonly List<PinnedJoint> _pins = [];
    private CableChain? _chain;
    private ICableContacts? _contacts;
    private float _target;
    private (float Length, float Slack) _lengthFrom;
    private long _steps;

    // At rest a cable is not simulated until something it hangs on, lies on or feels changes.
    private const float SleepSpeed = 0.02f, SleepSeconds = 0.5f;
    private float _still;
    private CableSettings? _sleepsWith;
    private int _restsOn;
    private Vector3 _sleepAir;
    private (bool Start, bool End) _sleepsHeld;

    private Mesh? _mesh;
    private Vertex[] _vertices = [];
    private Vector3[] _joints = [], _centers = [];
    private Vector3 _side = Vector3.UnitZ;
    private (CableSettings Settings, Vector3 Start, Vector3 End, bool HoldsStart, bool HoldsEnd, long Steps, float Alpha)? _drawn;

    internal Cable(Node node) => Node = node;

    public Node Node { get; }

    /// <summary>The component's settings on the node. Assigning replaces them, as editing the component does.</summary>
    public CableSettings Settings
    {
        get => Node.Components?.Cable ?? _checked ?? new();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            Node.Components = (Node.Components ?? new()) with { Cable = value };
        }
    }

    /// <summary>Metres per second at which a simulated cable is wound in or out when its length changes.</summary>
    public float ReelSpeed { get; set => field = value > 0 && float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value)); } = 2;

    /// <summary>
    /// Metres of cable without load. Assigning winds a simulated cable in or out from where it is, at <see cref="ReelSpeed"/>;
    /// <see cref="CableSettings.Length"/> gives the length it starts with.
    /// </summary>
    public float Length
    {
        get => Refresh() ? Target() : 0;
        set
        {
            if (Settings.Mode == CableMode.Simulated) Chain();
            Settings = Settings with { Length = MathF.Max(value, 0.01f) };
        }
    }

    /// <summary>Metres along the cable as it is now, stretch included.</summary>
    public float CurrentLength
    {
        get
        {
            var points = Points;
            var length = 0f;
            for (var index = 1; index < points.Length; index++) length += Vector3.Distance(points[index - 1], points[index]);
            return length;
        }
    }

    /// <summary>The strongest pull in the cable during the last physics step, in newtons. 0 for a static one.</summary>
    public float Tension
    {
        get
        {
            var most = 0f;
            foreach (var pull in _chain?.Tension ?? []) most = MathF.Max(most, pull);
            return most;
        }
    }

    /// <summary>The pull at each end of the cable in the last physics step, in newtons.</summary>
    public (float Start, float End) EndTension => _chain is { } chain ? (chain.Tension[0], chain.Tension[^1]) : default;

    /// <summary>
    /// The joints in world space, from the start to the end: one more than the segments. They are where the last physics step
    /// left them, and the span is valid until the next one.
    /// </summary>
    public ReadOnlySpan<Vector3> Points
    {
        get
        {
            if (!Refresh()) return [];
            if (_chain is { } chain) return chain.X;
            if (_joints.Length != _checked!.Segments + 1) _joints = new Vector3[_checked.Segments + 1];
            Lay(_joints);
            return _joints;
        }
    }

    /// <summary>Whether the cable is simulated and has started.</summary>
    public bool IsSimulated => _chain is not null;

    /// <summary>The cable lies or hangs still and costs next to nothing until something moves it.</summary>
    public bool IsSleeping => _sleepsWith is not null;

    /// <summary>Simulates a sleeping cable again. The engine does it when an end, a collider, the wind or the settings change.</summary>
    public void WakeUp() => (_sleepsWith, _still) = (null, 0);

    /// <summary>
    /// The air that moves this cable in place of the scene's wind; null is the scene's. <see cref="CableSettings.Wind"/> comes
    /// on top.
    /// </summary>
    public IWind? Air { get; set; }

    /// <summary>
    /// The pull went over <see cref="CableSettings.BreakTension"/> and the cable is now two. The argument is the other half,
    /// as <see cref="Cut"/> returns it.
    /// </summary>
    public event Action<Node?>? Broken;

    // ---- What scripts do ---------------------------------------------------------------------------------------

    /// <summary>Holds an end at a point of <paramref name="node"/>, in its axes. A dynamic body on it or above it feels the pull.</summary>
    public void Attach(CableEnd end, Node node, Vector3 offset = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        var settings = Settings with { Length = Length };
        Settings = end == CableEnd.Start ? settings with { StartNode = node.Id.ToString(), StartOffset = offset, StartFree = false }
            : settings with { EndNode = node.Id.ToString(), EndNodeOffset = offset, EndFree = false };
    }

    /// <summary>Holds an end at a point of the world, which moves only with the cable's own node.</summary>
    public void AttachAt(CableEnd end, Vector3 position)
    {
        if (!Matrix4x4.Invert(Node.WorldMatrix, out var inverse)) throw new InvalidOperationException($"'{Node.Name}' has no size to attach in.");
        var offset = Vector3.Transform(position, inverse);
        var settings = Settings with { Length = Length };
        Settings = end == CableEnd.Start ? settings with { StartNode = null, StartOffset = offset, StartFree = false }
            : settings with { EndNode = null, EndOffset = offset, EndFree = false };
    }

    /// <summary>Lets go of an end, which falls.</summary>
    public void Detach(CableEnd end)
    {
        var settings = Settings with { Length = Length };
        Settings = end == CableEnd.Start ? settings with { StartFree = true } : settings with { EndFree = true };
    }

    /// <summary>
    /// Cuts the cable at the joint nearest to <paramref name="at"/>, a share of its length from the start. This cable keeps the
    /// part at the start; the rest becomes a cable on a new node beside this one, which goes on moving as it did. An end held
    /// at a point of this cable's node stays held by that node. A static cable turns into two simulated ones.
    /// </summary>
    /// <returns>The node of the other half, or null when a single link was left, which then lets go of its end.</returns>
    public Node? Cut(float at = 0.5f)
    {
        if (!(at is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(at), "Cut a cable at a share of its length from 0 to 1.");
        var chain = Chain();
        return CutAt(Math.Clamp((int)MathF.Round(at * chain.Links), 1, Math.Max(1, chain.Links - 1)));
    }

    /// <summary>The joint nearest to a world position, for <see cref="Pin(int, Vector3?)"/>, and how far it is.</summary>
    public int NearestPoint(Vector3 position, out float distance)
    {
        var points = Points;
        var best = 0;
        for (var index = 1; index < points.Length; index++)
            if (Vector3.DistanceSquared(points[index], position) < Vector3.DistanceSquared(points[best], position)) best = index;
        distance = points.Length > 0 ? Vector3.Distance(points[best], position) : float.PositiveInfinity;
        return best;
    }

    /// <summary>Holds a joint between the ends at a world position, or where it is. Pins are not saved with the scene.</summary>
    public void Pin(int point, Vector3? position = null)
    {
        var chain = Chain();
        CheckInner(chain, point);
        Unpin(point);
        WakeUp();
        _pins.Add(new() { Joint = point, Offset = position ?? chain.X[point] });
    }

    /// <summary>Holds a joint between the ends at a point of <paramref name="node"/>, in its axes. Its dynamic body feels the pull.</summary>
    public void Pin(int point, Node node, Vector3 offset = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        CheckInner(Chain(), point);
        Unpin(point);
        WakeUp();
        _pins.Add(new() { Joint = point, Offset = offset, Grip = new() { Id = node.Id.ToString(), Key = node.Id, Node = node } });
    }

    /// <summary>Lets go of a pinned joint; false when it was free.</summary>
    public bool Unpin(int point)
    {
        if (_pins.RemoveAll(pin => pin.Joint == point) == 0) return false;
        WakeUp();
        return true;
    }

    /// <summary>Whether <see cref="Pin(int, Vector3?)"/> holds a joint.</summary>
    public bool IsPinned(int point) => _pins.Exists(pin => pin.Joint == point);

    /// <summary>Puts the cable back at rest between its ends as they are now, and lets go of the pins.</summary>
    public void Reset()
    {
        _pins.Clear();
        _chain = null;
        WakeUp();
    }

    private static void CheckInner(CableChain chain, int point)
    {
        if (point <= 0 || point >= chain.Links) throw new ArgumentOutOfRangeException(nameof(point), $"Pin a joint between the ends: 1 to {chain.Links - 1}. Attach holds the ends.");
    }

    // ---- Settings and ends -------------------------------------------------------------------------------------

    /// <summary>Follows the settings. False when they make no cable.</summary>
    internal bool Refresh()
    {
        if (Node.Components?.Cable is not { } settings) return false;
        if (ReferenceEquals(settings, _checked)) return _valid;
        try
        {
            settings.Validate();
            _valid = true;
        }
        catch (ArgumentException error)
        {
            _valid = false;
            Log.Write(LogLevel.Warning, $"Cable on '{Node.Name}': {error.Message}", new(LogTopic.Game, Node));
        }
        if (_chain is not null && (settings.Mode == CableMode.Static || settings.Segments != _chain.Links || settings.In2D != _chain.Planar)) Reset();
        _checked = settings;
        return _valid;
    }

    private Node Root
    {
        get
        {
            var node = Node;
            while (node.Parent is { } parent) node = parent;
            return node;
        }
    }

    private Node? Find(ref Grip grip, string? id)
    {
        if (id is null) return Node;
        if (grip.Id != id) grip = new() { Id = id, Key = Guid.TryParse(id, out var key) ? key : default };
        if (grip.MissedAt == Node.Edits) return null;
        var root = Root;
        if (grip.Node is { } known && known.Id == grip.Key)
        {
            while (known.Parent is { } parent) known = parent;
            if (known == root) return grip.Node;
        }
        grip.Node = ElectricArcState.ResolveNode(root, id);
        grip.MissedAt = grip.Node is null ? Node.Edits : null;
        return grip.Node;
    }

    /// <summary>Where the settings put an end, and the node that holds it: null for a free end and for one whose node is gone.</summary>
    private Vector3 Place(CableEnd end, out Node? holder)
    {
        var settings = _checked!;
        Vector3 at;
        if (end == CableEnd.Start)
        {
            holder = Find(ref _start, settings.StartNode);
            at = Vector3.Transform(settings.StartOffset, (holder ?? Node).WorldMatrix);
            if (settings.StartFree) holder = null;
        }
        else
        {
            holder = Find(ref _end, settings.EndNode);
            at = holder is null || settings.EndNode is null ? Vector3.Transform(settings.EndOffset, Node.WorldMatrix)
                : Vector3.Transform(settings.EndNodeOffset, holder.WorldMatrix);
            if (settings.EndFree) holder = null;
        }
        return settings.In2D ? at with { Z = Node.WorldMatrix.M43 } : at;
    }

    /// <summary>The space an end's offset is in.</summary>
    internal Matrix4x4 AxesOf(CableEnd end) =>
        ((end == CableEnd.Start ? Find(ref _start, _checked!.StartNode) : Find(ref _end, _checked!.EndNode)) ?? Node).WorldMatrix;

    /// <summary>Where the ends are drawn, and whether something holds them.</summary>
    internal (Vector3 Start, Vector3 End, bool HoldsStart, bool HoldsEnd) Ends()
    {
        var (start, end) = (Place(CableEnd.Start, out var first), Place(CableEnd.End, out var last));
        return (start, end, first is not null, last is not null);
    }

    private float Target()
    {
        var settings = _checked!;
        if (settings.Length > 0) return settings.Length;
        // A simulated cable keeps the length it started with, whatever its ends do.
        if (_chain is null || _lengthFrom != (0, settings.Slack))
        {
            _lengthFrom = (0, settings.Slack);
            _target = MathF.Max(0.01f, Vector3.Distance(Place(CableEnd.Start, out _), Place(CableEnd.End, out _)) * (1 + settings.Slack));
        }
        return _target;
    }

    /// <summary>The resting shape between the ends as they are drawn.</summary>
    private void Lay(Span<Vector3> points)
    {
        var (start, end, holdsStart, holdsEnd) = Ends();
        var length = Target();
        if (holdsStart == holdsEnd)
        {
            CableShape.Hang(start, end, length, points);
            return;
        }
        var from = holdsStart ? start : end;
        for (var index = 0; index < points.Length; index++)
        {
            var share = (float)index / (points.Length - 1);
            points[index] = from - Vector3.UnitY * (length * (holdsStart ? share : 1 - share));
        }
    }

    // ---- Simulation --------------------------------------------------------------------------------------------

    private CableChain Chain()
    {
        if (!Refresh()) throw new InvalidOperationException($"The cable on '{Node.Name}' has no valid settings.");
        if (_checked!.Mode == CableMode.Static)
        {
            Settings = _checked with { Mode = CableMode.Simulated };
            Refresh();
        }
        if (_chain is not null) return _chain;
        var settings = _checked!;
        var target = Target();
        var chain = new CableChain(settings.Segments) { Planar = settings.In2D };
        Span<Vector3> points = stackalloc Vector3[settings.Segments + 1];
        Lay(points);
        chain.Place(points);
        // Ends too far apart start with a cable that reaches, and it is wound in from there.
        for (var link = 0; link < chain.Links; link++) chain.Rest[link] = MathF.Max(target / chain.Links, Vector3.Distance(points[link], points[link + 1]));
        chain.SetMass(settings.MassPerMeter);
        (_lengthFrom, _target, _contacts) = ((settings.Length, settings.Slack), target, null);
        return _chain = chain;
    }

    /// <summary>Readies the chain for a step. False when there is nothing to simulate.</summary>
    internal bool BeginStep(SceneCables cables, float seconds)
    {
        if (!Refresh() || _checked!.Mode == CableMode.Static) return false;
        var settings = _checked;
        if (IsSleeping)
        {
            if (StaysAsleep(cables, seconds)) return false;
            WakeUp();
        }
        var chain = Chain();
        (chain.Radius, chain.Friction, chain.Damping) = (settings.Radius, settings.Friction, settings.Damping);
        (chain.Bend, chain.Stiffness, chain.LayerMask) = (settings.BendStiffness, settings.Stiffness, settings.LayerMask);
        chain.Gravity = settings.In2D ? cables.Gravity2D : cables.Gravity;
        Reel(chain, settings, seconds);
        chain.SetMass(settings.MassPerMeter);

        chain.Holders.Clear();
        for (var joint = 0; joint < chain.Joints; joint++) chain.Release(joint);
        var at = Place(CableEnd.Start, out var holder);
        if (holder is not null) Hold(chain, cables, seconds, 0, holder, at, ref _start);
        at = Place(CableEnd.End, out holder);
        if (holder is not null) Hold(chain, cables, seconds, chain.Links, holder, at, ref _end);
        for (var index = _pins.Count - 1; index >= 0; index--)
        {
            var pin = _pins[index];
            if (pin.Grip.Id is not { } id) chain.Hold(pin.Joint, pin.Offset, seconds);
            else if (Find(ref pin.Grip, id) is { } node) Hold(chain, cables, seconds, pin.Joint, node, Vector3.Transform(pin.Offset, node.WorldMatrix), ref pin.Grip);
            else
            {
                _pins.RemoveAt(index);
                continue;
            }
            _pins[index] = pin;
        }
        chain.Begin(Air ?? cables.Wind, settings.WindInfluence, settings.GlobalWind, settings.Wind, Node.LayerMask);
        _contacts = settings.Collide ? _contacts ?? cables.CreateContacts(settings.In2D) : null;
        _contacts?.Gather(chain, seconds);
        return true;
    }

    private bool StaysAsleep(SceneCables cables, float seconds)
    {
        var chain = _chain!;
        if (!ReferenceEquals(_sleepsWith, _checked)) return false;
        var at = Place(CableEnd.Start, out var holder);
        // A node that held an end may have left the scene, or come back.
        if (holder is not null != _sleepsHeld.Start || holder is not null && !Rests(cables, 0, holder, at, ref _start)) return false;
        at = Place(CableEnd.End, out holder);
        if (holder is not null != _sleepsHeld.End || holder is not null && !Rests(cables, chain.Links, holder, at, ref _end)) return false;
        for (var index = 0; index < _pins.Count; index++)
        {
            var pin = _pins[index];
            if (pin.Grip.Id is not { } id) continue;
            if (Find(ref pin.Grip, id) is not { } node || !Rests(cables, pin.Joint, node, Vector3.Transform(pin.Offset, node.WorldMatrix), ref pin.Grip)) return false;
            _pins[index] = pin;
        }
        if (Vector3.DistanceSquared(AirAt(cables), _sleepAir) > 0.05f * 0.05f) return false;
        _contacts?.Gather(chain, seconds);
        return (_contacts?.Signature ?? 0) == _restsOn;
    }

    private bool Rests(SceneCables cables, int joint, Node holder, Vector3 position, ref Grip grip) =>
        cables.FindBody(holder, _checked!.In2D, ref grip.BodyNode, ref grip.BodySettings, ref grip.Body) is { IsPulled: true } body ? body.IsSleeping
            : Vector3.DistanceSquared(position, _chain!.X[joint]) < 1e-8f;

    private Vector3 AirAt(SceneCables cables) => _checked!.WindInfluence == 0 ? Vector3.Zero
        : (Air ?? cables.Wind).At(_chain!.X[_chain.Joints / 2], Node.LayerMask, _checked.GlobalWind) * _checked.WindInfluence;

    private void Reel(CableChain chain, CableSettings settings, float seconds)
    {
        var length = 0f;
        foreach (var rest in chain.Rest) length += rest;
        var change = Math.Clamp(Target() - length, -ReelSpeed * seconds, ReelSpeed * seconds);
        chain.Reel = MathF.Abs(change) < 1e-5f ? 1 : MathF.Pow((length + change) / length, 1f / CableChain.Substeps);
    }

    private void Hold(CableChain chain, SceneCables cables, float seconds, int joint, Node holder, Vector3 position, ref Grip grip)
    {
        if (cables.FindBody(holder, _checked!.In2D, ref grip.BodyNode, ref grip.BodySettings, ref grip.Body) is { } body)
        {
            if (!chain.Holders.Contains(body)) chain.Holders.Add(body);
            // The node shows its body between two steps; the pull acts where the body is.
            if (body.IsPulled)
            {
                var load = cables.Load(body);
                load.Holds++;
                chain.Hold(joint, load, body.Follow(grip.BodyNode!, position));
                return;
            }
        }
        chain.Hold(joint, position, seconds);
    }

    /// <summary>A body it pulls hangs on something else too.</summary>
    internal bool IsCoupled(SceneCables cables)
    {
        foreach (var body in _chain!.Holders)
            if (body.IsPulled && cables.Load(body).Holds > 1) return true;
        return false;
    }

    internal void Predict(float h, float end) => _chain!.Predict(h, end);
    internal void Pull(float h) => _chain!.Pull(h);
    internal void Finish(float h) => _chain!.Finish(_contacts, h);

    internal void EndStep(SceneCables cables, float seconds)
    {
        var chain = _chain!;
        _steps++;
        if (!chain.IsFinite)
        {
            Log.Write(LogLevel.Warning, $"Cable on '{Node.Name}': the simulation ran away and starts again.", new(LogTopic.Game, Node));
            Reset();
            return;
        }
        _contacts?.End(chain);
        _still = chain.Speed < SleepSpeed && chain.Reel == 1 && PulledBodiesSleep(chain) ? _still + seconds : 0;
        if (_still < SleepSeconds) return;
        chain.Settle();
        (_sleepsWith, _sleepAir) = (_checked, AirAt(cables));
        var (_, _, holdsStart, holdsEnd) = Ends();
        _sleepsHeld = (holdsStart, holdsEnd);
        _contacts?.Gather(chain, seconds);
        _restsOn = _contacts?.Signature ?? 0;
    }

    private static bool PulledBodiesSleep(CableChain chain)
    {
        foreach (var body in chain.Holders)
            if (body.IsPulled && !body.IsSleeping) return false;
        return true;
    }

    /// <summary>Breaks the cable when the last step pulled too hard.</summary>
    internal void CheckBreak()
    {
        // The script of a cable that broke before this one may have removed or changed it.
        if (!Refresh() || _chain is not { } chain || _checked is not { BreakTension: > 0 and var limit }) return;
        var worst = 0;
        for (var link = 1; link < chain.Links; link++)
            if (chain.Tension[link] > chain.Tension[worst]) worst = link;
        if (!(chain.Tension[worst] > limit)) return;
        if (chain.Links == 1 && _checked is { StartFree: true } or { EndFree: true })
        {
            // The last link has nothing left to part from but the end that holds it.
            if (_checked is { StartFree: true, EndFree: true }) return;
            Detach(_checked.StartFree ? CableEnd.End : CableEnd.Start);
            Broken?.Invoke(null);
            return;
        }
        // Beside a held end the link itself goes; the joint that is held stays on its anchor.
        var other = CutAt(Math.Clamp(worst > 0 ? worst : 1, 1, Math.Max(1, chain.Links - 1)));
        Broken?.Invoke(other);
    }

    private Node? CutAt(int joint)
    {
        var (chain, settings) = (_chain!, _checked!);
        if (chain.Links == 1)
        {
            Detach(CableEnd.End);
            return null;
        }
        var (first, second) = (new CableChain(joint) { Planar = chain.Planar }, new CableChain(chain.Links - joint) { Planar = chain.Planar });
        first.TakeFrom(chain, 0);
        second.TakeFrom(chain, joint);

        var piece = new Node($"{Node.Name} (cut)") { Visible = Node.Visible, LayerMask = Node.LayerMask, Tag = Node.Tag };
        (piece.Transform.Position, piece.Transform.Rotation, piece.Transform.Scale) = (Node.Transform.Position, Node.Transform.Rotation, Node.Transform.Scale);
        var rest = settings with { StartNode = null, StartFree = true, Segments = second.Links, Length = Sum(second.Rest), Mode = CableMode.Simulated };
        // The new node stands still where a body or a script moves this one.
        if (rest is { EndNode: null, EndFree: false })
            rest = rest with { EndNode = Node.Id.ToString(), EndNodeOffset = rest.EndOffset };
        piece.Components = new() { Cable = rest, MeshRenderer = Node.Components!.MeshRenderer, Surface = Node.Components.Surface };
        if (Node.MeshRenderer is { } renderer) piece.MeshRenderer!.CopyFrom(renderer);

        var other = piece.Runtime.Cable!;
        other.Air = Air;
        foreach (var pin in _pins)
            if (pin.Joint > joint) other._pins.Add(pin with { Joint = pin.Joint - joint });
        _pins.RemoveAll(pin => pin.Joint >= joint);
        other.Adopt(second);
        Settings = settings with { EndNode = null, EndFree = true, Segments = first.Links, Length = Sum(first.Rest), Mode = CableMode.Simulated };
        Adopt(first);
        (Node.Parent ?? Node).Add(piece);
        return piece;

        static float Sum(float[] rest)
        {
            var sum = 0f;
            foreach (var length in rest) sum += length;
            return sum;
        }
    }

    private void Adopt(CableChain chain)
    {
        _chain = null;
        Refresh();
        (_chain, _contacts, _drawn) = (chain, null, null);
        WakeUp();
    }

    // ---- Drawing -----------------------------------------------------------------------------------------------

    /// <summary>
    /// The tube in world space as it stands <paramref name="alpha"/> of the way between the last two steps. It is written again
    /// only when something moved, so a cable at rest costs a comparison.
    /// </summary>
    internal Mesh? Draw(float alpha)
    {
        if (!Refresh()) return null;
        var settings = _checked!;
        var (start, end, holdsStart, holdsEnd) = Ends();
        var now = (settings, start, end, holdsStart, holdsEnd, _steps, _chain is null || IsSleeping ? 0 : alpha);
        if (_mesh is not null && _drawn == now) return _mesh;
        _drawn = now;

        var links = _chain?.Links ?? settings.Segments;
        var rings = CableShape.Rings(links, settings.Smoothness);
        if (_centers.Length != rings) _centers = new Vector3[rings];
        var length = 0f;
        if (_chain is { } chain)
        {
            if (_joints.Length != links + 1) _joints = new Vector3[links + 1];
            for (var joint = 0; joint <= links; joint++) _joints[joint] = Vector3.Lerp(chain.StepStart[joint], chain.X[joint], alpha);
            // The ends stay on their nodes as these are drawn.
            if (holdsStart) _joints[0] = start;
            if (holdsEnd) _joints[^1] = end;
            foreach (var rest in chain.Rest) length += rest;
            CableShape.Smooth(_joints, settings.Smoothness, _centers);
        }
        else
        {
            Lay(_centers);
            length = Target();
        }

        var count = CableShape.VertexCount(rings, settings.Sides);
        var usage = _chain is null ? MeshUsage.Static : MeshUsage.Dynamic;
        if (_mesh is { } old && old.Usage != usage && usage == MeshUsage.Dynamic) Release();
        var layout = _mesh is null || _vertices.Length != count || _mesh.IndexCount != 3 * (2 * (rings - 1) * settings.Sides + 2 * (settings.Sides - 2));
        if (_vertices.Length != count) _vertices = new Vertex[count];
        CableShape.Tube(_centers, settings.Radius, settings.Sides, length / settings.MetersPerV, ref _side, _vertices);
        if (_mesh is null) _mesh = Mesh.CreateHosted(_vertices, CableShape.Indices(rings, settings.Sides), usage);
        else if (layout) _mesh.SetGeometry(_vertices, CableShape.Indices(rings, settings.Sides));
        else _mesh.SetVertices(_vertices);
        return _mesh;
    }

    /// <summary>Gives the tube back; drawing the cable makes a new one.</summary>
    internal void Release()
    {
        _mesh?.Dispose();
        (_mesh, _drawn) = (null, null);
    }
}
