using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>One of the targets that a mesh blends in a frame.</summary>
internal readonly record struct ActiveMorph(int Target, float Weight);

/// <summary>The morph targets of one mesh: their names, the weights the file gives them and what each one moves.</summary>
internal sealed class MorphGeometry
{
    private readonly IReadOnlyList<ImportedMorphTarget> _targets;
    private readonly (int First, int Count)[] _ranges;
    private readonly int[] _offsets;

    private MorphGeometry(int vertexCount, IReadOnlyList<ImportedMorphTarget> targets, IReadOnlyList<float>? defaults)
    {
        _targets = targets;
        Names = UniqueNames(targets);
        Defaults = [.. Enumerable.Range(0, targets.Count).Select(index => index < defaults?.Count ? defaults[index] : 0)];
        Reaches = new float[targets.Count];
        _ranges = new (int, int)[targets.Count];
        _offsets = new int[targets.Count];
        Stride = 3 + (targets.Any(target => target.Normals.Length > 0) ? 3 : 0) + (targets.Any(target => target.Tangents.Length > 0) ? 3 : 0);
        HasNormals = targets.Any(target => target.Normals.Length > 0);
        HasTangents = targets.Any(target => target.Tangents.Length > 0);
        var together = new float[vertexCount];
        for (var target = 0; target < targets.Count; target++)
        {
            var (positions, normals, tangents) = targets[target];
            var (first, last) = (vertexCount, -1);
            for (var vertex = 0; vertex < vertexCount; vertex++)
            {
                var length = positions.Length > 0 ? positions[vertex].Length() : 0;
                if (length == 0 && (normals.Length == 0 || normals[vertex] == default) && (tangents.Length == 0 || tangents[vertex] == default)) continue;
                (first, last) = (Math.Min(first, vertex), vertex);
                Reaches[target] = MathF.Max(Reaches[target], length);
                together[vertex] += length;
            }
            _ranges[target] = last < 0 ? default : (first, last - first + 1);
            _offsets[target] = WordCount;
            WordCount += _ranges[target].Count * Stride;
        }
        TotalReach = together.DefaultIfEmpty().Max();
    }

    /// <summary>The targets of a mesh, or null when it has none.</summary>
    /// <exception cref="ArgumentException">A target does not have one offset per vertex.</exception>
    public static MorphGeometry? Create(int vertexCount, IReadOnlyList<ImportedMorphTarget> targets, IReadOnlyList<float>? defaults = null)
    {
        if (targets.Count == 0 || vertexCount == 0) return null;
        Validate(vertexCount, targets);
        return new(vertexCount, targets, defaults);
    }

    public static void Validate(int vertexCount, IReadOnlyList<ImportedMorphTarget> targets)
    {
        foreach (var target in targets)
            if (!Fits(target.Positions) || !Fits(target.Normals) || !Fits(target.Tangents))
                throw new ArgumentException($"The morph target '{target.Name}' needs one offset for each of the {vertexCount} vertices.", nameof(targets));

        bool Fits(Vector3[] stream) => stream.Length == 0 || stream.Length == vertexCount;
    }

    public int Count => _targets.Count;
    public string[] Names { get; }
    public float[] Defaults { get; }

    /// <summary>How far each target moves the vertex that it moves most, in the mesh's units.</summary>
    public float[] Reaches { get; }

    /// <summary>How far a vertex moves at most with every target at 1.</summary>
    public float TotalReach { get; }

    // The offsets as the shader reads them: for each target the range of vertices it moves, a position offset each and then the
    // normal and the tangent where any target of the mesh has them.
    public int Stride { get; }
    public bool HasNormals { get; }
    public bool HasTangents { get; }
    public int WordCount { get; }
    public (int First, int Count) Range(int target) => _ranges[target];
    public int Offset(int target) => _offsets[target];

    public float[] PackOffsets()
    {
        var words = new float[Math.Max(1, WordCount)];
        for (var target = 0; target < Count; target++)
        {
            var (positions, normals, tangents) = _targets[target];
            var (first, count) = _ranges[target];
            var at = _offsets[target];
            for (var vertex = first; vertex < first + count; vertex++)
            {
                Write(positions, vertex);
                if (HasNormals) Write(normals, vertex);
                if (HasTangents) Write(tangents, vertex);
            }

            void Write(Vector3[] stream, int vertex)
            {
                if (stream.Length > 0) stream[vertex].CopyTo(words, at);
                at += 3;
            }
        }
        return words;
    }

    /// <summary>Moves the vertices as the shader does, for the browser and for rays.</summary>
    public void Deform(ReadOnlySpan<ActiveMorph> active, Span<Vertex> vertices)
    {
        foreach (var (target, weight) in active)
        {
            var (positions, normals, tangents) = _targets[target];
            var (first, count) = _ranges[target];
            for (var index = first; index < first + count; index++)
            {
                ref var vertex = ref vertices[index];
                vertex = vertex with
                {
                    Position = positions.Length > 0 ? vertex.Position + positions[index] * weight : vertex.Position,
                    Normal = normals.Length > 0 ? vertex.Normal + normals[index] * weight : vertex.Normal,
                    Tangent = tangents.Length > 0 ? vertex.Tangent + new Vector4(tangents[index] * weight, 0) : vertex.Tangent,
                };
            }
        }
        if (!HasNormals && !HasTangents) return;
        foreach (ref var vertex in vertices)
            vertex = vertex with
            {
                Normal = Unit(vertex.Normal, Vector3.UnitY),
                Tangent = new(Unit(vertex.Tangent.AsVector3(), Vector3.UnitX), vertex.Tangent.W),
            };

        static Vector3 Unit(Vector3 value, Vector3 fallback) => value.LengthSquared() > 1e-20f ? Vector3.Normalize(value) : fallback;
    }

