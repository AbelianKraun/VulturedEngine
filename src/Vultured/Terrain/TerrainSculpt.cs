using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>
/// What sculpting changed of a terrain: height differences over the ground its settings make, in square tiles. It never
/// changes; an edit makes another one that shares every tile it did not touch. So a scene does not grow with the number of
/// strokes, and comparing two of them finds the ground between them at once.
/// </summary>
[JsonConverter(typeof(TerrainSculptConverter))]
public sealed class TerrainSculpt
{
    /// <summary>Samples along each side of a tile.</summary>
    internal const int TileSide = 32;
    /// <summary>Steps in a metre: heights are kept to a quarter of a millimetre.</summary>
    internal const float UnitsPerMetre = 4096;
    internal const float MaxOffset = 200_000;

    private static readonly SearchValues<char> TextCharacters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_");

    private readonly Tile?[] _tiles;

    /// <summary>Samples along each side of the terrain it was made for. A terrain of another resolution resamples it.</summary>
    public int Samples { get; }

    /// <summary>Tiles that hold a change.</summary>
    public int TileCount => _tiles.Count(tile => tile is not null);

    internal int TilesPerSide => (Samples + TileSide - 1) / TileSide;

    internal TerrainSculpt(int samples) : this(samples, new Tile?[Grid(samples)]) { }

    private TerrainSculpt(int samples, Tile?[] tiles) => (Samples, _tiles) = (samples, tiles);

    private static int Grid(int samples)
    {
        if (samples is < 2 or > 16385) throw new InvalidDataException($"A sculpted terrain cannot have {samples} samples per side.");
        var side = (samples + TileSide - 1) / TileSide;
        return side * side;
    }

    /// <summary>The height differences of a tile in units, row-major, or empty where nothing changed.</summary>
    internal ReadOnlySpan<int> Units(int tile) => _tiles[tile] is { } held ? held.Units : [];

    /// <summary>Whether a tile is known to be the same in both, without looking into it.</summary>
    internal static bool Same(TerrainSculpt? a, TerrainSculpt? b, int tile)
    {
        var (left, right) = (a?._tiles[tile], b?._tiles[tile]);
        return ReferenceEquals(left, right) || left is not null && right is not null && left.SameText(right);
    }

    /// <summary>About how many bytes the tiles take that <paramref name="before"/> does not have.</summary>
    internal static int NewBytes(TerrainSculpt? before, TerrainSculpt? now)
    {
        if (now is null || ReferenceEquals(before, now)) return 0;
        var bytes = now._tiles.Length * 8;
        for (var tile = 0; tile < now._tiles.Length; tile++)
            if (now._tiles[tile] is { } held && (before is null || before.Samples != now.Samples || before._tiles[tile] != held)) bytes += TileSide * TileSide * sizeof(int) + 64;
        return bytes;
    }

    /// <summary>A tile as the scene file holds it, a string in quotes, or null where nothing changed. The same object each time.</summary>
    internal string? Json(int tile) => _tiles[tile]?.Json;

    /// <summary>The tiles that hold a change, in order.</summary>
    internal IEnumerable<int> Touched => Enumerable.Range(0, _tiles.Length).Where(tile => _tiles[tile] is not null);

    /// <summary>This with other tiles in some places. Null in place of units gives a tile back.</summary>
    internal TerrainSculpt With(IEnumerable<(int Tile, int[]? Units)> changes)
    {
        Tile?[] tiles = [.. _tiles];
        foreach (var (tile, units) in changes) tiles[tile] = units is null || !units.AsSpan().ContainsAnyExcept(0) ? null : new Tile(units);
        return new(Samples, tiles);
    }

    /// <summary>This with new units for some samples; the same object when none is different.</summary>
    /// <param name="next">Gives the units of a sample from its place and those it has.</param>
    internal TerrainSculpt Changed(TexelRect samples, Func<int, int, int, int> next)
    {
        var changes = new List<(int, int[]?)>();
        for (var tz = samples.Y / TileSide; tz <= (samples.Y + samples.Height - 1) / TileSide; tz++)
        for (var tx = samples.X / TileSide; tx <= (samples.X + samples.Width - 1) / TileSide; tx++)
        {
            var tile = tz * TilesPerSide + tx;
            var before = Units(tile);
            var units = before.IsEmpty ? new int[TileSide * TileSide] : before.ToArray();
            var changed = false;
            for (var z = Math.Max(tz * TileSide, samples.Y); z < Math.Min((tz + 1) * TileSide, samples.Y + samples.Height); z++)
            for (var x = Math.Max(tx * TileSide, samples.X); x < Math.Min((tx + 1) * TileSide, samples.X + samples.Width); x++)
            {
                ref var unit = ref units[(z - tz * TileSide) * TileSide + x - tx * TileSide];
                var wanted = next(x, z, unit);
                changed |= wanted != unit;
                unit = wanted;
            }
            if (changed) changes.Add((tile, units));
        }
        return changes.Count == 0 ? this : With(changes);
    }

