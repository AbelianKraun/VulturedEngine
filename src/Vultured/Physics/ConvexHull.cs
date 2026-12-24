using System.Numerics;

namespace Vultured.Physics;

internal readonly record struct Point3(double X, double Y, double Z)
{
    public Point3(Vector3 v) : this(v.X, v.Y, v.Z) { }
    public static Point3 operator +(Point3 a, Point3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Point3 operator -(Point3 a, Point3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Point3 operator *(Point3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static double Dot(Point3 a, Point3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Point3 Cross(Point3 a, Point3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public double Length => Math.Sqrt(Dot(this, this));
    public double this[int axis] => axis == 0 ? X : axis == 1 ? Y : Z;
    public Point3 With(int axis, double value) => axis == 0 ? this with { X = value } : axis == 1 ? this with { Y = value } : this with { Z = value };
    public Vector3 ToVector() => new((float)X, (float)Y, (float)Z);
}

/// <summary>
/// The convex hull of a set of points, by quickhull (Barber, Dobkin, Huhdanpaa 1996). The point that sticks out furthest
/// joins first, so a hull stopped at a number of vertices keeps the ones that matter.
/// </summary>
internal sealed class ConvexHull
{
    private struct Face
    {
        public int A, B, C;
        // Across the edges AB, BC and CA.
        public int AB, BC, CA;
        public Point3 Normal;
        public double Offset;
        public List<int>? Outside;
        public int Furthest;
        public double Distance;
        public bool Dead;
        public int Mark;
    }

    /// <summary>The corners in use, each once.</summary>
    public required Point3[] Points { get; init; }
    /// <summary>Counterclockwise seen from outside, three indices into <see cref="Points"/> each.</summary>
    public required int[] Triangles { get; init; }
    public required double Volume { get; init; }

    /// <returns>Null when the points lie in a plane, on a line or in one place.</returns>
    public static ConvexHull? Build(IReadOnlyList<Point3> points, int maxVertices = int.MaxValue)
    {
        if (points.Count < 4) return null;
        var (min, max) = (points[0], points[0]);
        for (var i = 1; i < points.Count; i++)
        {
            var p = points[i];
            min = new(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y), Math.Min(min.Z, p.Z));
            max = new(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y), Math.Max(max.Z, p.Z));
        }
        var tolerance = 1e-6 * (max - min).Length;
        if (tolerance == 0 || !Simplex(points, tolerance, out var corners)) return null;

        var faces = new List<Face>(64);
        // The faces with points beyond them, the furthest first.
        var queue = new PriorityQueue<int, double>();
        var visible = new List<int>();
        var (a, b, c, d) = corners;
        if (Point3.Dot(Point3.Cross(points[b] - points[a], points[c] - points[a]), points[d] - points[a]) > 0) (b, c) = (c, b);
        // d is behind abc; the other three faces join at d.
        faces.Add(Make(a, b, c, 1, 2, 3));
        faces.Add(Make(b, a, d, 0, 3, 2));
        faces.Add(Make(c, b, d, 0, 1, 3));
        faces.Add(Make(a, c, d, 0, 2, 1));
        var all = new int[points.Count];
        for (var i = 0; i < all.Length; i++) all[i] = i;
        Distribute(all, 0);

        var vertices = 4;
        var (startsAt, endsAt) = (new int[points.Count], new int[points.Count]);
        var stack = new Stack<int>();
        var horizon = new List<(int From, int To, int Behind)>();
        var orphans = new List<int>();
        var mark = 0;
        while (vertices < maxVertices)
        {
            if (!queue.TryDequeue(out var best, out _)) break;
            if (faces[best].Dead) continue;
            var tip = faces[best].Furthest;
            mark++;
            horizon.Clear();
            orphans.Clear();
            visible.Clear();
            Flag(best, mark);
            stack.Push(best);
            while (stack.TryPop(out var index))
            {
                var face = faces[index];
                Cross(face.A, face.B, face.AB);
                Cross(face.B, face.C, face.BC);
                Cross(face.C, face.A, face.CA);

                void Cross(int from, int to, int behind)
                {
                    if (faces[behind].Mark == mark) return;
                    if (Above(behind, tip) > tolerance)
                    {
                        Flag(behind, mark);
                        stack.Push(behind);
                    }
                    else horizon.Add((from, to, behind));
                }
            }
            // An edge found before the face behind it turned out to be visible is not on the horizon.
            horizon.RemoveAll(edge => faces[edge.Behind].Mark == mark);
            if (!Loop())
            {
                // Rounding made a horizon that is not one loop: the point is as good as on the hull.
                Drop(best, tip);
                continue;
            }
            var first = faces.Count;
            for (var i = 0; i < horizon.Count; i++) (startsAt[horizon[i].From], endsAt[horizon[i].To]) = (first + i, first + i);
            foreach (var (from, to, behind) in horizon)
            {
                faces.Add(Make(from, to, tip, behind, startsAt[to], endsAt[from]));
                var next = faces[behind];
                if (next.A == to && next.B == from) next.AB = faces.Count - 1;
                else if (next.B == to && next.C == from) next.BC = faces.Count - 1;
                else next.CA = faces.Count - 1;
                faces[behind] = next;
            }
            foreach (var i in visible)
            {
                var gone = faces[i];
                if (gone.Outside is { } outside) orphans.AddRange(outside);
                (gone.Dead, gone.Outside) = (true, null);
                faces[i] = gone;
            }
            orphans.Remove(tip);
            Distribute(orphans, first);
            vertices++;
        }
        return Finish(points, faces);

        Face Make(int i, int j, int k, int ij, int jk, int ki)
        {
            var normal = Point3.Cross(points[j] - points[i], points[k] - points[i]);
            var length = normal.Length;
            if (length > 0) normal *= 1 / length;
            return new() { A = i, B = j, C = k, AB = ij, BC = jk, CA = ki, Normal = normal, Offset = Point3.Dot(normal, points[i]) };
        }

        double Above(int face, int point) => Point3.Dot(faces[face].Normal, points[point]) - faces[face].Offset;

        void Flag(int index, int value)
        {
            faces[index] = faces[index] with { Mark = value };
            visible.Add(index);
        }

        void Distribute(IReadOnlyList<int> loose, int from)
        {
            for (var n = 0; n < loose.Count; n++)
            {
                var point = loose[n];
                for (var i = from; i < faces.Count; i++)
                {
                    var height = Above(i, point);
                    if (height <= tolerance) continue;
                    var face = faces[i];
                    (face.Outside ??= []).Add(point);
                    if (height > face.Distance) (face.Furthest, face.Distance) = (point, height);
                    faces[i] = face;
                    break;
                }
            }
            for (var i = from; i < faces.Count; i++)
                if (faces[i].Outside is not null) queue.Enqueue(i, -faces[i].Distance);
        }

        bool Loop()
        {
            if (horizon.Count < 3) return false;
            foreach (var (from, to, _) in horizon) (startsAt[from], startsAt[to], endsAt[to]) = (-1, -1, -1);
            foreach (var (from, to, _) in horizon)
            {
                if (startsAt[from] >= 0 || endsAt[to] >= 0) return false;
                (startsAt[from], endsAt[to]) = (to, from);
            }
            var (at, steps) = (horizon[0].From, 0);
            do
            {
                at = startsAt[at];
                steps++;
            }
            while (at != horizon[0].From && at >= 0 && steps < horizon.Count);
            return at == horizon[0].From && steps == horizon.Count;
        }

        void Drop(int index, int point)
        {
            var face = faces[index];
            face.Outside!.Remove(point);
            face.Distance = 0;
            foreach (var other in face.Outside)
                if (Above(index, other) is var height && height > face.Distance) (face.Furthest, face.Distance) = (other, height);
            if (face.Outside.Count == 0) face.Outside = null;
            else queue.Enqueue(index, -face.Distance);
            faces[index] = face;
        }
    }

    private static bool Simplex(IReadOnlyList<Point3> points, double tolerance, out (int, int, int, int) corners)
    {
        corners = default;
        var (low, high) = (0, 0);
        var span = 0.0;
        for (var axis = 0; axis < 3; axis++)
        {
            var (from, to) = (0, 0);
            for (var i = 1; i < points.Count; i++)
            {
                if (points[i][axis] < points[from][axis]) from = i;
                if (points[i][axis] > points[to][axis]) to = i;
            }
            if (points[to][axis] - points[from][axis] is var width && width > span) (low, high, span) = (from, to, width);
        }
        var along = (points[high] - points[low]) * (1 / (points[high] - points[low]).Length);
        var (third, reach) = (-1, tolerance);
        for (var i = 0; i < points.Count; i++)
            if (Point3.Cross(points[i] - points[low], along).Length is var away && away > reach) (third, reach) = (i, away);
        if (third < 0) return false;
        var normal = Point3.Cross(points[high] - points[low], points[third] - points[low]);
        normal *= 1 / normal.Length;
        (var fourth, reach) = (-1, tolerance);
        for (var i = 0; i < points.Count; i++)
            if (Math.Abs(Point3.Dot(points[i] - points[low], normal)) is var away && away > reach) (fourth, reach) = (i, away);
        corners = (low, high, third, fourth);
        return fourth >= 0;
    }

    private static ConvexHull Finish(IReadOnlyList<Point3> points, List<Face> faces)
    {
        var used = new Dictionary<int, int>();
        var corners = new List<Point3>();
        var triangles = new List<int>();
        var volume = 0.0;
        foreach (var face in faces)
        {
            if (face.Dead) continue;
            triangles.Add(Use(face.A));
            triangles.Add(Use(face.B));
            triangles.Add(Use(face.C));
            var origin = corners[0];
            volume += Point3.Dot(points[face.A] - origin, Point3.Cross(points[face.B] - origin, points[face.C] - origin));
        }
        return new() { Points = [.. corners], Triangles = [.. triangles], Volume = volume / 6 };

        int Use(int point)
        {
            if (used.TryGetValue(point, out var index)) return index;
            corners.Add(points[point]);
            return used[point] = corners.Count - 1;
        }
    }
}
