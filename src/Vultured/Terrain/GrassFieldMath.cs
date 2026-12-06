using System.Numerics;

namespace Vultured;

internal static class GrassFieldMath
{
    public const float TileSize = 8;
    public const int MaxBlades = 1_800_000;
    public const int MaxSources = 64;

    internal readonly record struct TileRange(int X, int Z, int Width, int Height);

    public static TileRange Tiles(Heightfield field, Vector3 camera, float distance, int side)
    {
        var local = new Vector2(camera.X, camera.Z) - field.Origin;
        var min = Vector2.Clamp(Floor((local - new Vector2(distance)) / TileSize), Vector2.Zero, new(side));
        var max = Vector2.Clamp(Floor((local + new Vector2(distance)) / TileSize) + Vector2.One, Vector2.Zero, new(side));
        return new((int)min.X, (int)min.Y, (int)(max.X - min.X), (int)(max.Y - min.Y));

        static Vector2 Floor(Vector2 value) => new(MathF.Floor(value.X), MathF.Floor(value.Y));
    }

    public static (float Min, float Max) HeightBounds(Heightfield field, int x, int z)
    {
        var loX = Math.Min((int)MathF.Floor(x * TileSize / field.CellSize), field.Samples - 1);
        var loZ = Math.Min((int)MathF.Floor(z * TileSize / field.CellSize), field.Samples - 1);
        var hiX = Math.Min((int)MathF.Ceiling((x + 1) * TileSize / field.CellSize), field.Samples - 1);
        var hiZ = Math.Min((int)MathF.Ceiling((z + 1) * TileSize / field.CellSize), field.Samples - 1);
        var min = float.PositiveInfinity;
        var max = float.NegativeInfinity;
        for (var j = loZ; j <= hiZ; j++)
        for (var i = loX; i <= hiX; i++)
        {
            min = MathF.Min(min, field[i, j]);
            max = MathF.Max(max, field[i, j]);
        }
        return (min, max);
    }

    public static float Recovery(float delta, float halfLife) => MathF.Pow(2, -Math.Max(delta, 0) / Math.Max(halfLife, 0.01f));

    public static void ValidateMap(GrassFieldMap map)
    {
        if (map.Resolution is < 1 or > 2048) throw new ArgumentOutOfRangeException(nameof(map.Resolution));
        var count = map.Resolution * map.Resolution;
        Check(map.Density, count, nameof(map.Density));
        Check(map.Height, count, nameof(map.Height));
        Check(map.ColorRgb, count * 3, nameof(map.ColorRgb));
        Check(map.Species, count, nameof(map.Species));
        if (map.Species is { } species && species.Any(value => value > 3))
            throw new ArgumentException("Grass species map indices must be between 0 and 3.");
    }

    private static void Check(byte[]? values, int count, string name)
    {
        if (values is not null && values.Length != count)
            throw new ArgumentException($"Expected {count} bytes in the grass {name} map.", name);
    }
}
