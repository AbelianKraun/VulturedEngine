using System.Numerics;
using System.Text.Json.Nodes;

namespace Vultured;

/// <summary>Pieces came off a Breakable, or something that had come off broke again.</summary>
/// <param name="Point">Where it was hit, in the world.</param>
/// <param name="Impulse">Of the hit, in N·s.</param>
/// <param name="Pieces">The numbers of the pieces that came off.</param>
/// <param name="Debris">The new bodies they make up; each is a node of its own under the root of the scene.</param>
/// <param name="By">The node that hit it, or null for an explosion or a script.</param>
/// <param name="From">The debris that broke again, or null when it came off the object itself.</param>
public sealed record BreakEvent(Breakable Breakable, Vector3 Point, Vector3 Impulse, IReadOnlyList<int> Pieces, IReadOnlyList<Node> Debris, Node? By, Node? From)
{
    public Node Node => Breakable.Node;
}

/// <summary>
/// The runtime half of the Breakable component, from <c>App.GetBreakable(node)</c>: hits it, breaks it, puts it together
/// again and tells which pieces are left. Hits by bodies and explosions reach it by themselves on desktop.
/// </summary>
public sealed class Breakable
{
    private string? _key;
    private FractureData? _loaded;
    private FractureData? _assigned;
    private bool _missing;

    internal Breakable(Node node) => Node = node;

    public Node Node { get; }

