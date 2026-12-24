using System.Buffers.Binary;
using System.Numerics;

namespace Vultured;

/// <summary>Decodes the attributes of a Draco mesh, whose values are stored as corrections to predictions from the triangles around them.</summary>
internal sealed class DracoAttributes(DracoReader reader, int[] indices, int pointCount, DracoEdgebreaker? edgebreaker)
{
    private enum Coding { Raw = 0, Integer = 1, Quantized = 2, Normal = 3 }
    private enum Prediction { None = -2, Difference = 0, Parallelogram = 1, ConstrainedMultiParallelogram = 4, TexCoords = 5, Normal = 6 }
    private enum Correction { Wrap = 1, Octahedron = 3 }

    private const int Position = 0;
    private const int MostParallelograms = 4;

    private sealed class Source(int type, int dataType, int components, int id)
    {
        public int Type => type;
        public int DataType => dataType;
        public int Components => components;
        public int Id => id;
        public Coding Coding;
        /// <summary>The integers before they become the attribute's own values. A normal has two.</summary>
        public int[] Numbers = [];
        public double[] Values = [];
    }

    /// <summary>The attributes that go through the mesh in the same order.</summary>
    /// <param name="CornerOfEntry">Where each value was reached, or null for a mesh that keeps its vertices in order.</param>
    private sealed record Group(List<Source> Sources, DracoCorners? Corners, List<int>? CornerOfEntry, int[] EntryOfVertex, int[] EntryOfPoint, int Entries);

    private (int[] Numbers, int[] EntryOfPoint)? _positions;

    public List<DracoAttribute> Decode()
    {
        var headers = new (int Data, bool OfCorners, bool ByDegree)[reader.Byte()];
        if (edgebreaker is not null)
            for (var i = 0; i < headers.Length; i++) headers[i] = ((sbyte)reader.Byte(), reader.Byte() == 1, reader.Byte() == 1);
        var sources = new List<Source>[headers.Length];
        for (var i = 0; i < sources.Length; i++)
        {
            sources[i] = [];
            for (var left = reader.Count(255); left > 0; left--)
            {
                var (type, dataType, components) = (reader.Byte(), reader.Byte(), reader.Byte());
                reader.Byte(); // Normalized, which the accessor also says.
                if (components == 0) throw DracoReader.Invalid();
                sources[i].Add(new(type, dataType, components, reader.Count()));
            }
            foreach (var source in sources[i]) source.Coding = reader.Byte() is <= 3 and var coding ? (Coding)coding : throw DracoReader.Invalid();
        }

        var result = new List<DracoAttribute>();
        for (var i = 0; i < headers.Length; i++)
        {
            var group = CreateGroup(sources[i], headers[i].Data, headers[i].OfCorners, headers[i].ByDegree);
            foreach (var source in group.Sources)
            {
                if (source.Coding == Coding.Raw) ReadRaw(source, group.Entries);
                else ReadNumbers(source, group);
                if (source.Type == Position && source.Coding != Coding.Raw && source.Components == 3) _positions ??= (source.Numbers, group.EntryOfPoint);
            }
            foreach (var source in group.Sources)
            {
                Finish(source);
                result.Add(new(source.Id, source.Components, source.Values, group.EntryOfPoint));
            }
        }
        return result;
    }

    private Group CreateGroup(List<Source> sources, int data, bool ofCorners, bool byDegree)
    {
        if (edgebreaker is null)
        {
            int[] same = [.. Enumerable.Range(0, pointCount)];
            return new(sources, null, null, same, same, pointCount);
        }
        if (ofCorners && (uint)data >= (uint)edgebreaker.Attributes.Length) throw DracoReader.Invalid();
        var corners = ofCorners ? edgebreaker.Attributes[data] : edgebreaker.Corners;
        var order = corners.Traverse(byDegree);
        var entryOfVertex = new int[corners.LeftMost.Count];
        for (var entry = 0; entry < order.Count; entry++) entryOfVertex[corners.Vertices[order[entry]]] = entry;
        var entryOfPoint = new int[pointCount];
        for (var corner = 0; corner < indices.Length; corner++) entryOfPoint[indices[corner]] = entryOfVertex[corners.Vertices[corner]];
        return new(sources, corners, order, entryOfVertex, entryOfPoint, order.Count);
    }

    /// <summary>Draco's number of a value type: 1 to 8 are integers from int8 to uint64, 9 float, 10 double and 11 bool.</summary>
    private static int SizeOf(int dataType) => dataType switch { 1 or 2 or 11 => 1, 3 or 4 => 2, 5 or 6 or 9 => 4, 7 or 8 or 10 => 8, _ => throw DracoReader.Invalid() };

