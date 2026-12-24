namespace Vultured;

/// <summary>
/// The morph targets of the meshes on a node and below it, by name: facial expressions, blinks, lip shapes, body shapes.
/// Get it with <see cref="AppServices.GetMorphTargets"/>. The weight of a target comes, each over the one before, from the
/// model file, from the <see cref="Settings"/>, from the clips and layers of the Animator, from the expression that plays and
/// from <see cref="Set(string, float)"/>.
/// </summary>
public sealed class MorphTargets
{
    /// <summary>
    /// The most targets that one mesh blends in a frame. Where more have a weight, the ones that move the mesh farthest are
    /// drawn and the others are left out until they count among them.
    /// </summary>
    public const int MaxActive = 32;

    /// <summary>An expression that shows, and how much of it: <see cref="Share"/> goes from <see cref="From"/> to <see cref="To"/>.</summary>
    private sealed class Shown(MorphExpression expression)
    {
        public readonly MorphExpression Expression = expression;
        public readonly Dictionary<string, float> Weights = ByName(expression.Weights);
        public float Share, From, To;
    }

    private readonly Node _node;
    private readonly Dictionary<string, float> _set = new(StringComparer.Ordinal);
    private readonly List<Shown> _shown = [];
    private readonly List<(Node Node, MorphGeometry? Geometry)> _meshes = [];
    private MorphTargetsSettings? _authoredFrom;
    private Dictionary<string, float> _authored = [];
    private string[] _names = [];
    private long _namesAt = -1;
    private float _blend, _blended;

    internal MorphTargets(Node node) => _node = node;

    /// <summary>The blends that go on, which the scene that runs moves along.</summary>
    internal List<MorphTargets>? Running { get; set; }

    /// <summary>The weights that a timeline gives in place of those of the settings.</summary>
    internal Dictionary<string, float>? Keyed { get; set; }

