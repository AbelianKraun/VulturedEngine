namespace Vultured;

/// <summary>
/// Triangles by their corners, three per triangle. The opposite of a corner is the corner across its edge in the next triangle.
/// </summary>
internal class DracoCorners
{
    protected const int None = -1;

    /// <summary>The vertex of each corner.</summary>
    public required int[] Vertices { get; init; }
    public required int[] Opposites { get; init; }
    /// <summary>For each vertex the corner to start from to go around it to the right, or -1 for a vertex that is not used.</summary>
    public required List<int> LeftMost { get; init; }

    public static int Next(int corner) => corner < 0 ? None : corner % 3 == 2 ? corner - 2 : corner + 1;
    public static int Previous(int corner) => corner < 0 ? None : corner % 3 == 0 ? corner + 2 : corner - 1;

    public int Opposite(int corner) => corner < 0 ? None : Opposites[corner];
    public int Vertex(int corner) => corner < 0 ? None : Vertices[corner];

    /// <summary>The corner of the same vertex in the triangle to the left or to the right.</summary>
    public int SwingLeft(int corner) => Next(Opposite(Next(corner)));
    public int SwingRight(int corner) => Previous(Opposite(Previous(corner)));

    public bool IsOnBoundary(int vertex) => LeftMost[vertex] is var corner && (corner < 0 || SwingLeft(corner) < 0);

    /// <summary>The corners as an attribute sees them that has several values at the vertices along the edges opposite to <paramref name="seams"/>.</summary>
    public DracoCorners Split(List<int> seams)
    {
        var opposites = (int[])Opposites.Clone();
        var onSeam = new bool[LeftMost.Count];
        foreach (var seam in seams)
        {
            Mark(seam);
            if (Opposite(seam) is >= 0 and var other) Mark(other);
        }
        var split = new DracoCorners { Vertices = new int[Vertices.Length], Opposites = opposites, LeftMost = [] };
        for (var vertex = 0; vertex < LeftMost.Count; vertex++)
        {
            var first = LeftMost[vertex];
            if (first < 0) continue;
            if (onSeam[vertex])
                for (var corner = split.SwingLeft(first); corner >= 0; corner = split.SwingLeft(corner))
                {
                    if (corner == LeftMost[vertex]) throw DracoReader.Invalid();
                    first = corner;
                }
            split.Vertices[first] = split.LeftMost.Count;
            split.LeftMost.Add(first);
            for (var corner = SwingRight(first); corner >= 0 && corner != first; corner = SwingRight(corner))
            {
                if (opposites[Next(corner)] < 0 && Opposites[Next(corner)] >= 0) split.LeftMost.Add(corner);
                split.Vertices[corner] = split.LeftMost.Count - 1;
            }
        }
        return split;

        void Mark(int corner)
        {
            opposites[corner] = None;
            onSeam[Vertex(Next(corner))] = onSeam[Vertex(Previous(corner))] = true;
        }
    }

    /// <summary>
    /// The corner through which each value of an attribute is reached, in the order of the bitstream.
    /// </summary>
    /// <param name="byDegree">Goes on to the vertices whose neighbors are known, instead of depth first.</param>
    public List<int> Traverse(bool byDegree)
    {
        var order = new List<int>();
        var faceDone = new bool[Vertices.Length / 3];
        var vertexDone = new bool[LeftMost.Count];
        var degrees = byDegree ? new int[LeftMost.Count] : [];
        Stack<int>[] stacks = [new(), new(), new()];
        var best = 0;
        for (var face = 0; face < faceDone.Length; face++)
        {
            if (faceDone[face]) continue;
            Visit(Next(face * 3));
            Visit(Previous(face * 3));
            if (byDegree) FollowDegrees(face * 3);
            else GoDeep(face * 3);
        }
        return order;

        void Visit(int corner)
        {
            var vertex = Vertices[corner];
            if (vertexDone[vertex]) return;
            vertexDone[vertex] = true;
            order.Add(corner);
        }

        bool Done(int corner) => corner < 0 || faceDone[corner / 3];

        void GoDeep(int start)
        {
            var stack = stacks[0];
            stack.Push(start);
            while (stack.TryPop(out var corner))
                while (!Done(corner))
                {
                    faceDone[corner / 3] = true;
                    var vertex = Vertices[corner];
                    var right = Opposite(Next(corner));
                    if (!vertexDone[vertex])
                    {
                        Visit(corner);
                        if (!IsOnBoundary(vertex))
                        {
                            corner = right;
                            continue;
                        }
                    }
                    var left = Opposite(Previous(corner));
                    if (Done(right)) corner = left;
                    else
                    {
                        if (!Done(left)) stack.Push(left);
                        corner = right;
                    }
                }
        }

        void FollowDegrees(int start)
        {
            Visit(start);
            stacks[0].Push(start);
            best = 0;
            while (Pop() is >= 0 and var corner)
                while (!Done(corner))
                {
                    faceDone[corner / 3] = true;
                    Visit(corner);
                    var (right, left) = (Opposite(Next(corner)), Opposite(Previous(corner)));
                    var (rightDone, leftDone) = (Done(right), Done(left));
                    corner = None;
                    if (!leftDone)
                    {
                        var priority = Priority(left);
                        if (rightDone && priority <= best)
                        {
                            corner = left;
                            continue;
                        }
                        Push(left, priority);
                    }
                    if (rightDone) continue;
                    var rightPriority = Priority(right);
                    if (rightPriority <= best) corner = right;
                    else Push(right, rightPriority);
                }
        }

        int Priority(int corner) => vertexDone[Vertices[corner]] ? 0 : ++degrees[Vertices[corner]] > 1 ? 1 : 2;

        void Push(int corner, int priority)
        {
            stacks[priority].Push(corner);
            best = Math.Min(best, priority);
        }

        int Pop()
        {
            for (var priority = best; priority < stacks.Length; priority++)
                if (stacks[priority].TryPop(out var corner))
                {
                    best = priority;
                    return corner;
                }
            return None;
        }
    }
}