    private void ReadRaw(Source source, int entries)
    {
        var size = SizeOf(source.DataType);
        var data = reader.Take((long)entries * source.Components * size).Span;
        source.Values = new double[entries * source.Components];
        for (var i = 0; i < source.Values.Length; i++)
        {
            var value = data[(i * size)..];
            source.Values[i] = source.DataType switch
            {
                1 => (sbyte)value[0],
                2 or 11 => value[0],
                3 => BinaryPrimitives.ReadInt16LittleEndian(value),
                4 => BinaryPrimitives.ReadUInt16LittleEndian(value),
                5 => BinaryPrimitives.ReadInt32LittleEndian(value),
                6 => BinaryPrimitives.ReadUInt32LittleEndian(value),
                7 => BinaryPrimitives.ReadInt64LittleEndian(value),
                8 => BinaryPrimitives.ReadUInt64LittleEndian(value),
                9 => BinaryPrimitives.ReadSingleLittleEndian(value),
                _ => BinaryPrimitives.ReadDoubleLittleEndian(value),
            };
        }
    }

    private void Finish(Source source)
    {
        switch (source.Coding)
        {
            case Coding.Integer:
                // The integers wrap around in the type of the attribute.
                source.Values = Array.ConvertAll<int, double>(source.Numbers, source.DataType switch
                {
                    1 => value => (sbyte)value,
                    2 or 11 => value => (byte)value,
                    3 => value => (short)value,
                    4 => value => (ushort)value,
                    6 => value => (uint)value,
                    _ => value => value,
                });
                break;
            case Coding.Quantized:
                var minimum = new float[source.Components];
                for (var i = 0; i < minimum.Length; i++) minimum[i] = reader.Float();
                var range = reader.Float();
                var step = range / ((1u << ReadBits()) - 1);
                source.Values = new double[source.Numbers.Length];
                for (var i = 0; i < source.Values.Length; i++) source.Values[i] = source.Numbers[i] * step + minimum[i % minimum.Length];
                break;
            case Coding.Normal:
                if (source.Components != 3) throw DracoReader.Invalid();
                var scale = 2f / ((1 << ReadBits()) - 2);
                source.Values = new double[source.Numbers.Length / 2 * 3];
                for (var i = 0; i < source.Numbers.Length / 2; i++)
                {
                    var (y, z) = (source.Numbers[i * 2] * scale - 1, source.Numbers[i * 2 + 1] * scale - 1);
                    var x = 1 - MathF.Abs(y) - MathF.Abs(z);
                    var fold = MathF.Max(0, -x);
                    y += y < 0 ? fold : -fold;
                    z += z < 0 ? fold : -fold;
                    var normal = Vector3.Normalize(new(x, y, z));
                    (source.Values[i * 3], source.Values[i * 3 + 1], source.Values[i * 3 + 2]) = (normal.X, normal.Y, normal.Z);
                }
                break;
        }

        int ReadBits() => reader.Byte() is >= 1 and <= 30 and var bits ? bits : throw DracoReader.Invalid();
    }

    private void ReadNumbers(Source source, Group group)
    {
        var prediction = (Prediction)(sbyte)reader.Byte();
        var correction = prediction == Prediction.None ? 0 : (Correction)(sbyte)reader.Byte();
        if (prediction != Prediction.None && correction != (source.Coding == Coding.Normal ? Correction.Octahedron : Correction.Wrap))
            throw new NotSupportedException("The file uses an old Draco prediction that is not read. Compress it again with a current encoder.");
        var components = source.Coding == Coding.Normal ? 2 : source.Components;
        var numbers = source.Numbers = ReadCorrections(group.Entries * components, components);
        // The corrections of normals wrap around the octahedron instead of having a sign.
        if (correction != Correction.Octahedron)
            foreach (ref var number in numbers.AsSpan()) number = (int)((uint)number >> 1) ^ -(number & 1);
        if (prediction == Prediction.None || numbers.Length == 0) return;
        if (group.Corners is null) prediction = Prediction.Difference;

        switch (prediction)
        {
            case Prediction.Difference:
                if (correction == Correction.Octahedron)
                {
                    var octahedron = new Octahedron(reader);
                    var (s, t) = (0, 0);
                    for (var i = 0; i < numbers.Length; i += 2) (numbers[i], numbers[i + 1]) = (s, t) = octahedron.Correct(s, t, numbers[i], numbers[i + 1]);
                }
                else new Wrap(reader, numbers, components, group).Predict((_, _) => false);
                break;
            case Prediction.Parallelogram:
                var wrap = new Wrap(reader, numbers, components, group);
                wrap.Predict((entry, guess) => wrap.Parallelogram(entry, group.CornerOfEntry![entry], guess));
                break;
            case Prediction.ConstrainedMultiParallelogram: PredictFromChosen(numbers, components, group); break;
            case Prediction.TexCoords: PredictTexCoords(numbers, components, group); break;
            case Prediction.Normal: PredictNormals(numbers, group); break;
            default: throw new NotSupportedException("The file uses an old Draco prediction that is not read. Compress it again with a current encoder.");
        }
    }