    /// <summary>A name for every target: those without one are numbered, and one that repeats gets a number.</summary>
    private static string[] UniqueNames(IReadOnlyList<ImportedMorphTarget> targets)
    {
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var names = new string[targets.Count];
        for (var index = 0; index < names.Length; index++)
        {
            var name = string.IsNullOrWhiteSpace(targets[index].Name) ? $"Target {index}" : targets[index].Name;
            var unique = name;
            for (var copy = 2; !taken.Add(unique); copy++) unique = $"{name} {copy}";
            names[index] = unique;
        }
        return names;
    }
}

/// <summary>The weights that one Mesh Renderer draws the targets of its mesh with.</summary>
internal sealed class MorphState(MorphGeometry geometry)
{
    private readonly float[] _weights = new float[geometry.Count];
    private readonly float[] _next = new float[geometry.Count];
    private readonly float[] _clip = new float[geometry.Count];
    private readonly List<ActiveMorph> _active = [], _before = [];
    private readonly List<MorphTargets> _controls = [];
    private float _under = 1;

    public MorphGeometry Geometry => geometry;
    public ReadOnlySpan<float> Weights => _weights;

    /// <summary>The targets that count, <see cref="MorphTargets.MaxActive"/> at most: those that move the mesh farthest.</summary>
    public ReadOnlySpan<ActiveMorph> Active => CollectionsMarshal.AsSpan(_active);

    /// <summary>Changes with what is drawn: the <see cref="Active"/> targets and their weights.</summary>
    public long Version { get; private set; }

    /// <summary>How far the active targets move a vertex at most.</summary>
    public float Reach { get; private set; }

    /// <summary>What the clips say: the weights they add to <paramref name="under"/> times those without them.</summary>
    public void SetClip(ReadOnlySpan<float> values, float under)
    {
        _clip.AsSpan().Clear();
        values[..Math.Min(values.Length, _clip.Length)].CopyTo(_clip);
        _under = under;
    }

    /// <summary>Works out the weights of a renderer's node from the file, the components, the clips, the expressions and the scripts.</summary>
    public void Refresh(Node node)
    {
        Gather(node);
        for (var target = 0; target < _next.Length; target++) _next[target] = Evaluate(target, scripts: true);
        if (_next.AsSpan().SequenceEqual(_weights)) return;
        _next.CopyTo(_weights, 0);
        Select();
    }

    /// <summary>Takes the weights of the same targets on another copy of the mesh.</summary>
    /// <returns>This, for the copy to draw with.</returns>
    public MorphState Follow(MorphState other)
    {
        if (other._weights.AsSpan().SequenceEqual(_weights)) return this;
        other._weights.CopyTo(_weights, 0);
        Select();
        return this;
    }

    /// <summary>The weights of the file and the components, without what plays over them.</summary>
    public float[] Authored(Node node)
    {
        Gather(node);
        return [.. Enumerable.Range(0, _weights.Length).Select(Authored)];
    }

    /// <summary>The weight of a target that an expression shows over: that of the file, the components and the clips.</summary>
    public float Under(Node node, int target)
    {
        Gather(node);
        return Authored(target) * _under + _clip[target];
    }

    /// <summary>The weight a target would have without what scripts set.</summary>
    public float Below(Node node, int target)
    {
        Gather(node);
        return Evaluate(target, scripts: false);
    }

    private void Gather(Node node)
    {
        _controls.Clear();
        for (var above = node; above is not null; above = above.Parent)
            if (above.Runtime.UsedMorphTargets is { } control) _controls.Add(control);
    }

    // What is nearer to the mesh wins over what is above it.
    private float Evaluate(int target, bool scripts)
    {
        var name = geometry.Names[target];
        var weight = Authored(target) * _under + _clip[target];
        for (var index = _controls.Count - 1; index >= 0; index--) weight = _controls[index].Express(name, weight);
        if (scripts)
            for (var index = _controls.Count - 1; index >= 0; index--)
                if (_controls[index].TryGetSet(name, out var set)) weight = set;
        return float.IsFinite(weight) ? weight : 0;
    }

    private float Authored(int target)
    {
        var weight = geometry.Defaults[target];
        for (var index = _controls.Count - 1; index >= 0; index--)
            if (_controls[index].TryGetAuthored(geometry.Names[target], out var authored)) weight = authored;
        return weight;
    }

    private void Select()
    {
        _before.Clear();
        _before.AddRange(_active);
        _active.Clear();
        for (var target = 0; target < _weights.Length; target++)
            if (MathF.Abs(_weights[target]) > 1e-4f && geometry.Range(target).Count > 0) _active.Add(new(target, _weights[target]));
        if (_active.Count > MorphTargets.MaxActive)
        {
            _active.Sort((a, b) => Pull(b).CompareTo(Pull(a)) is not 0 and var order ? order : a.Target.CompareTo(b.Target));
            _active.RemoveRange(MorphTargets.MaxActive, _active.Count - MorphTargets.MaxActive);
        }
        if (CollectionsMarshal.AsSpan(_active).SequenceEqual(CollectionsMarshal.AsSpan(_before))) return;
        Version++;
        Reach = 0;
        foreach (var active in _active) Reach += Pull(active);

        float Pull(ActiveMorph active) => MathF.Abs(active.Weight) * geometry.Reaches[active.Target];
    }
}
