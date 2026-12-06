namespace Vultured.Physics;

/// <summary>A symmetric 32-layer collision matrix. All pairs start enabled.</summary>
public sealed class CollisionMatrix
{
    private readonly uint[] _rows;

    public CollisionMatrix() => _rows = Enumerable.Repeat(PhysicsLayers.All, PhysicsLayers.Count).ToArray();

    public CollisionMatrix(ReadOnlySpan<uint> rows)
    {
        if (rows.Length != PhysicsLayers.Count) throw new ArgumentException("Expected 32 collision masks.", nameof(rows));
        _rows = rows.ToArray();
        for (var layer = 0; layer < PhysicsLayers.Count; layer++)
            for (var other = layer + 1; other < PhysicsLayers.Count; other++)
                if (((rows[layer] >> other) & 1) != ((rows[other] >> layer) & 1))
                    throw new ArgumentException("The collision matrix must be symmetric.", nameof(rows));
    }

    public uint MaskFor(int layer)
    {
        _ = PhysicsLayers.Bit(layer);
        return _rows[layer];
    }

    public bool Allows(int first, int second) => (MaskFor(first) & PhysicsLayers.Bit(second)) != 0;

    public void Set(int first, int second, bool enabled)
    {
        var a = PhysicsLayers.Bit(first);
        var b = PhysicsLayers.Bit(second);
        _rows[first] = enabled ? _rows[first] | b : _rows[first] & ~b;
        _rows[second] = enabled ? _rows[second] | a : _rows[second] & ~a;
    }

    public uint[] ToArray() => (uint[])_rows.Clone();
}