    private int[] ReadCorrections(int count, int components)
    {
        if (reader.Byte() != 0) return reader.Symbols(count, components);
        var size = reader.Byte();
        if (size is 0 or > 4) throw DracoReader.Invalid();
        var data = reader.Take((long)count * size).Span;
        var result = new int[count];
        for (var i = 0; i < count; i++)
            for (var part = 0; part < size; part++) result[i] |= data[i * size + part] << part * 8;
        return result;
    }

    /// <summary>Predictions whose corrections wrap around the range of the values.</summary>
    private sealed class Wrap
    {
        private readonly int[] _numbers;
        private readonly int _components;
        private readonly Group _group;
        private readonly int _minimum, _maximum;
        private readonly long _range;

        public Wrap(DracoReader reader, int[] numbers, int components, Group group)
        {
            (_numbers, _components, _group) = (numbers, components, group);
            (_minimum, _maximum) = (reader.Int(), reader.Int());
            if (_minimum > _maximum) throw DracoReader.Invalid();
            _range = 1L + _maximum - _minimum;
        }

        /// <param name="guess">Fills in the prediction of an entry, or returns false to take the entry before.</param>
        public void Predict(Func<int, int[], bool> guess)
        {
            var predicted = new int[_components];
            for (var entry = 0; entry < _numbers.Length / _components; entry++)
            {
                var values = _numbers.AsSpan(entry * _components, _components);
                if (entry == 0 && !guess(0, predicted)) Array.Clear(predicted);
                else if (entry > 0 && !guess(entry, predicted)) _numbers.AsSpan((entry - 1) * _components, _components).CopyTo(predicted);
                for (var i = 0; i < _components; i++)
                {
                    var value = (long)Math.Clamp(predicted[i], _minimum, _maximum) + values[i];
                    values[i] = (int)(value > _maximum ? value - _range : value < _minimum ? value + _range : value);
                }
            }
        }

        /// <summary>Completes the triangle across the edge of a corner to a parallelogram, if its values are known.</summary>
        public bool Parallelogram(int entry, int corner, int[] guess)
        {
            var opposite = _group.Corners!.Opposite(corner);
            if (opposite < 0) return false;
            var far = _group.EntryOfVertex[_group.Corners.Vertices[opposite]];
            var next = _group.EntryOfVertex[_group.Corners.Vertices[DracoCorners.Next(opposite)]];
            var previous = _group.EntryOfVertex[_group.Corners.Vertices[DracoCorners.Previous(opposite)]];
            if (far >= entry || next >= entry || previous >= entry) return false;
            for (var i = 0; i < _components; i++)
                guess[i] = _numbers[next * _components + i] + _numbers[previous * _components + i] - _numbers[far * _components + i];
            return true;
        }
    }

    /// <summary>Averages the parallelograms around a vertex that the encoder did not mark as lying across a crease.</summary>
    private void PredictFromChosen(int[] numbers, int components, Group group)
    {
        var creases = new bool[MostParallelograms][];
        for (var i = 0; i < creases.Length; i++)
        {
            creases[i] = new bool[reader.Count(indices.Length)];
            if (creases[i].Length == 0) continue;
            var bits = reader.BitBlock();
            foreach (ref var crease in creases[i].AsSpan()) crease = bits.Read();
        }
        var used = new int[MostParallelograms];
        var wrap = new Wrap(reader, numbers, components, group);
        var guesses = Enumerable.Range(0, MostParallelograms).Select(_ => new int[components]).ToArray();
        wrap.Predict((entry, guess) =>
        {
            if (entry == 0) return false;
            var start = group.CornerOfEntry![entry];
            var count = 0;
            var left = true;
            for (var corner = start; corner >= 0;)
            {
                if (wrap.Parallelogram(entry, corner, guesses[count]) && ++count == MostParallelograms) break;
                corner = left ? group.Corners!.SwingLeft(corner) : group.Corners!.SwingRight(corner);
                if (corner == start) break;
                if (corner >= 0 || !left) continue;
                left = false;
                corner = group.Corners.SwingRight(start);
            }
            var kept = 0;
            Array.Clear(guess);
            for (var i = 0; i < count; i++)
            {
                var flags = creases[count - 1];
                if (used[count - 1] >= flags.Length) throw DracoReader.Invalid();
                if (flags[used[count - 1]++]) continue;
                kept++;
                for (var j = 0; j < components; j++) guess[j] += guesses[i][j];
            }
            for (var j = 0; j < components && kept > 0; j++) guess[j] /= kept;
            return kept > 0;
        });
    }

