using System.Numerics;

namespace Vultured;

/// <summary>A rectangle of texels: top-left corner and size.</summary>
public readonly record struct TexelRect(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>Intersects this rectangle with a texture whose top-left corner is (0, 0).</summary>
    internal TexelRect Clamp(int width, int height)
    {
        if (IsEmpty) return default;
        var x0 = Math.Clamp(X, 0, width);
        var y0 = Math.Clamp(Y, 0, height);
        var x1 = (int)Math.Clamp((long)X + Width, 0, width);
        var y1 = (int)Math.Clamp((long)Y + Height, 0, height);
        return x0 < x1 && y0 < y1 ? new TexelRect(x0, y0, x1 - x0, y1 - y0) : default;
    }

    public TexelRect Union(TexelRect other)
    {
        if (IsEmpty) return other;
        if (other.IsEmpty) return this;
        var x0 = Math.Min(X, other.X);
        var y0 = Math.Min(Y, other.Y);
        return new TexelRect(x0, y0, Math.Max(X + Width, other.X + other.Width) - x0, Math.Max(Y + Height, other.Y + other.Height) - y0);
    }
}

/// <summary>
/// Auto-paint rule: a layer wants to cover ground whose height and slope fall in a range. Outside the
/// range its claim fades out over the blend distances.
/// </summary>
/// <param name="Layer">Splat layer, 0 to <see cref="SplatMap.LayerCount"/> - 1.</param>
/// <param name="MinSlopeDegrees">Slope is the angle between the ground and the horizontal.</param>
/// <param name="HeightBlend">World units over which the height range fades out.</param>
/// <param name="SlopeBlend">Degrees over which the slope range fades out.</param>
/// <param name="Weight">Strength of the claim against other rules.</param>
/// <param name="ShelteredSnow">Retain more snow in hollows and less on convex ridges.</param>
/// <param name="HeightNoise">Additional variation in the height thresholds, in metres.</param>
/// <param name="Noise">Random shift of the height (world units) and slope (degrees) limits, so borders wander.</param>
public readonly record struct SplatRule(
    int Layer, float MinHeight = float.NegativeInfinity, float MaxHeight = float.PositiveInfinity,
    float MinSlopeDegrees = 0f, float MaxSlopeDegrees = 90f,
    float HeightBlend = 4f, float SlopeBlend = 6f, float Weight = 1f, float Noise = 0f, bool ShelteredSnow = false, float HeightNoise = 0f)
{
    internal static SplatRule[] Alpine(float snowLine, float snowSlope, float heightRange)
    {
        var band = Math.Max(1f, heightRange * 0.04f);
        return
        [
            new(0, MaxHeight: snowLine - band * 1.6f, MaxSlopeDegrees: 23, HeightBlend: band * 2, SlopeBlend: 13, Noise: 2),
            new(1, MinSlopeDegrees: 12, MaxSlopeDegrees: 45, SlopeBlend: 11, Weight: 0.95f, Noise: 3),
            new(2, MinSlopeDegrees: 22, SlopeBlend: 15, Weight: 1.2f, Noise: 3),
            new(2, MinHeight: snowLine - band, HeightBlend: band, Weight: 0.75f),
            new(3, MinHeight: snowLine, MaxSlopeDegrees: snowSlope, HeightBlend: band, SlopeBlend: 5,
                Weight: 3.4f, ShelteredSnow: true, HeightNoise: band * 0.9f),
        ];
    }
}

/// <summary>
/// Weights of up to four material layers over the terrain, one RGBA texel per sample, no GPU state.
/// Layer weights always sum to 1: painting one layer takes weight from the others in proportion.
/// The bytes <see cref="Rgba"/> are what the GPU texture holds; they too always sum to 255.
/// </summary>
public sealed class SplatMap
{
    public const int LayerCount = 4;

    private readonly float[] _weights;
    private readonly byte[] _rgba;
    private TexelRect _dirty;

    public int Resolution { get; }

    /// <summary>World X and Z of the map's minimum corner.</summary>
    public Vector2 Origin { get; }

    /// <summary>Side length in world units.</summary>
    public float WorldSize { get; }

    /// <summary>Texel data, row-major, R G B A = weights of layers 0..3, each 0..255.</summary>
    public ReadOnlySpan<byte> Rgba => _rgba;

