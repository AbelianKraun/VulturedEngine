using System.Numerics;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>What a <see cref="TerrainBrush"/> does to the ground.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TerrainBrushMode>))]
public enum TerrainBrushMode
{
    /// <summary>Lifts the ground by <see cref="TerrainBrush.Amount"/> metres.</summary>
    Raise,
    /// <summary>Lowers it by <see cref="TerrainBrush.Amount"/> metres.</summary>
    Lower,
    /// <summary>Evens out bumps smaller than about a quarter of the brush.</summary>
    Smooth,
    /// <summary>Pulls the ground to the height it has in the middle of the brush, or to <see cref="TerrainBrush.Height"/>.</summary>
    Flatten,
    /// <summary>Pulls the ground to <see cref="TerrainBrush.Height"/>.</summary>
    SetHeight,
    /// <summary>Makes a slope from <see cref="TerrainBrush.Center"/> to <see cref="TerrainBrush.End"/>, twice the radius wide.</summary>
    Ramp,
    /// <summary>Adds hills and hollows of up to <see cref="TerrainBrush.Amount"/> metres, <see cref="TerrainBrush.Scale"/> metres apart.</summary>
    Noise,
    /// <summary>Deepens hollows and, less, lifts ridges, as running water does.</summary>
    Sharpen,
    /// <summary>Adds the relief of <see cref="TerrainBrush.Stamp"/>, <see cref="TerrainBrush.Amount"/> metres high, over a square.</summary>
    Stamp,
}

/// <summary>How a brush fades out over its <see cref="TerrainBrush.Falloff"/>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TerrainFalloff>))]
public enum TerrainFalloff
{
    /// <summary>Level in the middle and at the rim.</summary>
    Smooth,
    /// <summary>A straight slope: a cone.</summary>
    Linear,
    /// <summary>Round on top and steep at the rim.</summary>
    Dome,
    /// <summary>Pointed in the middle and level at the rim.</summary>
    Peak,
}

/// <summary>A square relief image, 0 to 1, that a brush presses into the ground.</summary>
public sealed class TerrainStamp
{
    private readonly float[] _heights;

    /// <summary>Samples along each side.</summary>
    public int Samples { get; }

    /// <param name="heights">Row-major, from 0 to 1. Copied.</param>
    public TerrainStamp(ReadOnlySpan<float> heights, int samples)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(samples, 2);
        if (heights.Length != samples * samples) throw new ArgumentException($"Expected {samples * samples} heights, got {heights.Length}.");
        foreach (var height in heights)
            if (!float.IsFinite(height)) throw new ArgumentException("The heights of a stamp must be finite.", nameof(heights));
        (_heights, Samples) = (heights.ToArray(), samples);
    }

    /// <summary>Reads a square grey PNG or raw little-endian 16-bit samples.</summary>
    /// <exception cref="InvalidDataException">The file is neither.</exception>
    public static TerrainStamp Read(Stream file)
    {
        using var bytes = new MemoryStream();
        file.CopyTo(bytes);
        var data = bytes.GetBuffer().AsSpan(0, (int)bytes.Length);
        var heights = data.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G'])
            ? HeightmapLoader.DecodePng(data, out var samples) : HeightmapLoader.DecodeRaw16(data, out samples);
        return new(heights, samples);
    }

    /// <summary>The relief at a place in the image, both coordinates from 0 to 1.</summary>
    internal float Sample(float u, float v) => HeightmapGenerator.Bilinear(_heights, Samples, u * (Samples - 1), v * (Samples - 1));
}

/// <summary>One touch of a sculpting brush.</summary>
/// <param name="Center">World X and Z.</param>
/// <param name="Radius">Metres. For a stamp, half the side of its square.</param>
public sealed record TerrainBrush(TerrainBrushMode Mode, Vector2 Center, float Radius)
{
    /// <summary>Share of the effect the middle of the brush gets, from 0 to 1.</summary>
    public float Strength { get; init; } = 1;

    /// <summary>Share of the radius over which the strength fades out: 0 for a hard edge, 1 to fade from the middle.</summary>
    public float Falloff { get; init; } = 1;

    public TerrainFalloff Curve { get; init; }