    /// <summary>The component's settings on the node. Assigning replaces them, as editing the component does.</summary>
    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public BreakableSettings Settings
    {
        get => Node.Components?.Breakable ?? new();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            Node.Components = (Node.Components ?? new()) with { Breakable = value };
        }
    }

    internal SceneBreakables? Scene { get; set; }
    internal FractureGraph? Graph { get; set; }
    /// <summary>The pieces that are still at the node; null while it is whole.</summary>
    internal Fragment? Rest { get; set; }
    /// <summary>The pieces are drawn in place of the mesh. The editor sets it for its preview.</summary>
    internal bool ShowsPieces { get; set; }

    /// <summary>
    /// The pieces it breaks into: those of the settings' key, or the ones a script assigned. Null when there are none, and it
    /// does not break then. Assigning puts a broken object together again first.
    /// </summary>
    public FractureData? Fracture
    {
        get
        {
            if (_assigned is not null) return _assigned;
            var key = Settings.Fracture;
            if (key == _key && (_loaded is not null || _missing)) return _loaded;
            if (Scene is null) return null;
            if (Rest is not null) Repair();
            (_key, _loaded) = (key, null);
            _missing = true;
            if (key is { Length: > 0 })
                try { _loaded = Scene.Resolve(key); }
                catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or KeyNotFoundException or UnauthorizedAccessException)
                {
                    Log.Write(LogLevel.Warning, $"'{Node.Name}' does not break: {error.Message}", new(LogTopic.Game, Node));
                }
            return _loaded;
        }
        set
        {
            Repair();
            _assigned = value;
        }
    }

    /// <summary>Its fracture was missing and has turned up.</summary>
    /// <returns>Whether it looks for it again.</returns>
    internal bool LookAgain() => _missing && _loaded is null && !(_missing = false);

    /// <summary>Whether pieces have come off.</summary>
    public bool IsBroken => Rest is not null;
    public int PieceCount => Fracture?.Pieces.Count ?? 0;
    /// <summary>The numbers of the pieces that are still at the node.</summary>
    public IReadOnlyList<int> Attached => Rest?.Pieces ?? (IReadOnlyList<int>)[.. Enumerable.Range(0, PieceCount)];

    /// <summary>How much the weakest bond that still holds has taken, from 0 to 1.</summary>
    public float Damage
    {
        get
        {
            if (Graph is null) return 0;
            var most = 0f;
            for (var index = 0; index < Graph.Damage.Length; index++)
                if (!Graph.Cut[index]) most = MathF.Max(most, Graph.Damage[index]);
            return most;
        }
    }

    /// <summary>Raised after pieces came off, from the object or again from its debris. Scripts on the node also get <see cref="Behaviour.OnBreak"/>.</summary>
    public event Action<BreakEvent>? Broken;

    internal void Raise(BreakEvent broken) => Broken?.Invoke(broken);

    /// <summary>Whether an anchor holds a piece, through its side or its number.</summary>
    public bool IsAnchored(int piece) => Fracture is { } data && piece >= 0 && piece < data.Pieces.Count && IsAnchored(data, Settings, piece);

    /// <summary>Adds or removes a piece from <see cref="BreakableSettings.Anchors"/>. One on an anchored side stays anchored.</summary>
    public void SetAnchored(int piece, bool anchored)
    {
        if (piece < 0 || piece >= PieceCount) throw new ArgumentOutOfRangeException(nameof(piece));
        var anchors = Settings.Anchors.Where(other => other != piece);
        Settings = Settings with { Anchors = [.. (anchored ? anchors.Append(piece) : anchors).Order()] };
    }

    internal static bool IsAnchored(FractureData data, BreakableSettings settings, int piece)
    {
        if (settings.Anchors.Contains(piece)) return true;
        var (sides, own) = (settings.AnchorSides, data.Pieces[piece]);
        if (sides == AnchorSides.None) return false;
        var slack = 0.005f * (data.Max - data.Min).Length();
        return (sides & AnchorSides.Bottom) != 0 && own.Min.Y <= data.Min.Y + slack || (sides & AnchorSides.Top) != 0 && own.Max.Y >= data.Max.Y - slack
            || (sides & AnchorSides.Left) != 0 && own.Min.X <= data.Min.X + slack || (sides & AnchorSides.Right) != 0 && own.Max.X >= data.Max.X - slack
            || (sides & AnchorSides.Back) != 0 && own.Min.Z <= data.Min.Z + slack || (sides & AnchorSides.Front) != 0 && own.Max.Z >= data.Max.Z - slack;
    }

    /// <summary>
    /// Hits it as a body would: bonds near <paramref name="point"/> take the impulse, and what they had taken before counts.
    /// The pieces that come off fly on with what is left of it.
    /// </summary>
    /// <param name="point">In the world.</param>
    /// <param name="impulse">In N·s, along the hit.</param>
    /// <param name="radius">Metres over which it fades; null takes <see cref="BreakableSettings.Radius"/>.</param>
    /// <param name="by">The node that hits, for <see cref="BreakEvent.By"/>.</param>
    /// <returns>How many pieces came off.</returns>
    public int Hit(Vector3 point, Vector3 impulse, float? radius = null, Node? by = null)
    {
        Check(point, impulse, radius);
        return Whole() is { } rest ? Scene!.Strike(rest, point, impulse, radius ?? Settings.Radius, by, throws: true).Released : 0;
    }

    /// <summary>Cuts every piece within <paramref name="radius"/> metres of a point free, however strong it is.</summary>
    /// <param name="impulse">Pushes the pieces that come off, in N·s together.</param>
    /// <returns>How many pieces came off.</returns>
    public int Break(Vector3 point, float radius, Vector3 impulse = default)
    {
        Check(point, impulse, radius);
        return Whole() is { } rest ? Scene!.Cut(rest, point, radius, impulse) : 0;
    }

    /// <summary>Cuts all pieces apart. Those an anchor holds stay where they are.</summary>
    /// <param name="impulse">Pushes the pieces that come off, in N·s together.</param>
    /// <returns>How many pieces came off.</returns>
    public int Shatter(Vector3 impulse = default)
    {
        Check(default, impulse, null);
        return Whole() is { } rest ? Scene!.Cut(rest, rest.ToWorld((rest.Data.Min + rest.Data.Max) / 2), float.PositiveInfinity, impulse) : 0;
    }

    /// <summary>Makes it whole again: its debris goes, and the bonds forget what they took.</summary>
    public void Repair()
    {
        Scene?.Repair(this);
        Graph = null;
    }

    private static void Check(Vector3 point, Vector3 impulse, float? radius)
    {
        if (!float.IsFinite(point.LengthSquared()) || !float.IsFinite(impulse.LengthSquared()) || radius is { } size && !(size > 0))
            throw new ArgumentException("A hit needs a finite point and impulse and a positive radius.");
    }

    /// <summary>What is at the node, for a hit; null when nothing can break.</summary>
    internal Fragment? Whole()
    {
        if (Rest is { } rest)
        {
            rest.Settings = Settings;
            return rest;
        }
        if (Scene is not { } scene || Fracture is not { } data || Node.Components?.Breakable is not { Problem: null }) return null;
        Graph ??= new(data);
        return scene.WholeOf(this, Graph);
    }

    // ---- Saves -------------------------------------------------------------------------------------------------

    /// <summary>What a save game keeps, or null while it is whole and undamaged.</summary>
    internal JsonObject? WriteState()
    {
        if (Graph is not { } graph) return null;
        var state = new JsonObject
        {
            ["pieces"] = graph.Data.Pieces.Count,
            ["cut"] = Numbers(Enumerable.Range(0, graph.Cut.Length).Where(index => graph.Cut[index])),
        };
        var damaged = Enumerable.Range(0, graph.Cut.Length).Where(index => !graph.Cut[index] && graph.Damage[index] > 0).ToArray();
        if (damaged.Length > 0)
        {
            state["damaged"] = Numbers(damaged);
            state["damage"] = new JsonArray([.. damaged.Select(index => (JsonNode)graph.Damage[index])]);
        }
        if (Rest is null) return state;
        state["attached"] = Numbers(Rest.Pieces);
        state["debris"] = new JsonArray([.. Scene!.DebrisOf(this).Select(static part => (JsonNode)part.WriteState())]);
        return state;
    }

    /// <summary>Takes back what <see cref="WriteState"/> wrote; null makes it whole.</summary>
    internal void ReadState(JsonObject? state)
    {
        Repair();
        if (state is null || Scene is null || Fracture is not { } data) return;
        if ((int?)state["pieces"] != data.Pieces.Count)
        {
            Log.Write(LogLevel.Warning, $"'{Node.Name}' is whole after the load: it was fractured again since the save.", new(LogTopic.Game, Node));
            return;
        }
        var graph = new FractureGraph(data);
        foreach (var bond in Read(state["cut"], graph.Cut.Length)) (graph.Cut[bond], graph.Damage[bond]) = (true, 1);
        var damage = state["damage"] as JsonArray;
        foreach (var (bond, at) in Read(state["damaged"], graph.Cut.Length).Select(static (bond, at) => (bond, at)))
            graph.Damage[bond] = Math.Clamp((float?)damage?[at] ?? 0, 0, 1);
        Graph = graph;
        if (state["attached"] is { } attached) Scene.Restore(this, Read(attached, data.Pieces.Count), (state["debris"] as JsonArray ?? []).OfType<JsonObject>());
    }

    internal static JsonArray Numbers(IEnumerable<int> numbers) => new([.. numbers.Select(static number => (JsonNode)number)]);

    internal static int[] Read(JsonNode? json, int count) => json is not JsonArray numbers ? []
        : [.. numbers.Select(static number => (int?)number ?? -1).Where(number => number >= 0 && number < count).Distinct()];
}