    /// <summary>Starts with every texel fully on layer 0.</summary>
    public SplatMap(int resolution, Vector2 origin, float worldSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(resolution, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(worldSize, 0f);
        Resolution = resolution;
        Origin = origin;
        WorldSize = worldSize;
        _weights = new float[resolution * resolution * LayerCount];
        _rgba = new byte[resolution * resolution * 4];
        for (var i = 0; i < resolution * resolution; i++) _weights[i * LayerCount] = 1f;
        Requantize(new TexelRect(0, 0, resolution, resolution));
        _dirty = new TexelRect(0, 0, resolution, resolution);
    }

    /// <summary>Weights of the four layers at a world position, bilinearly filtered like the GPU does.</summary>
    public Vector4 Sample(float x, float z)
    {
        var u = Math.Clamp((x - Origin.X) / WorldSize * Resolution - 0.5f, 0f, Resolution - 1);
        var v = Math.Clamp((z - Origin.Y) / WorldSize * Resolution - 0.5f, 0f, Resolution - 1);
        int x0 = Math.Min((int)u, Resolution - 2), y0 = Math.Min((int)v, Resolution - 2);
        float fx = u - x0, fy = v - y0;
        var top = Vector4.Lerp(Weights(x0, y0), Weights(x0 + 1, y0), fx);
        var bottom = Vector4.Lerp(Weights(x0, y0 + 1), Weights(x0 + 1, y0 + 1), fx);
        return Vector4.Lerp(top, bottom, fy);
    }

    /// <summary>The exact weights of one texel.</summary>
    public Vector4 Weights(int x, int y)
    {
        var i = (y * Resolution + x) * LayerCount;
        return new Vector4(_weights[i], _weights[i + 1], _weights[i + 2], _weights[i + 3]);
    }

    /// <summary>Takes the texels changed since the last call, or an empty rectangle.</summary>
    public TexelRect TakeDirty()
    {
        var dirty = _dirty;
        _dirty = default;
        return dirty;
    }

    /// <summary>Gives every texel to one layer.</summary>
    public void Fill(int layer)
    {
        ValidateLayer(layer);
        Array.Clear(_weights);
        for (var i = 0; i < Resolution * Resolution; i++) _weights[i * LayerCount + layer] = 1f;
        var all = new TexelRect(0, 0, Resolution, Resolution);
        Requantize(all);
        _dirty = all;
    }

    /// <summary>
    /// Paints a layer onto the texels within <paramref name="radius"/> of a world position. Each texel moves
    /// towards the layer by strength times the brush profile, and the other layers shrink to make room.
    /// </summary>
    /// <param name="strength">0 to 1: how far a texel at full brush intensity moves towards the layer.</param>
    /// <param name="falloff">0 for a hard edge, 1 for a profile that fades from the centre to the rim.</param>
    /// <returns>The texels that changed.</returns>
    public TexelRect Paint(int layer, Vector2 center, float radius, float strength, float falloff)
    {
        ValidateLayer(layer);
        if (radius <= 0 || strength <= 0) return default;
        strength = Math.Min(strength, 1f);
        falloff = Math.Clamp(falloff, 0f, 1f);

        var texel = WorldSize / Resolution;
        var min = (center - new Vector2(radius) - Origin) / texel;
        var max = (center + new Vector2(radius) - Origin) / texel;
        int x0 = (int)Math.Clamp(MathF.Floor(min.X), 0f, Resolution);
        int y0 = (int)Math.Clamp(MathF.Floor(min.Y), 0f, Resolution);
        int x1 = (int)Math.Clamp(MathF.Ceiling(max.X), 0f, Resolution) - 1;
        int y1 = (int)Math.Clamp(MathF.Ceiling(max.Y), 0f, Resolution) - 1;

        var inner = radius * (1f - falloff);
        int left = Resolution, top = Resolution, right = -1, bottom = -1;
        for (var y = y0; y <= y1; y++)
        for (var x = x0; x <= x1; x++)
        {
            var position = Origin + new Vector2(x + 0.5f, y + 0.5f) * texel;
            var distance = Vector2.Distance(position, center);
            if (distance >= radius) continue;

            var profile = distance <= inner ? 1f : 1f - SmoothStep(inner, radius, distance);
            var amount = strength * profile;
            var i = (y * Resolution + x) * LayerCount;
            if (amount <= 0f || _weights[i + layer] == 1f) continue;
            for (var l = 0; l < LayerCount; l++)
                _weights[i + l] = l == layer ? _weights[i + l] + amount * (1f - _weights[i + l]) : _weights[i + l] * (1f - amount);
            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x);
            bottom = Math.Max(bottom, y);
        }

        if (right < left) return default;
        var changed = new TexelRect(left, top, right - left + 1, bottom - top + 1);
        Requantize(changed);
        _dirty = _dirty.Union(changed);
        return changed;
    }

