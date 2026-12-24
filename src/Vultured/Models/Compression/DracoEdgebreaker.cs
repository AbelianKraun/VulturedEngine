namespace Vultured;

/// <summary>
/// Rebuilds the triangles of a mesh from Draco's Edgebreaker symbols, each of which says how a triangle joins those before it.
/// </summary>
internal sealed class DracoEdgebreaker
{
    private enum Symbol { Center = 0, Split = 1, Left = 3, Right = 5, End = 7 }
    private static ReadOnlySpan<byte> ByIndex => [(byte)Symbol.Center, (byte)Symbol.Split, (byte)Symbol.Left, (byte)Symbol.Right, (byte)Symbol.End];

    private const int MinimumValence = 2, MaximumValence = 7;

    private readonly int _faceCount;
    private readonly List<int> _vertices = [];
    private readonly int[] _opposites;
    private readonly List<int> _leftMost = [];
    private readonly List<bool> _hole = [];

    // The valence of the vertices around the active corner chooses the stream that the next symbol comes from.
    private readonly bool _byValence;
    private readonly Symbol[]? _symbols;
    private readonly int[][] _contexts = [];
    private readonly int[] _contextLeft = [];
    private readonly List<int> _valences = [];
    private int _context = -1;
    private Symbol _last;

    public DracoCorners Corners { get; }
    /// <summary>The corners of the attributes that have seams, by the number their decoder gives.</summary>
    public DracoCorners[] Attributes { get; }

    public DracoEdgebreaker(DracoReader reader)
    {
        var kind = reader.Byte();
        if (kind is not (0 or 2)) throw new NotSupportedException("The file uses an old Draco traversal that is not read. Compress it again with a current encoder.");
        _byValence = kind == 2;
        reader.Count(); // Vertices, which the symbols give as well.
        _faceCount = reader.Count(int.MaxValue / 48);
        var attributeCount = reader.Byte();
        var symbolCount = reader.Count(_faceCount);
        reader.Count(symbolCount); // Split symbols, likewise.
        _opposites = new int[_faceCount * 3];
        Array.Fill(_opposites, -1);

        var splits = new Stack<(int Source, int Split, bool Right)>();
        var events = new (int Source, int Split)[reader.Count(symbolCount)];
        for (var (i, source) = (0, 0); i < events.Length; i++)
        {
            source += reader.Count(symbolCount);
            events[i] = (source, source - reader.Count(source));
        }
        if (events.Length > 0) reader.Bits(bits =>
        {
            foreach (var (source, split) in events) splits.Push((source, split, bits.Read(1) != 0));
        });

        if (!_byValence)
        {
            var bits = new BitReader(reader.Take(reader.Count()));
            _symbols = new Symbol[symbolCount];
            for (var i = 0; i < symbolCount; i++) _symbols[i] = bits.Read(1) == 0 ? Symbol.Center : (Symbol)(1 | bits.Read(2) << 1);
        }
        var startFaces = reader.BitBlock();
        var seams = new DracoBits[attributeCount];
        for (var i = 0; i < seams.Length; i++) seams[i] = reader.BitBlock();
        if (_byValence)
        {
            _contexts = new int[MaximumValence - MinimumValence + 1][];
            for (var i = 0; i < _contexts.Length; i++) _contexts[i] = reader.Count(_faceCount) is > 0 and var count ? reader.Symbols(count, 1) : [];
            _contextLeft = [.. _contexts.Select(context => context.Length)];
        }

        Connect(symbolCount, splits, startFaces, attributeCount == 0);
        Corners = new() { Vertices = [.. _vertices], Opposites = _opposites, LeftMost = _leftMost };
        Attributes = SplitAtSeams(seams);
    }

    private Symbol NextSymbol(int index)
    {
        if (!_byValence) return _symbols![index];
        if (_context < 0) return _last = Symbol.End;
        var left = --_contextLeft[_context];
        if (left < 0 || _contexts[_context][left] >= ByIndex.Length) throw DracoReader.Invalid();
        return _last = (Symbol)ByIndex[_contexts[_context][left]];
    }

