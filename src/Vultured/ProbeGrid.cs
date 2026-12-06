using System.Numerics;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>A regular world-space DDGI probe grid. Origin is the first probe and spacing is in world units.</summary>
public readonly record struct ProbeGrid
{
    internal const int TileSize = 8;
    public const int MaxAxis = 16;

    public Vector3 Origin { get; }
    public float Spacing { get; }
    public int X { get; }
    public int Y { get; }
    public int Z { get; }
    [JsonIgnore] public int Count => X * Y * Z;
    [JsonIgnore] public Vector3 End => Position(X - 1, Y - 1, Z - 1);
    [JsonIgnore] public float RayDistance => 5 * Spacing;
    internal bool IsValid => Count > 0;
    internal int AtlasWidth => X * TileSize;
    internal int AtlasHeight => Y * Z * TileSize;

    [JsonConstructor]
    public ProbeGrid(Vector3 origin, float spacing, int x, int y, int z)
    {
        if (!float.IsFinite(origin.X) || !float.IsFinite(origin.Y) || !float.IsFinite(origin.Z))
            throw new ArgumentOutOfRangeException(nameof(origin));
        if (!float.IsFinite(spacing) || spacing < 0.05f || spacing > 10000)
            throw new ArgumentOutOfRangeException(nameof(spacing));
        ArgumentOutOfRangeException.ThrowIfLessThan(x, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(y, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(z, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(x, MaxAxis);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(y, MaxAxis);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(z, MaxAxis);
        Origin = origin;
        Spacing = spacing;
        X = x;
        Y = y;
        Z = z;
    }

    public int Index(int x, int y, int z)
    {
        if ((uint)x >= (uint)X || (uint)y >= (uint)Y || (uint)z >= (uint)Z)
            throw new ArgumentOutOfRangeException(nameof(x), "Probe coordinates must lie inside the grid.");
        return x + X * (y + Y * z);
    }

    public (int X, int Y, int Z) Coordinates(int index)
    {
        if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
        return (index % X, (index / X) % Y, index / (X * Y));
    }

    public Vector3 Position(int x, int y, int z)
    {
        Index(x, y, z);
        return Origin + new Vector3(x, y, z) * Spacing;
    }

    public Vector3 Position(int index)
    {
        var (x, y, z) = Coordinates(index);
        return Position(x, y, z);
    }

    internal (int X, int Y) AtlasTile(int index)
    {
        var (x, y, z) = Coordinates(index);
        return (x * TileSize, (y + Y * z) * TileSize);
    }
}

internal static class ProbeOctahedral
{
    public static Vector2 Encode(Vector3 direction)
    {
        var denominator = MathF.Abs(direction.X) + MathF.Abs(direction.Y) + MathF.Abs(direction.Z);
        if (!float.IsFinite(denominator) || denominator <= 0) throw new ArgumentOutOfRangeException(nameof(direction));
        var oct = new Vector2(direction.X, direction.Y) / denominator;
        if (direction.Z < 0) oct = Fold(oct);
        return oct * 0.5f + new Vector2(0.5f);
    }

    public static Vector3 Decode(Vector2 uv)
    {
        var oct = uv * 2 - Vector2.One;
        var z = 1 - MathF.Abs(oct.X) - MathF.Abs(oct.Y);
        if (z < 0) oct = Fold(oct);
        return Vector3.Normalize(new Vector3(oct, z));
    }

    private static Vector2 Fold(Vector2 p) => new(
        (1 - MathF.Abs(p.Y)) * (p.X < 0 ? -1 : 1),
        (1 - MathF.Abs(p.X)) * (p.Y < 0 ? -1 : 1));
}
