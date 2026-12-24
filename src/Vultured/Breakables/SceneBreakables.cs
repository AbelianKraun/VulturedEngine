using System.Numerics;
using System.Text.Json.Nodes;

namespace Vultured;

/// <summary>
/// The breakable objects of a running scene and what has come off them. The desktop and the web player use the same; only
/// the bodies behind <see cref="IFragmentWorld"/> differ.
/// </summary>
internal sealed class SceneBreakables(Scene scene)
{
    // Pieces that have just come apart still touch; what they do to each other breaks nothing more.
    private const float Settling = 0.05f;
    private const float FastestDebris = 30;
    private const float QuickFade = 0.3f;

    private readonly List<Breakable> _all = [];
    private readonly List<Fragment> _debris = [];
    private readonly Stack<Node> _spare = [];
    private readonly Dictionary<string, FractureData> _registered = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FractureData> _resolved = new(StringComparer.Ordinal);
    private AppServices? _app;
    private IFragmentWorld? _world;
    private long _edits = -1;

    /// <summary>Tells the scripts on a node; the host of the scene sets it.</summary>
    public Action<BreakEvent>? Notify { get; set; }
    /// <summary>The material of a key; null draws the inside like the outside.</summary>
    public Func<string, Material?>? ResolveMaterial { get; set; }

    public event Action<BreakEvent>? Broken;

    public IReadOnlyList<Fragment> Debris => _debris;
    public IReadOnlyList<Breakable> All => _all;
    /// <summary>What it holds per node, for tests of leaks.</summary>
    public int Tracked => _all.Count + _debris.Count;

    public void Connect(AppServices app, IFragmentWorld world) => (_app, _world) = (app, world);

    /// <summary>The scene stopped running: what broke is whole again, as the scene file has it.</summary>
    public void Disconnect()
    {
        _world = null;
        foreach (var debris in _debris.ToArray()) Remove(debris);
        foreach (var breakable in _all.ToArray()) Leave(breakable);
        _spare.Clear();
        _registered.Clear();
        _resolved.Clear();
        (_app, Notify, ResolveMaterial, Broken, _edits) = (null, null, null, null, -1);
    }

    public void Register(string name, FractureData data)
    {
        _registered[name] = data;
        // An object of the scene file may have asked for the name before a script gave it.
        foreach (var breakable in _all)
            if (breakable.Settings.Fracture == name && breakable.LookAgain()) breakable.Whole();
    }

    public FractureData? Resolve(string key)
    {
        if (_registered.TryGetValue(key, out var data) || _resolved.TryGetValue(key, out data)) return data;
        return scene.ResolveFracture?.Invoke(key) is { } found ? _resolved[key] = found : throw new KeyNotFoundException($"There is no fracture '{key}'.");
    }

    /// <summary>Once a frame, before the physics: finds the breakables and ages the debris.</summary>
    public void Update(float seconds)
    {
        if (_world is null) return;
        if (_edits != Node.Edits)
        {
            Collect(scene.Root);
            for (var index = _all.Count - 1; index >= 0; index--)
                if (_all[index].Node.Components?.Breakable is null || !InScene(_all[index].Node)) Leave(_all[index]);
            _edits = Node.Edits;
        }
        var over = _debris.Count(static debris => debris.Fade is null) - scene.DebrisBudget;
        for (var index = 0; index < _debris.Count; index++)
        {
            var debris = _debris[index];
            debris.Age += seconds;
            // The oldest come first.
            if (debris.Fade is null)
            {
                if (over-- > 0) debris.Fade = (QuickFade, QuickFade);
                else if (debris.Settings.DebrisLifetime is > 0 and var life && debris.Age >= life) debris.Fade = (debris.Settings.DebrisFade, debris.Settings.DebrisFade);
            }
            var gone = debris.Body is not { IsGone: false } || !InScene(debris.Node);
            if (!gone && debris.Fade is { } fade)
            {
                var (left, whole) = (fade.Left - seconds, fade.Whole);
                debris.Fade = (left, whole);
                gone = left <= 0;
                if (!gone) debris.Node.Transform.Scale = debris.Scale * (left / whole);
            }
            if (gone)
            {
                Remove(debris);
                index--;
            }
        }
    }

    private void Collect(Node node)
    {
        if (node.Components?.Breakable is not null) Adopt(node);
        var children = node.Children;
        for (var index = 0; index < children.Count; index++)
            if (!children[index].Transient) Collect(children[index]);
    }