    private (long X, long Y, long Z) PositionAt(Group group, int entry)
    {
        var (numbers, entryOfPoint) = _positions ?? throw DracoReader.Invalid();
        var at = entryOfPoint[indices[group.CornerOfEntry![entry]]] * 3;
        return (numbers[at], numbers[at + 1], numbers[at + 2]);
    }

    /// <summary>Places a texture coordinate so that its triangle has the shape it has in space.</summary>
    private void PredictTexCoords(int[] numbers, int components, Group group)
    {
        if (components != 2) throw DracoReader.Invalid();
        var flips = new Stack<bool>();
        var count = reader.Int();
        if (count < 0 || count > group.Entries) throw DracoReader.Invalid();
        var bits = reader.BitBlock();
        var last = true;
        for (var i = 0; i < count; i++) flips.Push(last ^= !bits.Read());
        var wrap = new Wrap(reader, numbers, components, group);
        wrap.Predict((entry, guess) =>
        {
            var corner = group.CornerOfEntry![entry];
            var next = group.EntryOfVertex[group.Corners!.Vertices[DracoCorners.Next(corner)]];
            var previous = group.EntryOfVertex[group.Corners.Vertices[DracoCorners.Previous(corner)]];
            if (next < entry && previous < entry)
            {
                var (nextU, nextV) = ((long)numbers[next * 2], (long)numbers[next * 2 + 1]);
                var (previousU, previousV) = ((long)numbers[previous * 2], (long)numbers[previous * 2 + 1]);
                (guess[0], guess[1]) = ((int)previousU, (int)previousV);
                if ((nextU, nextV) == (previousU, previousV)) return true;
                var (tip, from, to) = (PositionAt(group, entry), PositionAt(group, next), PositionAt(group, previous));
                var edge = (X: to.X - from.X, Y: to.Y - from.Y, Z: to.Z - from.Z);
                var length = Dot(edge, edge);
                if (length != 0)
                {
                    var along = Dot(edge, (tip.X - from.X, tip.Y - from.Y, tip.Z - from.Z));
                    var (edgeU, edgeV) = (previousU - nextU, previousV - nextV);
                    var (footU, footV) = (nextU * length + along * edgeU, nextV * length + along * edgeV);
                    var away = (X: tip.X - (from.X + along * edge.X / length), Y: tip.Y - (from.Y + along * edge.Y / length), Z: tip.Z - (from.Z + along * edge.Z / length));
                    var height = (long)Root((ulong)Dot(away, away) * (ulong)length);
                    if (!flips.TryPop(out var positive)) throw DracoReader.Invalid();
                    var side = positive ? height : -height;
                    guess[0] = (int)((footU + edgeV * side) / length);
                    guess[1] = (int)((footV - edgeU * side) / length);
                    return true;
                }
            }
            if (next < entry) (guess[0], guess[1]) = (numbers[next * 2], numbers[next * 2 + 1]);
            else return false;
            return true;
        });

        static long Dot((long X, long Y, long Z) a, (long X, long Y, long Z) b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        static ulong Root(ulong value)
        {
            var root = (ulong)Math.Sqrt(value);
            while ((UInt128)root * root > value) root--;
            while ((UInt128)(root + 1) * (root + 1) <= value) root++;
            return root;
        }
    }

    /// <summary>Predicts a normal from the triangles around its vertex.</summary>
    private void PredictNormals(int[] numbers, Group group)
    {
        var octahedron = new Octahedron(reader);
        var flips = reader.BitBlock();
        var corners = group.Corners!;
        for (var entry = 0; entry < group.Entries; entry++)
        {
            var start = group.CornerOfEntry![entry];
            var center = PositionAt(group, entry);
            var (x, y, z) = (0L, 0L, 0L);
            for (var (corner, left) = (start, true); corner >= 0;)
            {
                var a = PositionAt(group, group.EntryOfVertex[corners.Vertices[DracoCorners.Next(corner)]]);
                var b = PositionAt(group, group.EntryOfVertex[corners.Vertices[DracoCorners.Previous(corner)]]);
                (a, b) = ((a.X - center.X, a.Y - center.Y, a.Z - center.Z), (b.X - center.X, b.Y - center.Y, b.Z - center.Z));
                x += a.Y * b.Z - a.Z * b.Y;
                y += a.Z * b.X - a.X * b.Z;
                z += a.X * b.Y - a.Y * b.X;
                corner = left ? corners.SwingLeft(corner) : corners.SwingRight(corner);
                if (corner == start) break;
                if (corner >= 0 || !left) continue;
                left = false;
                corner = corners.SwingRight(start);
            }
            const long Limit = 1 << 29;
            var sum = Math.Abs(x) + Math.Abs(y) + Math.Abs(z);
            if (sum > Limit)
            {
                var divisor = sum / Limit;
                (x, y, z) = (x / divisor, y / divisor, z / divisor);
            }
            var (s, t) = octahedron.Project(x, y, z, flips.Read());
            (numbers[entry * 2], numbers[entry * 2 + 1]) = octahedron.Correct(s, t, numbers[entry * 2], numbers[entry * 2 + 1]);
        }
    }

    /// <summary>Directions as a point in a square: an octahedron with its lower half folded out.</summary>
    private readonly struct Octahedron
    {
        private readonly int _steps, _center;

        public Octahedron(DracoReader reader)
        {
            _steps = reader.Int();
            reader.Int(); // The center, which follows from it.
            if (_steps < 3 || (_steps & _steps + 1) != 0) throw DracoReader.Invalid();
            _center = (_steps - 1) / 2;
        }

        public (int S, int T) Project(long x, long y, long z, bool flip)
        {
            var sum = Math.Abs(x) + Math.Abs(y) + Math.Abs(z);
            if (sum == 0) (x, y) = (_center, 0);
            else (x, y) = (x * _center / sum, y * _center / sum);
            var rest = _center - Math.Abs(x) - Math.Abs(y);
            z = sum == 0 || z >= 0 ? rest : -rest;
            if (flip) (x, y, z) = (-x, -y, -z);
            var most = _steps - 1;
            var (s, t) = x >= 0 ? (y + _center, z + _center)
                : (y < 0 ? Math.Abs(z) : most - Math.Abs(z), z < 0 ? Math.Abs(y) : most - Math.Abs(y));
            // The points on the border that are the same direction have one name.
            if ((s, t) == (0, 0) || (s, t) == (0, most) || (s, t) == (most, 0)) return (most, most);
            if (s == 0 && t > _center) t = 2 * _center - t;
            else if (s == most && t < _center) t = 2 * _center - t;
            else if (t == most && s < _center) s = 2 * _center - s;
            else if (t == 0 && s > _center) s = 2 * _center - s;
            return ((int)s, (int)t);
        }

        public (int S, int T) Correct(int s, int t, int correctionS, int correctionT)
        {
            // Corrections are small where the prediction is turned into the lower left of the inner diamond.
            (s, t) = (s - _center, t - _center);
            var inside = Math.Abs(s) + Math.Abs(t) <= _center;
            if (!inside) (s, t) = Invert(s, t);
            var turns = (s, t) == (0, 0) || s < 0 && t <= 0 ? 0 : s == 0 ? t > 0 ? 3 : 1 : s > 0 ? t >= 0 ? 2 : 1 : 3;
            (s, t) = Turn(s, t, turns);
            (s, t) = (Around(s + correctionS), Around(t + correctionT));
            (s, t) = Turn(s, t, (4 - turns) % 4);
            if (!inside) (s, t) = Invert(s, t);
            return (s + _center, t + _center);
        }

        private int Around(int value) => value > _center ? value - _steps : value < -_center ? value + _steps : value;

        private static (int S, int T) Turn(int s, int t, int turns) => turns switch { 1 => (t, -s), 2 => (-s, -t), 3 => (-t, s), _ => (s, t) };

        /// <summary>Swaps the inside of the diamond with the outside, quadrant by quadrant.</summary>
        private (int S, int T) Invert(int s, int t)
        {
            var (signS, signT) = s >= 0 && t >= 0 ? (1, 1) : s <= 0 && t <= 0 ? (-1, -1) : (s > 0 ? 1 : -1, t > 0 ? 1 : -1);
            var (cornerS, cornerT) = (signS * _center, signT * _center);
            (s, t) = (2 * s - cornerS, 2 * t - cornerT);
            (s, t) = signS * signT >= 0 ? (-t, -s) : (t, s);
            return ((s + cornerS) / 2, (t + cornerT) / 2);
        }
    }
}