    /// <summary>Adds the samples where two sculpts of a terrain differ.</summary>
    internal static void AddDifference(TerrainSculpt? was, TerrainSculpt? now, int samples, TexelRegions changed)
    {
        if (ReferenceEquals(was, now)) return;
        var perSide = (samples + TileSide - 1) / TileSide;
        for (var tile = 0; tile < perSide * perSide; tile++)
        {
            if (Same(was, now, tile)) continue;
            var before = was is null ? [] : was.Units(tile);
            var after = now is null ? [] : now.Units(tile);
            int left = TileSide, top = TileSide, right = -1, bottom = -1;
            for (var i = 0; i < TileSide * TileSide; i++)
            {
                if ((before.IsEmpty ? 0 : before[i]) == (after.IsEmpty ? 0 : after[i])) continue;
                (left, right) = (Math.Min(left, i % TileSide), Math.Max(right, i % TileSide));
                (top, bottom) = (Math.Min(top, i / TileSide), i / TileSide);
            }
            if (right >= 0) changed.Add(new TexelRect(tile % perSide * TileSide + left, tile / perSide * TileSide + top, right - left + 1, bottom - top + 1).Clamp(samples, samples));
        }
    }

    internal static TerrainSculpt FromText(int samples, IEnumerable<(int Tile, string Text)> texts)
    {
        var tiles = new Tile?[Grid(samples)];
        foreach (var (tile, text) in texts)
        {
            if ((uint)tile >= (uint)tiles.Length) throw new InvalidDataException($"A terrain of {samples} samples has no sculpted tile {tile}.");
            if (text.AsSpan().ContainsAnyExcept(TextCharacters)) throw new InvalidDataException("A tile of the terrain's sculpted heights is damaged.");
            tiles[tile] = new Tile($"\"{text}\"");
        }
        return new(samples, tiles);
    }

    /// <summary>This with other tiles in some places, as <see cref="Json"/> gave them. Null gives a tile back.</summary>
    internal TerrainSculpt WithJson(IEnumerable<(int Tile, string? Json)> changes)
    {
        Tile?[] tiles = [.. _tiles];
        foreach (var (tile, json) in changes) tiles[tile] = json is null ? null : new Tile(json);
        return new(Samples, tiles);
    }

    /// <summary>This with the tiles of <paramref name="other"/> that hold the same thing, so that a later comparison is quick.</summary>
    internal TerrainSculpt Sharing(TerrainSculpt? other)
    {
        if (other is null || other.Samples != Samples) return this;
        Tile?[] tiles = [.. _tiles];
        for (var i = 0; i < tiles.Length; i++)
            if (Same(this, other, i)) tiles[i] = other._tiles[i];
        return new(Samples, tiles);
    }

    /// <summary>The same shape for a terrain with another number of samples.</summary>
    internal TerrainSculpt Resample(int samples)
    {
        if (samples == Samples) return this;
        var offsets = new float[Samples * Samples];
        foreach (var tile in Touched)
        {
            var units = Units(tile);
            var (left, top) = (tile % TilesPerSide * TileSide, tile / TilesPerSide * TileSide);
            for (var z = 0; z < TileSide && top + z < Samples; z++)
            for (var x = 0; x < TileSide && left + x < Samples; x++)
                offsets[(top + z) * Samples + left + x] = units[z * TileSide + x] / UnitsPerMetre;
        }
        return FromOffsets(HeightmapGenerator.Resample(offsets, Samples, samples), samples);
    }

    /// <summary>The same shape in the same place for a terrain of another size around the same middle; what falls outside is lost.</summary>
    internal TerrainSculpt Moved(float size, int samples, float newSize)
    {
        var field = Heightfield.FromNormalized(new float[Samples * Samples], Samples, size, 0);
        field.Sculpt = this;
        var offsets = new float[samples * samples];
        var (cell, half) = (newSize / (samples - 1), newSize / 2);
        for (var z = 0; z < samples; z++)
        for (var x = 0; x < samples; x++)
        {
            var (wx, wz) = (x * cell - half, z * cell - half);
            if (MathF.Max(MathF.Abs(wx), MathF.Abs(wz)) <= size / 2) offsets[z * samples + x] = field.GetHeight(wx, wz);
        }
        return FromOffsets(offsets, samples);
    }

    /// <summary>What turns one ground into another. Past the edge of <paramref name="wanted"/> its edge goes on.</summary>
    internal static TerrainSculpt Between(Heightfield ground, Heightfield wanted)
    {
        var offsets = new float[ground.Samples * ground.Samples];
        for (var z = 0; z < ground.Samples; z++)
        for (var x = 0; x < ground.Samples; x++)
            offsets[z * ground.Samples + x] = wanted.GetHeight(ground.Origin.X + x * ground.CellSize, ground.Origin.Y + z * ground.CellSize) - ground[x, z];
        return FromOffsets(offsets, ground.Samples);
    }