    /// <summary>The breakable of a node, ready to be hit.</summary>
    public Breakable? Adopt(Node node)
    {
        if (node.Runtime.Breakable is not { } breakable) return null;
        if (breakable.Scene is null && _world is not null && InScene(node))
        {
            breakable.Scene = this;
            _all.Add(breakable);
            // Asks for the hits of its body, and has the pieces ready before the first one.
            breakable.Whole();
        }
        return breakable;
    }

    private bool InScene(Node node)
    {
        while (node.Parent is { } parent) node = parent;
        return node == scene.Root;
    }

    /// <summary>Lets go of a breakable that leaves the scene. Its debris stays until its time is up.</summary>
    public void Leave(Breakable breakable)
    {
        if (!_all.Remove(breakable)) return;
        if (breakable.Rest is { } rest) MakeWhole(rest);
        (breakable.Scene, breakable.Graph) = (null, null);
        _wholes.Remove(breakable);
    }

    public void Remove(IEnumerable<Node> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.Components?.Breakable is not null && node.Runtime.Breakable is { } breakable) Leave(breakable);
            if (_debris.Find(debris => debris.Node == node) is { } gone) Remove(gone);
        }
    }

    private readonly Dictionary<Breakable, Fragment> _wholes = [];

    /// <summary>All pieces at the node, before anything came off.</summary>
    public Fragment WholeOf(Breakable breakable, FractureGraph graph)
    {
        if (_wholes.TryGetValue(breakable, out var whole) && whole.Graph == graph)
        {
            whole.Settings = breakable.Settings;
            if (whole.Body is { IsGone: false }) return whole;
        }
        else
        {
            Matrix4x4.Decompose(breakable.Node.WorldMatrix, out var scale, out _, out _);
            _wholes[breakable] = whole = new(breakable, graph, [.. Enumerable.Range(0, graph.Data.Pieces.Count)], breakable.Node, default, scale);
        }
        whole.Body = _world!.BodyOf(whole);
        return whole;
    }

    public IEnumerable<Fragment> DebrisOf(Breakable breakable) => _debris.Where(debris => debris.Owner == breakable);

    public void Repair(Breakable breakable)
    {
        foreach (var debris in DebrisOf(breakable).ToArray()) Remove(debris);
        if (breakable.Rest is { } rest) MakeWhole(rest);
        _wholes.Remove(breakable);
    }

    private void MakeWhole(Fragment rest)
    {
        foreach (var piece in rest.Views.Keys.ToArray()) Return(rest, piece);
        if (rest.Body is { IsGone: false } body) body.Restore();
        (rest.Owner.Rest, rest.Owner.ShowsPieces) = (null, false);
    }

    // ---- Hits --------------------------------------------------------------------------------------------------

    /// <param name="throws">Whether the pieces that come off fly on with what is left of the impulse. A body that hit keeps that itself.</param>
    /// <returns>How many pieces came off, and the part of the impulse that it took.</returns>
    public (int Released, float Absorbed) Strike(Fragment fragment, Vector3 point, Vector3 impulse, float radius, Node? by, bool throws)
    {
        var size = impulse.Length();
        if (fragment.Settings.Problem is not null || size < fragment.Settings.DamageThreshold * fragment.Settings.Strength || !throws && fragment.IsDebris && fragment.Age < Settling) return default;
        var share = new float[fragment.Pieces.Count];
        var nearest = float.PositiveInfinity;
        for (var index = 0; index < share.Length; index++)
            nearest = MathF.Min(nearest, share[index] = Vector3.Distance(point, fragment.ToWorld(fragment.Data.Pieces[fragment.Pieces[index]].Center)));
        // The nearest piece takes the whole hit, however large the pieces are.
        for (var index = 0; index < share.Length; index++) share[index] = MathF.Max(0, 1 - (share[index] - nearest) / radius);
        if (!fragment.Graph.Load(fragment.Pieces, share, size, fragment.Settings)) return default;
        var absorbed = MathF.Min(size, fragment.Settings.Strength);
        return (Separate(fragment, point, impulse, throws ? impulse * (1 - absorbed / size) : default, share, by), absorbed);
    }

    /// <summary>An explosion, before it pushes the bodies around it. Every piece takes what reaches it.</summary>
    public void Blast(Fragment fragment, Vector3 position, float radius, float impulse)
    {
        if (fragment.Settings.Problem is not null || fragment.Pieces.Count == 0) return;
        impulse = MathF.Abs(impulse);
        var share = new float[fragment.Pieces.Count];
        for (var index = 0; index < share.Length; index++)
        {
            var piece = fragment.Data.Pieces[fragment.Pieces[index]];
            var (at, reach) = (fragment.ToWorld(piece.Center), ((piece.Max - piece.Min) * fragment.Scale).Length() / 4);
            share[index] = Math.Clamp(1 - MathF.Max(0, Vector3.Distance(position, at) - reach) / radius, 0, 1);
        }
        var most = share.Max();
        if (!(most > 0) || !fragment.Graph.Load(fragment.Pieces, share, impulse, fragment.Settings)) return;
        var nearest = fragment.ToWorld(fragment.Data.Pieces[fragment.Pieces[Array.IndexOf(share, most)]].Center);
        Separate(fragment, nearest, ForceZones.Away(position, nearest) * (impulse * most), default, share, null);
    }

    /// <summary>Every body that an explosion can break.</summary>
    public Fragment[] Targets()
    {
        if (_world is null) return [];
        Update(0);
        return [.. _all.Select(static breakable => breakable.Whole()).OfType<Fragment>(), .. _debris.Where(static debris => debris.Fade is null)];
    }

    public int Cut(Fragment fragment, Vector3 point, float radius, Vector3 impulse)
    {
        var free = new List<int>();
        var share = new float[fragment.Pieces.Count];
        for (var index = 0; index < share.Length; index++)
        {
            var piece = fragment.Data.Pieces[fragment.Pieces[index]];
            // The distance to the piece and not to its middle, or a small hit would find nothing.
            var near = Vector3.Clamp(fragment.ToMesh(point), piece.Min, piece.Max);
            if (Vector3.Distance(fragment.ToWorld(near), point) > radius) continue;
            free.Add(fragment.Pieces[index]);
            share[index] = 1;
        }
        fragment.Graph.Free(free);
        return free.Count == 0 ? 0 : Separate(fragment, point, impulse, impulse, share, null);
    }

    // ---- Coming apart ------------------------------------------------------------------------------------------

    /// <summary>Turns what no longer hangs on the rest into debris.</summary>
    /// <param name="push">In N·s, shared by the pieces that come off, by their mass and <paramref name="share"/>.</param>
    private int Separate(Fragment from, Vector3 point, Vector3 impulse, Vector3 push, float[] share, Node? by)
    {
        var islands = from.Graph.Islands(from.Pieces);
        var staying = Staying(from, islands);
        var leaving = islands.Where(island => !staying.Contains(island)).ToList();
        if (leaving.Count == 0) return 0;

        var (owner, data) = (from.Owner, from.Data);
        var density = from.Body is { IsFree: true } whole ? whole.Mass / MathF.Max(1e-9f, from.Pieces.Sum(from.VolumeOf)) : from.Settings.Density;
        var shares = from.Pieces.Zip(share).ToDictionary(static pair => pair.First, static pair => pair.Second);
        var weight = leaving.Sum(island => island.Sum(piece => shares[piece] * from.VolumeOf(piece) * density));
        var (_, turned) = from.Pose;
        var spin = from.Body is { IsFree: true } ? from.Body.Angular : Vector3.Zero;
        var starts = leaving.Select(island => from.ToWorld(Fragment.MiddleOf(data, island))).ToArray();
        var speeds = starts.Select(start => from.Body is { IsFree: true } body ? body.VelocityAt(start) : Vector3.Zero).ToArray();

        if (!from.IsDebris && owner.Rest is null)
        {
            foreach (var piece in from.Pieces) Show(from, piece, from.Node);
            (owner.Rest, owner.ShowsPieces) = (from, true);
        }
        from.Pieces = [.. staying.SelectMany(static island => island).Order()];
        from.Body?.Take(from, density);
        Open(from);

        var came = new List<Node>(leaving.Count);
        for (var index = 0; index < leaving.Count; index++)
        {
            var debris = Detach(from, leaving[index], starts[index], turned);
            debris.Body = _world!.Create(debris, density);
            debris.Body.SetMotion(Limit(speeds[index], FastestDebris), spin);
            if (weight > 0 && push != Vector3.Zero)
            {
                var (own, at) = (0f, Vector3.Zero);
                foreach (var piece in leaving[index])
                {
                    var part = shares[piece] * from.VolumeOf(piece) * density;
                    own += part;
                    at += debris.ToWorld(data.Pieces[piece].Center) * part;
                }
                if (own > 0) debris.Body.Push(Limit(push * (own / weight), FastestDebris * debris.Body.Mass), at / own);
            }
            came.Add(debris.Node);
        }
        // What follows may find this change, which was the scene's own.
        var broken = new BreakEvent(owner, point, impulse, [.. leaving.SelectMany(static island => island).Order()], came, by, from.IsDebris ? from.Node : null);
        // A script can break it without a hit, which sounds in full.
        var loudness = impulse == Vector3.Zero ? 1 : Math.Clamp(impulse.Length() / from.Settings.Strength, 0.3f, 1);
        _app?.Surfaces.Break(from.Settings.Surface ?? owner.Node.Components?.Body?.Surface, point, -impulse, loudness, owner.Node, by);
        owner.Raise(broken);
        Notify?.Invoke(broken);
        Broken?.Invoke(broken);
        return broken.Pieces.Count;
    }

    private static Vector3 Limit(Vector3 vector, float length) => vector.Length() > length ? Vector3.Normalize(vector) * length : vector;

    private static List<List<int>> Staying(Fragment from, List<List<int>> islands)
    {
        if (!from.IsDebris && from.Body is not { IsFree: true })
            return [.. islands.Where(island => island.Exists(piece => Breakable.IsAnchored(from.Data, from.Settings, piece)))];
        var largest = islands.MaxBy(island => island.Sum(from.VolumeOf))!;
        // A body that moves goes on as its largest part. When none is worth the name, nothing is left of the object.
        return from.IsDebris || largest.Sum(from.VolumeOf) > 0.5f * from.Data.Pieces.Select((_, piece) => piece).Sum(from.VolumeOf) ? [largest] : [];
    }

    private Fragment Detach(Fragment from, List<int> pieces, Vector3 position, Quaternion rotation)
    {
        var node = Rent($"{from.Owner.Node.Name} debris");
        node.LayerMask = from.Owner.Node.LayerMask;
        (node.Transform.Position, node.Transform.Rotation, node.Transform.Scale) = (position, rotation, from.Scale);
        var debris = new Fragment(from.Owner, from.Graph, pieces, node, Fragment.MiddleOf(from.Data, pieces), from.Scale) { Settings = from.Settings };
        foreach (var piece in pieces)
        {
            if (!from.Views.Remove(piece, out var view)) continue;
            node.Add(view);
            view.Transform.Position = -debris.Center;
            debris.Views.Add(piece, view);
        }
        scene.Root.Add(node);
        _debris.Add(debris);
        Open(debris);
        return debris;
    }

    /// <summary>Puts the pieces of a save where they were.</summary>
    public void Restore(Breakable breakable, int[] attached, IEnumerable<JsonObject> debris)
    {
        if (breakable.Whole() is not { } whole) return;
        foreach (var piece in whole.Pieces) Show(whole, piece, whole.Node);
        (breakable.Rest, breakable.ShowsPieces) = (whole, true);
        var density = whole.Body is { IsFree: true } body ? body.Mass / MathF.Max(1e-9f, whole.Pieces.Sum(whole.VolumeOf)) : whole.Settings.Density;
        var left = whole.Pieces.Except(attached).ToHashSet();
        foreach (var saved in debris)
        {
            var pieces = Breakable.Read(saved["pieces"], whole.Data.Pieces.Count).Where(left.Remove).ToList();
            if (pieces.Count == 0) continue;
            var part = Detach(whole, pieces, Vector(saved["position"]), (Quaternion)ScriptValue.Read(ScriptFieldKind.Rotation, saved["rotation"]));
            part.Age = (float?)saved["age"] ?? 0;
            part.Body = _world!.Create(part, density);
            part.Body.SetMotion(Vector(saved["linearVelocity"]), Vector(saved["angularVelocity"]));
        }
        foreach (var piece in left) Return(whole, piece);
        whole.Pieces = [.. attached.Order()];
        whole.Body?.Take(whole, density);
        Open(whole);

        static Vector3 Vector(JsonNode? json) => (Vector3)ScriptValue.Read(ScriptFieldKind.Vector3, json);
    }

    /// <summary>
    /// Goes back to the pieces an object had left at an earlier moment. The debris that has any of them goes; the other
    /// debris stays.
    /// </summary>
    public void Rejoin(Breakable breakable, int[] attached)
    {
        foreach (var debris in DebrisOf(breakable).ToArray())
            if (debris.Pieces.Exists(attached.Contains)) Remove(debris);
        if (breakable.Rest is { } rest) MakeWhole(rest);
        _wholes.Remove(breakable);
        breakable.Graph = null;
        if (attached.Length < breakable.PieceCount) Restore(breakable, attached, []);
    }

    /// <summary>Removes the debris at a node; false when there is none.</summary>
    public bool RemoveDebris(Node node)
    {
        if (_debris.Find(debris => debris.Node == node) is not { } gone) return false;
        Remove(gone);
        return true;
    }

    public void ClearDebris()
    {
        foreach (var debris in _debris.ToArray()) Remove(debris);
    }

    private void Remove(Fragment debris)
    {
        if (!_debris.Remove(debris)) return;
        _world?.Remove(debris);
        debris.Body = null;
        foreach (var piece in debris.Views.Keys.ToArray()) Return(debris, piece);
        debris.Node.Parent?.Remove(debris.Node);
        Return(debris.Node);
    }

    // ---- What draws them ---------------------------------------------------------------------------------------

    private void Show(Fragment fragment, int piece, Node parent)
    {
        if (fragment.Views.ContainsKey(piece)) return;
        var view = Rent($"Piece {piece}");
        var inside = view.Children.Count > 0 ? view.Children[0] : view.Add(new Node("Inside") { Transient = true });
        Dress(view, inside, fragment.Owner.Node, fragment.Data.Pieces[piece], fragment.Settings.InteriorMaterial, ResolveMaterial);
        parent.Add(view);
        fragment.Views.Add(piece, view);
    }

    /// <summary>Gives a node and its child what draws a piece: the outside like the node it came from, the inside with its own material.</summary>
    internal static void Dress(Node view, Node inside, Node source, FracturePiece piece, string? interior, Func<string, Material?>? material)
    {
        (view.LayerMask, inside.LayerMask) = (source.LayerMask, source.LayerMask);
        var settings = source.Components?.MeshRenderer ?? new();
#if VULTURED_BROWSER
        // Without a material the player draws an imported mesh with the one of its file.
        if (string.IsNullOrEmpty(settings.Material) && settings.Mesh is { } key && key.StartsWith("glb:", StringComparison.Ordinal)) settings = settings with { Material = key };
#endif
        settings = settings with { Mesh = null };
        Draw(view, piece.OutsideMesh, settings, own: true);
        var plain = string.IsNullOrEmpty(interior);
        Draw(inside, piece.InsideMesh, plain ? settings : settings with { Material = interior, Overrides = null }, plain);

        void Draw(Node node, Mesh? mesh, MeshRendererSettings drawn, bool own)
        {
            node.MotionCut = true;
            node.Components = mesh is null ? null : new() { MeshRenderer = drawn, Surface = own ? source.Components?.Surface : null };
            if (node.MeshRenderer is not { } renderer) return;
            // The browser finds the material of a key by itself.
            if (own && source.MeshRenderer is { } like) renderer.CopyFrom(like);
#if !VULTURED_BROWSER
            else renderer.Material = material?.Invoke(drawn.Material!) ?? source.MeshRenderer?.Material;
#endif
            renderer.Mesh = mesh;
        }
    }

    /// <summary>Draws the faces inside only where a neighbour is gone: glass would show the others, and nothing else needs them.</summary>
    private static void Open(Fragment fragment)
    {
        var pieces = fragment.Pieces.ToHashSet();
        foreach (var (piece, view) in fragment.Views) view.Children[0].Visible = fragment.Graph.IsOpen(piece, pieces);
    }

    private void Return(Fragment fragment, int piece)
    {
        if (!fragment.Views.Remove(piece, out var view)) return;
        view.Parent?.Remove(view);
        Return(view);
    }

    private Node Rent(string name)
    {
        if (!_spare.TryPop(out var node)) return new Node(name) { Transient = true };
        node.Name = name;
        node.Id = Guid.NewGuid();
        return node;
    }

    private void Return(Node node)
    {
        node.Components = null;
        foreach (var child in node.Children) child.Components = null;
        (node.Transform.Position, node.Transform.Rotation, node.Transform.Scale) = (Vector3.Zero, Quaternion.Identity, Vector3.One);
        node.MotionCut = true;
        // Nodes for debris have no child to draw the inside, and get one when they draw a piece next.
        if (_spare.Count < 1024) _spare.Push(node);
    }
}