    /// <summary>
    /// Replaces the whole map from rules on height and slope. Each texel's weights are the rules' claims,
    /// normalised; a texel nobody claims goes to <paramref name="fallbackLayer"/>.
    /// </summary>
    public void AutoPaint(Heightfield field, ReadOnlySpan<SplatRule> rules, int fallbackLayer = 0)
    {
        ValidateLayer(fallbackLayer);
        var texel = WorldSize / Resolution;
        Span<float> claim = stackalloc float[LayerCount];
        var shelter = false;
        foreach (var rule in rules) shelter |= rule.ShelteredSnow;
        var reach = Math.Max(field.CellSize * 2, field.WorldSize * 0.006f);
        for (var y = 0; y < Resolution; y++)
        for (var x = 0; x < Resolution; x++)
        {
            float wx = Origin.X + (x + 0.5f) * texel, wz = Origin.Y + (y + 0.5f) * texel;
            var height = field.GetHeight(wx, wz);
            var slope = field.GetSlope(wx, wz) * (180f / MathF.PI);
            // Low-frequency noise, shared by all rules so borders wander together.
            var jitter = HeightmapGenerator.GradientNoise(new Vector2(wx, wz) * 0.04f, 91);

            var hollow = 0f;
            if (shelter)
            {
                var surround = (field.GetHeight(wx - reach, wz) + field.GetHeight(wx + reach, wz)
                    + field.GetHeight(wx, wz - reach) + field.GetHeight(wx, wz + reach)) * 0.25f;
                hollow = Math.Clamp((surround - height) / reach, -0.75f, 0.75f);
            }

            claim.Clear();
            foreach (var rule in rules)
            {
                ValidateLayer(rule.Layer);
                var h = height + jitter * (rule.Noise + rule.HeightNoise);
                if (rule.ShelteredSnow) h += hollow * rule.HeightBlend * 3f;
                var s = slope + jitter * rule.Noise;
                if (rule.ShelteredSnow) s = Math.Clamp(s - hollow * 22f, 0f, 90f);
                var heightWindow = Window(h, rule.MinHeight, rule.MaxHeight, rule.HeightBlend);
                var slopeWindow = Window(s, rule.MinSlopeDegrees, rule.MaxSlopeDegrees, rule.SlopeBlend);
                claim[rule.Layer] += rule.Weight * heightWindow * slopeWindow;
            }

            var total = claim[0] + claim[1] + claim[2] + claim[3];
            var i = (y * Resolution + x) * LayerCount;
            if (total < 1e-4f)
            {
                for (var l = 0; l < LayerCount; l++) _weights[i + l] = l == fallbackLayer ? 1f : 0f;
                continue;
            }
            for (var l = 0; l < LayerCount; l++) _weights[i + l] = claim[l] / total;
        }
        var all = new TexelRect(0, 0, Resolution, Resolution);
        Requantize(all);
        _dirty = all;
    }

    /// <summary>1 inside [min, max], fading to 0 over <paramref name="blend"/> outside it.</summary>
    private static float Window(float value, float min, float max, float blend)
    {
        var lower = float.IsNegativeInfinity(min) ? 1f : SmoothStep(min - blend, min, value);
        var upper = float.IsPositiveInfinity(max) ? 1f : 1f - SmoothStep(max, max + blend, value);
        return lower * upper;
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / MathF.Max(edge1 - edge0, 1e-6f), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>Rounds weights to bytes that sum to exactly 255, giving the remainder to the largest fractions.</summary>
    internal static void Quantize(ReadOnlySpan<float> weights, Span<byte> bytes)
    {
        Span<float> fraction = stackalloc float[LayerCount];
        var sum = 0;
        for (var l = 0; l < LayerCount; l++)
        {
            var scaled = Math.Max(weights[l], 0f) * 255f;
            var whole = (int)scaled;
            bytes[l] = (byte)whole;
            fraction[l] = scaled - whole;
            sum += whole;
        }
        for (; sum < 255; sum++)
        {
            var best = 0;
            for (var l = 1; l < LayerCount; l++)
                if (fraction[l] > fraction[best]) best = l;
            bytes[best]++;
            fraction[best] = -1f;
        }
    }

    private void Requantize(TexelRect rect)
    {
        for (var y = rect.Y; y < rect.Y + rect.Height; y++)
        for (var x = rect.X; x < rect.X + rect.Width; x++)
        {
            var i = (y * Resolution + x) * LayerCount;
            Quantize(_weights.AsSpan(i, LayerCount), _rgba.AsSpan(i, LayerCount));
        }
    }

    private static void ValidateLayer(int layer)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(layer);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(layer, LayerCount);
    }
}