    /// <summary>From one difference in metres for every sample.</summary>
    internal static TerrainSculpt FromOffsets(ReadOnlySpan<float> offsets, int samples)
    {
        var sculpt = new TerrainSculpt(samples);
        var side = sculpt.TilesPerSide;
        var changes = new List<(int, int[]?)>();
        for (var tile = 0; tile < side * side; tile++)
        {
            var units = new int[TileSide * TileSide];
            var (left, top) = (tile % side * TileSide, tile / side * TileSide);
            for (var z = 0; z < TileSide && top + z < samples; z++)
            for (var x = 0; x < TileSide && left + x < samples; x++)
                units[z * TileSide + x] = ToUnits(offsets[(top + z) * samples + left + x]);
            changes.Add((tile, units));
        }
        return sculpt.With(changes);
    }

    internal static int ToUnits(float metres) => (int)MathF.Round(Math.Clamp(metres, -MaxOffset, MaxOffset) * UnitsPerMetre);

    /// <summary>Holds its numbers, its text or both; each is made from the other when somebody asks.</summary>
    private sealed class Tile
    {
        private int[]? _units;
        private string? _json;

        public Tile(int[] units) => _units = units;
        public Tile(string json) => _json = json;

        public int[] Units => _units ??= Decode(_json.AsSpan(1, _json!.Length - 2));
        public string Json => _json ??= $"\"{Encode(_units!)}\"";

        public bool SameText(Tile other) => _json is { } mine && other._json is { } theirs ? mine == theirs : Units.AsSpan().SequenceEqual(other.Units);
    }

    /// <summary>Each value less what its neighbours suggest, split into byte planes, deflated: a stroke's smooth ground takes about a byte per sample.</summary>
    internal static string Encode(int[] units)
    {
        const int count = TileSide * TileSide;
        var planes = new byte[count * 4];
        for (var i = 0; i < count; i++)
        {
            var difference = units[i] - Predict(units, i);
            var folded = (uint)((difference << 1) ^ (difference >> 31));
            for (var plane = 0; plane < 4; plane++) planes[plane * count + i] = (byte)(folded >> (plane * 8));
        }
        using var packed = new MemoryStream();
        using (var deflate = new DeflateStream(packed, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write(planes);
        return Base64Url.EncodeToString(packed.GetBuffer().AsSpan(0, (int)packed.Length));
    }

    internal static int[] Decode(ReadOnlySpan<char> text)
    {
        const int count = TileSide * TileSide;
        var planes = new byte[count * 4];
        try
        {
            using var inflate = new DeflateStream(new MemoryStream(Base64Url.DecodeFromChars(text)), CompressionMode.Decompress);
            inflate.ReadExactly(planes);
        }
        catch (Exception e) when (e is FormatException or EndOfStreamException or InvalidDataException)
        {
            throw new InvalidDataException("A tile of the terrain's sculpted heights is damaged.", e);
        }
        var units = new int[count];
        for (var i = 0; i < count; i++)
        {
            var folded = 0u;
            for (var plane = 0; plane < 4; plane++) folded |= (uint)planes[plane * count + i] << (plane * 8);
            units[i] = Predict(units, i) + ((int)(folded >> 1) ^ -(int)(folded & 1));
        }
        return units;
    }

    private static int Predict(int[] units, int i)
    {
        var (x, z) = (i % TileSide, i / TileSide);
        var left = x > 0 ? units[i - 1] : 0;
        var above = z > 0 ? units[i - TileSide] : 0;
        return x == 0 ? above : z == 0 ? left : left + above - units[i - TileSide - 1];
    }
}

/// <summary>Writes the samples per side and the text of each changed tile under its number.</summary>
internal sealed class TerrainSculptConverter : JsonConverter<TerrainSculpt>
{
    public override TerrainSculpt Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        try
        {
            var root = document.RootElement;
            return TerrainSculpt.FromText(root.GetProperty("samples").GetInt32(), root.GetProperty("tiles").EnumerateObject()
                .Select(tile => (int.Parse(tile.Name, CultureInfo.InvariantCulture), tile.Value.GetString() ?? "")));
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException or OverflowException or InvalidDataException)
        {
            throw new JsonException($"The terrain's sculpted heights cannot be read: {e.Message}", e);
        }
    }

    public override void Write(Utf8JsonWriter writer, TerrainSculpt value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("samples", value.Samples);
        writer.WriteStartObject("tiles");
        foreach (var tile in value.Touched)
        {
            writer.WritePropertyName(tile.ToString(CultureInfo.InvariantCulture));
            writer.WriteRawValue(value.Json(tile)!, skipInputValidation: true);
        }
        writer.WriteEndObject();
        writer.WriteEndObject();
    }
}
