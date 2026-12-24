using System.Numerics;

namespace Vultured;

/// <summary>The bonds of one breakable object as they are now: which are cut, and how much the others have taken.</summary>
internal sealed class FractureGraph
{
    private readonly int[][] _bondsOf;

    public FractureGraph(FractureData data)
    {
        Data = data;
        Cut = new bool[data.Bonds.Count];
        Damage = new float[data.Bonds.Count];
        var bonds = data.Bonds.SelectMany(static (bond, index) => new[] { (bond.A, index), (bond.B, index) }).ToLookup(static pair => pair.Item1, static pair => pair.index);
        _bondsOf = [.. Enumerable.Range(0, data.Pieces.Count).Select(piece => bonds[piece].ToArray())];
    }

    public FractureData Data { get; }
    public bool[] Cut { get; }
    /// <summary>The share of its strength each bond has lost.</summary>
    public float[] Damage { get; }

    /// <summary>
    /// Loads the bonds between <paramref name="pieces"/>. Each piece takes its share of the impulse and passes it to its bonds.
    /// With chunks a chunk takes the largest share of its pieces, so that all that holds it tears together.
    /// </summary>
    /// <param name="share">For each of <paramref name="pieces"/>, 0 to 1.</param>
    /// <returns>Whether a bond was cut.</returns>
    public bool Load(IReadOnlyList<int> pieces, float[] share, float impulse, BreakableSettings settings)
    {
        if (!(impulse > 0) || impulse < settings.DamageThreshold * settings.Strength) return false;
        var grouped = Data.Chunks > 1;
        var own = new Dictionary<int, float>();
        var chunk = new Dictionary<int, float>();
        for (var index = 0; index < pieces.Count; index++)
        {
            own[pieces[index]] = share[index];
            var group = Data.Pieces[pieces[index]].Chunk;
            chunk[group] = MathF.Max(chunk.GetValueOrDefault(group), share[index]);
        }
        var cut = false;
        foreach (var piece in pieces)
            foreach (var index in _bondsOf[piece])
            {
                var bond = Data.Bonds[index];
                // Both ends are in the same body, so each bond comes up twice.
                if (bond.A != piece || Cut[index] || !own.TryGetValue(bond.B, out var other)) continue;
                var (first, second) = (Data.Pieces[bond.A].Chunk, Data.Pieces[bond.B].Chunk);
                var (load, strength) = !grouped || first == second ? (MathF.Max(own[piece], other), settings.Strength * (grouped ? settings.ChunkStrength : 1))
                    : (MathF.Max(chunk[first], chunk[second]), settings.Strength);
                Damage[index] += load * impulse / strength;
                if (Damage[index] < 1) continue;
                (Cut[index], Damage[index], cut) = (true, 1, true);
            }
        return cut;
    }

    /// <summary>Cuts every bond of the pieces, so that each comes off alone.</summary>
    public void Free(IEnumerable<int> pieces)
    {
        foreach (var piece in pieces)
            foreach (var index in _bondsOf[piece]) (Cut[index], Damage[index]) = (true, 1);
    }

    /// <summary>Whether a piece has lost a neighbour, so that a face inside shows.</summary>
    public bool IsOpen(int piece, HashSet<int> fragment)
    {
        foreach (var index in _bondsOf[piece])
            if (!fragment.Contains(Data.Bonds[index].A) || !fragment.Contains(Data.Bonds[index].B)) return true;
        return false;
    }

    /// <summary>The groups of <paramref name="pieces"/> that still hang together.</summary>
    public List<List<int>> Islands(IReadOnlyList<int> pieces)
    {
        var left = pieces.ToHashSet();
        var islands = new List<List<int>>();
        var open = new Stack<int>();
        foreach (var start in pieces)
        {
            if (!left.Remove(start)) continue;
            var island = new List<int>();
            open.Push(start);
            while (open.TryPop(out var piece))
            {
                island.Add(piece);
                foreach (var index in _bondsOf[piece])
                {
                    if (Cut[index]) continue;
                    var bond = Data.Bonds[index];
                    var other = bond.A == piece ? bond.B : bond.A;
                    if (left.Remove(other)) open.Push(other);
                }
            }
            islands.Add(island);
        }
        return islands;
    }
}