    private void Reached(int corner)
    {
        if (!_byValence) return;
        var (own, next, previous) = _last switch
        {
            Symbol.Center or Symbol.Split => (0, 1, 1),
            Symbol.Right => (1, 1, 2),
            Symbol.Left => (1, 2, 1),
            _ => (2, 2, 2),
        };
        _valences[_vertices[corner]] += own;
        _valences[_vertices[DracoCorners.Next(corner)]] += next;
        _valences[_vertices[DracoCorners.Previous(corner)]] += previous;
        _context = Math.Clamp(_valences[_vertices[DracoCorners.Next(corner)]], MinimumValence, MaximumValence) - MinimumValence;
    }

    private int AddVertex(int corner)
    {
        _leftMost.Add(corner);
        _hole.Add(true);
        _valences.Add(0);
        return _leftMost.Count - 1;
    }

    private void Join(int a, int b)
    {
        if (a == b || a < 0 || b < 0 || _opposites[a] >= 0 || _opposites[b] >= 0) throw DracoReader.Invalid();
        (_opposites[a], _opposites[b]) = (b, a);
    }

    private int Vertex(int corner) => corner >= 0 ? _vertices[corner] : throw DracoReader.Invalid();
    private static int Next(int corner) => DracoCorners.Next(corner);
    private static int Previous(int corner) => DracoCorners.Previous(corner);

    private int AddFace(int first, int second, int third)
    {
        if (_vertices.Count == _opposites.Length) throw DracoReader.Invalid();
        _vertices.AddRange([first, second, third]);
        return _vertices.Count - 3;
    }

    private void Connect(int symbolCount, Stack<(int Source, int Split, bool Right)> splits, DracoBits startFaces, bool compact)
    {
        var active = new Stack<int>();
        var resumed = new Dictionary<int, int>();
        var unused = new List<int>();
        for (var index = 0; index < symbolCount; index++)
        {
            var symbol = NextSymbol(index);
            if (symbol != Symbol.End && active.Count == 0) throw DracoReader.Invalid();
            int corner;
            switch (symbol)
            {
                case Symbol.Center:
                {
                    var a = active.Pop();
                    var center = Vertex(Next(a));
                    var b = Next(_leftMost[center]);
                    corner = AddFace(center, Vertex(Next(b)), Vertex(Previous(a)));
                    Join(a, corner + 1);
                    Join(b, corner + 2);
                    _leftMost[_vertices[corner + 2]] = corner + 2;
                    _hole[center] = false;
                    break;
                }
                case Symbol.Left or Symbol.Right:
                {
                    var a = active.Pop();
                    var (next, previous) = (Vertex(Next(a)), Vertex(Previous(a)));
                    var right = symbol == Symbol.Right;
                    // The tip is new, and the other two corners are those of the edge it is on.
                    corner = _vertices.Count;
                    var tip = corner + (right ? 2 : 1);
                    var vertex = AddVertex(tip);
                    _ = right ? AddFace(previous, next, vertex) : AddFace(next, vertex, previous);
                    Join(tip, a);
                    _leftMost[previous] = corner + (right ? 0 : 2);
                    break;
                }
                case Symbol.Split:
                {
                    var b = active.Pop();
                    if (resumed.TryGetValue(index, out var other)) active.Push(other);
                    if (!active.TryPop(out var a)) throw DracoReader.Invalid();
                    var (merged, dropped) = (Vertex(Previous(a)), Vertex(Next(b)));
                    corner = AddFace(merged, Vertex(Next(a)), Vertex(Previous(b)));
                    Join(a, corner + 2);
                    Join(b, corner + 1);
                    _leftMost[_vertices[corner + 2]] = corner + 2;
                    _valences[merged] += _valences[dropped];
                    _leftMost[merged] = _leftMost[dropped];
                    var first = Next(b);
                    var turn = first;
                    do
                    {
                        _vertices[turn] = merged;
                        turn = Next(_opposites[Next(turn)] is >= 0 and var across ? across : -1);
                    }
                    while (turn >= 0 && turn != first);
                    if (turn >= 0 || merged == dropped) throw DracoReader.Invalid();
                    _leftMost[dropped] = -1;
                    unused.Add(dropped);
                    break;
                }
                case Symbol.End:
                    corner = _vertices.Count;
                    AddFace(AddVertex(corner), AddVertex(corner + 1), AddVertex(corner + 2));
                    break;
                default: throw DracoReader.Invalid();
            }
            active.Push(corner);
            Reached(corner);
            if (symbol is Symbol.Center or Symbol.Split) continue;
            // Symbols were written from the last to the first, so the splits they start are counted from the end.
            var written = symbolCount - index - 1;
            while (splits.TryPeek(out var split) && split.Source == written)
            {
                splits.Pop();
                resumed[symbolCount - split.Split - 1] = split.Right ? Next(corner) : Previous(corner);
            }
        }

        while (active.TryPop(out var a))
        {
            if (!startFaces.Read()) continue;
            var next = Vertex(Next(a));
            var b = Next(_leftMost[next]);
            var tip = Vertex(Next(b));
            var c = Next(_leftMost[tip]);
            var last = Vertex(Next(c));
            var corner = AddFace(tip, last, next);
            Join(corner, a);
            Join(corner + 1, b);
            Join(corner + 2, c);
            _hole[tip] = _hole[last] = _hole[next] = false;
        }
        if (_vertices.Count != _opposites.Length) throw DracoReader.Invalid();
        if (compact) FillGaps(unused);
    }