    /// <summary>The component's settings, saved with the scene. Assigning them adds the component where there is none.</summary>
    public MorphTargetsSettings Settings
    {
        get => _node.Components?.MorphTargets ?? new();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            _node.Components = (_node.Components ?? new()) with { MorphTargets = value };
        }
    }

    /// <summary>The names of the targets, in the order of the file; those of the first mesh come first.</summary>
    public IReadOnlyList<string> Names
    {
        get
        {
            Find();
            return _names;
        }
    }

    public int Count => Names.Count;

    /// <summary>The place of a target in <see cref="Names"/>, or -1.</summary>
    public int IndexOf(string target)
    {
        Find();
        return Array.IndexOf(_names, target);
    }

    /// <summary>The weight that a target draws with. Assigning is <see cref="Set(string, float)"/>.</summary>
    public float this[string target] { get => Get(target); set => Set(target, value); }

    /// <inheritdoc cref="this[string]"/>
    public float this[int target] { get => Get(target); set => Set(target, value); }

    /// <summary>The weight that a target draws with now, from whatever gives it.</summary>
    /// <exception cref="ArgumentException">No mesh has the target.</exception>
    public float Get(string target)
    {
        return Of(target, static (state, node, index) =>
        {
            state.Refresh(node);
            return state.Weights[index];
        });
    }

    /// <inheritdoc cref="Get(string)"/>
    public float Get(int target) => Get(NameOf(target));

    /// <summary>
    /// Gives a target a weight, over clips and expressions, until <see cref="Clear(string)"/>. 0 is none of it and 1 all; less
    /// and more go on in the same line.
    /// </summary>
    /// <exception cref="ArgumentException">No mesh has the target.</exception>
    public void Set(string target, float weight)
    {
        if (!float.IsFinite(weight)) throw new ArgumentOutOfRangeException(nameof(weight));
        Require(target);
        _set[target] = weight;
    }

    /// <inheritdoc cref="Set(string, float)"/>
    public void Set(int target, float weight) => Set(NameOf(target), weight);

    /// <summary>Whether <see cref="Set(string, float)"/> holds a target.</summary>
    public bool IsSet(string target) => _set.ContainsKey(target);

    /// <summary>Gives a target back to clips, expressions and settings.</summary>
    public void Clear(string target) => _set.Remove(target);

    /// <summary>Gives every target back to clips, expressions and settings.</summary>
    public void Clear() => _set.Clear();

    /// <summary>The expressions of the <see cref="Settings"/>.</summary>
    public IReadOnlyList<MorphExpression> Expressions => Settings.Expressions ?? [];

    /// <summary>The name of the expression that plays, or null.</summary>
    public string? Expression => _shown.Find(shown => shown.To > 0)?.Expression.Name;

    /// <summary>Whether an expression is still on its way in or out.</summary>
    public bool Blending => _blended < _blend;

    /// <summary>
    /// Shows an expression, and lets go of the one before over the same time. It stays until another plays or
    /// <see cref="Stop"/>.
    /// </summary>
    /// <param name="blend">Seconds to blend; null takes the time of the expression.</param>
    /// <param name="weight">How much of the expression, 0 to 1.</param>
    /// <exception cref="ArgumentException">The settings have no such expression.</exception>
    public void Play(string expression, float? blend = null, float weight = 1) =>
        Play(Expressions.FirstOrDefault(known => known.Name == expression)
            ?? throw new ArgumentException($"'{_node.Name}' has no expression '{expression}'.", nameof(expression)), blend, weight);

    /// <summary>Shows an expression that the script made, which need not be in the settings.</summary>
    /// <inheritdoc cref="Play(string, float?, float)"/>
    public void Play(MorphExpression expression, float? blend = null, float weight = 1)
    {
        ArgumentNullException.ThrowIfNull(expression);
        if (!(weight is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(weight));
        var shown = _shown.Find(known => ReferenceEquals(known.Expression, expression));
        if (shown is null) _shown.Add(shown = new(expression));
        Blend(shown, weight, blend ?? expression.Blend);
    }

    /// <summary>Lets go of the expression that plays, over <paramref name="blend"/> seconds.</summary>
    public void Stop(float blend = 0.2f) => Blend(null, 0, blend);

    /// <summary>
    /// Keeps the weights as they are now as an expression of the <see cref="Settings"/>, in place of one with the same name. It
    /// holds a target at 0 where the settings, the file or a clip give it a weight.
    /// </summary>
    /// <param name="blend">Seconds the expression takes to come and go.</param>
    public MorphExpression SaveExpression(string name, float blend = 0.2f)
    {
        var expression = new MorphExpression
        {
            Name = name, Blend = blend,
            Weights = [.. Names.Select(target => new MorphWeight(target, Get(target))).Where(item => item.Weight != 0 || Of(item.Target, static (state, node, index) => state.Under(node, index)) != 0)],
        };
        var known = Settings.Expressions ?? [];
        var index = Array.FindIndex(known, other => other.Name == name);
        Settings = Settings with { Expressions = index < 0 ? [.. known, expression] : [.. known[..index], expression, .. known[(index + 1)..]] };
        return expression;
    }

    /// <summary>Takes an expression out of the <see cref="Settings"/>. Returns whether it was there.</summary>
    public bool RemoveExpression(string name)
    {
        var left = Expressions.Where(expression => expression.Name != name).ToArray();
        if (left.Length == Expressions.Count) return false;
        Settings = Settings with { Expressions = left };
        return true;
    }

    /// <summary>Whether any mesh on the node or below it has targets.</summary>
    internal bool Any
    {
        get
        {
            Find();
            return _names.Length > 0;
        }
    }

    /// <summary>The weight that a target would have without <see cref="Set(string, float)"/>.</summary>
    internal float Below(string target) => Of(target, static (state, node, index) => state.Below(node, index));

    /// <summary>Reads a weight of a target on the first mesh that has it.</summary>
    private float Of(string target, Func<MorphState, Node, int, float> read)
    {
        Require(target);
        foreach (var (node, geometry) in _meshes)
            if (geometry is not null && Array.IndexOf(geometry.Names, target) is >= 0 and var index && node.MeshRenderer?.MorphState is { } state)
                return read(state, node, index);
        return 0;
    }

    /// <summary>Moves the blend of the expressions on. Returns whether it goes on.</summary>
    internal bool Advance(float seconds)
    {
        if (!Blending) return false;
        _blended = MathF.Min(_blend, _blended + MathF.Max(0, seconds));
        Share(_blended / _blend);
        return Blending;
    }

    internal bool TryGetAuthored(string target, out float weight)
    {
        if (Keyed?.TryGetValue(target, out weight) == true) return true;
        var settings = _node.Components?.MorphTargets;
        if (!ReferenceEquals(settings, _authoredFrom)) (_authoredFrom, _authored) = (settings, ByName(settings?.Weights));
        return _authored.TryGetValue(target, out weight);
    }

    internal bool TryGetSet(string target, out float weight) => _set.TryGetValue(target, out weight);

    /// <summary>The weight of a target with the expressions over <paramref name="under"/>.</summary>
    internal float Express(string target, float under)
    {
        var (share, weight) = (0f, 0f);
        foreach (var shown in _shown)
            if (shown.Weights.TryGetValue(target, out var own))
            {
                share += shown.Share;
                weight += own * shown.Share;
            }
        return under * (1 - share) + weight;
    }

    private void Blend(Shown? next, float weight, float seconds)
    {
        if (!(seconds >= 0 && float.IsFinite(seconds))) throw new ArgumentOutOfRangeException(nameof(seconds));
        foreach (var shown in _shown) (shown.From, shown.To) = (shown.Share, ReferenceEquals(shown, next) ? weight : 0);
        (_blend, _blended) = (seconds, 0);
        if (seconds == 0) Share(1);
        else if (Running?.Contains(this) == false) Running.Add(this);
    }

    private void Share(float progress)
    {
        var eased = progress * progress * (3 - 2 * progress);
        foreach (var shown in _shown) shown.Share = shown.From + (shown.To - shown.From) * eased;
        if (progress >= 1) _shown.RemoveAll(static shown => shown.To <= 0);
    }

    private string NameOf(int target)
    {
        Find();
        return (uint)target < (uint)_names.Length ? _names[target] : throw new ArgumentOutOfRangeException(nameof(target));
    }

    private void Require(string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (IndexOf(target) < 0) throw new ArgumentException($"No mesh of '{_node.Name}' has a morph target '{target}'.", nameof(target));
    }

    /// <summary>Lists the meshes and names again when the nodes or a mesh changed.</summary>
    private void Find()
    {
        if (_namesAt == _node.BranchEdits && _meshes.TrueForAll(static mesh => ReferenceEquals(mesh.Node.MeshRenderer?.Mesh?.Morphs, mesh.Geometry))) return;
        _namesAt = _node.BranchEdits;
        _meshes.Clear();
        Collect(_node);
        _names = [.. _meshes.SelectMany(static mesh => mesh.Geometry?.Names ?? []).Distinct(StringComparer.Ordinal)];

        void Collect(Node node)
        {
            if (node.MeshRenderer is { } renderer) _meshes.Add((node, renderer.Mesh?.Morphs));
            var children = node.Children;
            for (var index = 0; index < children.Count; index++) Collect(children[index]);
        }
    }

    private static Dictionary<string, float> ByName(MorphWeight[]? weights)
    {
        var named = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var (target, weight) in weights ?? []) named[target] = weight;
        return named;
    }
}