    /// <summary>Metres that <see cref="TerrainBrushMode.Raise"/>, Lower, Noise and Stamp move the ground at full strength.</summary>
    public float Amount { get; init; } = 1;

    /// <summary>World height that Flatten and SetHeight pull to and a ramp starts from. Null takes the height at <see cref="Center"/>.</summary>
    public float? Height { get; init; }

    /// <summary>World X and Z of a ramp's other end.</summary>
    public Vector2? End { get; init; }

    /// <summary>World height of a ramp's other end. Null takes the height that is there.</summary>
    public float? EndHeight { get; init; }

    /// <summary>Metres between the hills of Noise.</summary>
    public float Scale { get; init; } = 8;

    /// <summary>Picks another pattern of Noise.</summary>
    public int Seed { get; init; }

    public TerrainStamp? Stamp { get; init; }

    /// <summary>Turns a stamp, in degrees.</summary>
    public float Rotation { get; init; }

    internal void Validate()
    {
        if (!Enum.IsDefined(Mode)) throw new ArgumentOutOfRangeException(nameof(Mode));
        if (!Enum.IsDefined(Curve)) throw new ArgumentOutOfRangeException(nameof(Curve));
        Check(Center.X, nameof(Center));
        Check(Center.Y, nameof(Center));
        if (!(Radius is >= 0.01f and <= 10_000)) throw new ArgumentOutOfRangeException(nameof(Radius), "The radius is 0.01 to 10000 metres.");
        if (!(Strength is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(Strength), "The strength is 0 to 1.");
        if (!(Falloff is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(Falloff), "The falloff is 0 to 1.");
        Check(Amount, nameof(Amount));
        Check(Height ?? 0, nameof(Height));
        Check(EndHeight ?? 0, nameof(EndHeight));
        Check(End?.X ?? 0, nameof(End));
        Check(End?.Y ?? 0, nameof(End));
        Check(Rotation, nameof(Rotation));
        if (!(Scale is >= 0.01f and <= 100_000)) throw new ArgumentOutOfRangeException(nameof(Scale), "The scale is 0.01 to 100000 metres.");
        if (Mode == TerrainBrushMode.SetHeight && Height is null) throw new ArgumentException("SetHeight needs a height.");
        if (Mode == TerrainBrushMode.Ramp && End is null) throw new ArgumentException("A ramp needs its other end.");
        if (Mode == TerrainBrushMode.Stamp && Stamp is null) throw new ArgumentException("A stamp brush needs a stamp.");

        static void Check(float value, string name)
        {
            if (!(MathF.Abs(value) <= 100_000)) throw new ArgumentOutOfRangeException(name, $"{name} is -100000 to 100000.");
        }
    }

    /// <summary>The strength at a share of the radius from the middle, before <see cref="Strength"/>.</summary>
    internal float Profile(float distance)
    {
        if (distance >= 1) return 0;
        var inner = 1 - Falloff;
        if (distance <= inner) return 1;
        var t = (1 - distance) / Falloff;
        return Curve switch
        {
            TerrainFalloff.Linear => t,
            TerrainFalloff.Dome => MathF.Sqrt(1 - (1 - t) * (1 - t)),
            TerrainFalloff.Peak => t * t,
            _ => t * t * (3 - 2 * t),
        };
    }

    /// <summary>The samples the brush can reach, clipped to the field.</summary>
    internal TexelRect Reach(Heightfield field)
    {
        var reach = new Vector2(Mode == TerrainBrushMode.Stamp ? Radius * MathF.Sqrt(2) : Radius);
        var end = Mode == TerrainBrushMode.Ramp ? End!.Value : Center;
        return field.SamplesIn(Vector2.Min(Center, end) - reach, Vector2.Max(Center, end) + reach);
    }

    /// <summary>The heights the brush leaves in <paramref name="rect"/>, row-major.</summary>
    internal float[] Shape(Heightfield field, TexelRect rect)
    {
        var heights = field.ReadHeights(rect);
        var start = Height ?? field.GetHeight(Center.X, Center.Y);
        var along = (End ?? Center) - Center;
        var finish = End is { } end ? EndHeight ?? field.GetHeight(end.X, end.Y) : start;
        var smooth = Mode is TerrainBrushMode.Smooth or TerrainBrushMode.Sharpen ? Blur(field, rect) : null;
        var (sin, cos) = MathF.SinCos(Rotation * (MathF.PI / 180));
        for (var z = 0; z < rect.Height; z++)
        for (var x = 0; x < rect.Width; x++)
        {
            var world = field.Origin + new Vector2(rect.X + x, rect.Y + z) * field.CellSize;
            var offset = world - Center;
            var t = 0f;
            float distance;
            if (Mode == TerrainBrushMode.Ramp)
            {
                t = along == Vector2.Zero ? 0 : Math.Clamp(Vector2.Dot(offset, along) / along.LengthSquared(), 0, 1);
                distance = (offset - along * t).Length() / Radius;
            }
            else if (Mode == TerrainBrushMode.Stamp)
            {
                offset = new Vector2(offset.X * cos + offset.Y * sin, offset.Y * cos - offset.X * sin) / Radius;
                distance = MathF.Max(MathF.Abs(offset.X), MathF.Abs(offset.Y));
            }
            else distance = offset.Length() / Radius;
            var weight = Strength * Profile(distance);
            if (weight <= 0) continue;
            var i = z * rect.Width + x;
            var height = heights[i];
            heights[i] = Mode switch
            {
                TerrainBrushMode.Raise => height + Amount * weight,
                TerrainBrushMode.Lower => height - Amount * weight,
                TerrainBrushMode.Smooth => float.Lerp(height, smooth![i], weight),
                TerrainBrushMode.Flatten or TerrainBrushMode.SetHeight => float.Lerp(height, start, weight),
                TerrainBrushMode.Ramp => float.Lerp(height, float.Lerp(start, finish, t), weight),
                TerrainBrushMode.Noise => height + Amount * weight * Hills(world),
                TerrainBrushMode.Sharpen => height + weight * Sharper(height - smooth![i], field.CellSize),
                _ => height + Amount * weight * Stamp!.Sample(offset.X * 0.5f + 0.5f, offset.Y * 0.5f + 0.5f),
            };
        }
        return heights;
    }

    /// <summary>Three octaves of noise, from about -1 to 1.</summary>
    private float Hills(Vector2 world)
    {
        var (sum, size, frequency) = (0f, 1f, 1 / Scale);
        for (var octave = 0; octave < 3; octave++, size *= 0.5f, frequency *= 2) sum += size * HeightmapGenerator.GradientNoise(world * frequency, Seed + octave * 17);
        return Math.Clamp(sum, -1, 1);
    }

    /// <summary>Hollows give way about three times as fast as ridges grow. The limit keeps repeated touches from tearing the ground.</summary>
    private static float Sharper(float detail, float cellSize) => Math.Clamp(detail < 0 ? detail : detail * 0.35f, -cellSize * 0.25f, cellSize * 0.25f);

    /// <summary>The ground without what is smaller than the brush makes: two passes of a tent filter, an eighth of the radius wide.</summary>
    private float[] Blur(Heightfield field, TexelRect rect)
    {
        var reach = (int)Math.Clamp(MathF.Round(Radius / field.CellSize / 8), 1, 8);
        var rows = new float[rect.Width * (rect.Height + 2 * reach)];
        var total = (reach + 1f) * (reach + 1f);
        for (var z = 0; z < rect.Height + 2 * reach; z++)
        {
            var row = field.Heights.Slice(Math.Clamp(rect.Y + z - reach, 0, field.Samples - 1) * field.Samples, field.Samples);
            for (var x = 0; x < rect.Width; x++)
            {
                var sum = 0f;
                for (var k = -reach; k <= reach; k++) sum += (reach + 1 - Math.Abs(k)) * row[Math.Clamp(rect.X + x + k, 0, field.Samples - 1)];
                rows[z * rect.Width + x] = sum / total;
            }
        }
        var smooth = new float[rect.Width * rect.Height];
        for (var z = 0; z < rect.Height; z++)
        for (var x = 0; x < rect.Width; x++)
        {
            var sum = 0f;
            for (var k = 0; k <= 2 * reach; k++) sum += (reach + 1 - Math.Abs(k - reach)) * rows[(z + k) * rect.Width + x];
            smooth[z * rect.Width + x] = sum / total;
        }
        return smooth;
    }
}