    /// <summary>Moves the last vertices to the places of those that splits left without a triangle.</summary>
    private void FillGaps(List<int> unused)
    {
        var count = _leftMost.Count;
        foreach (var gap in unused)
        {
            while (count > 0 && _leftMost[count - 1] < 0) count--;
            var moved = count - 1;
            if (moved < gap) continue;
            _leftMost[gap] = _leftMost[moved];
            _hole[gap] = _hole[moved];
            _leftMost[moved] = -1;
            for (var (corner, first) = (_leftMost[gap], _leftMost[gap]); corner >= 0;)
            {
                _vertices[corner] = gap;
                corner = _opposites[Previous(corner)] is >= 0 and var across ? Previous(across) : -1;
                if (corner == first) break;
            }
            count--;
        }
        _leftMost.RemoveRange(count, _leftMost.Count - count);
        _hole.RemoveRange(count, _hole.Count - count);
    }

    private DracoCorners[] SplitAtSeams(DracoBits[] decoders)
    {
        var seams = Array.ConvertAll(decoders, _ => new List<int>());
        for (var face = 0; face < _faceCount && decoders.Length > 0; face++)
            foreach (var corner in (int[])[face * 3, face * 3 + 1, face * 3 + 2])
            {
                var opposite = _opposites[corner];
                // An edge is told of once, at the first of its two triangles.
                if (opposite >= 0 && opposite / 3 < face) continue;
                for (var i = 0; i < decoders.Length; i++)
                    if (opposite < 0 || decoders[i].Read()) seams[i].Add(corner);
            }
        return [.. seams.Select(Corners.Split)];
    }

    /// <summary>
    /// Gives each corner a point: the corners of a vertex share one unless an attribute has a seam between them.
    /// </summary>
    public (int[] Points, int Count) AssignPoints()
    {
        if (Attributes.Length == 0) return (Corners.Vertices, _leftMost.Count);
        var points = new int[Corners.Vertices.Length];
        var count = 0;
        for (var vertex = 0; vertex < _leftMost.Count; vertex++)
        {
            var first = _leftMost[vertex];
            if (first < 0) continue;
            if (!_hole[vertex])
                // All around an inner vertex the first point starts right after a seam.
                for (var corner = Corners.SwingRight(first); corner >= 0 && corner != first; corner = Corners.SwingRight(corner))
                    if (Differs(corner, Corners.SwingLeft(corner)))
                    {
                        first = corner;
                        break;
                    }
            points[first] = count++;
            var previous = first;
            for (var corner = Corners.SwingRight(first); corner >= 0 && corner != first; corner = Corners.SwingRight(corner))
            {
                points[corner] = Differs(corner, previous) ? count++ : points[previous];
                previous = corner;
            }
        }
        return (points, count);

        bool Differs(int a, int b)
        {
            foreach (var attribute in Attributes)
                if (attribute.Vertices[a] != attribute.Vertices[b]) return true;
            return false;
        }
    }
}
