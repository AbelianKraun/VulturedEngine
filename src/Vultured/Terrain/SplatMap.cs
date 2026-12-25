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
/// <param name="Layer">Layer of the terrain, from 0.</param>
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
/// Weights of up to sixteen material layers over the terrain, no GPU state. Layer weights always sum to 1: painting one
/// layer takes weight from the others in proportion. A texel holds at most <see cref="MaxPerTexel"/> layers, so shading a
/// point costs the same however many layers the terrain has; painting one more gives up the weakest.
/// </summary>
public sealed class SplatMap
{
    /// <summary>Layers one terrain can have.</summary>
    public const int MaxLayers = 16;
    /// <summary>Layers one texel can mix.</summary>
    public const int MaxPerTexel = 4;
    /// <summary>Texels along each side of a patch, the square of ground that lists which layers it holds.</summary>
    public const int PatchSize = 8;

    private readonly float[] _weights;
    private readonly byte[] _texels;
    private readonly ushort[] _present;
    private readonly ushort[] _patches;
    private readonly double[] _sums;
    private TexelRect _dirty;

    /// <summary>What painted the map, so that ground whose shape changes can be painted again as a fresh map would be.</summary>
    private SplatRule[]? _rules;
    private int _fallback;
    private Heightfield? _field;
    /// <summary>What <see cref="Follow"/> painted for the last state of the ground, so that heights and cover that changed together cost once.</summary>
    private readonly List<TexelRect> _followed = [];
    private int _followedVersion = -1;
    private readonly List<LandscapeBrush> _strokes = [];

    public int Resolution { get; }
    public int LayerCount { get; }

    /// <summary>World X and Z of the map's minimum corner.</summary>
    public Vector2 Origin { get; }

    /// <summary>Side length in world units.</summary>
    public float WorldSize { get; }

    /// <summary>RGBA images the weights take, four layers each.</summary>
    public int SliceCount => (LayerCount + 3) / 4;

    /// <summary>
    /// The weights of layers 4 * <paramref name="slice"/> to 4 * <paramref name="slice"/> + 3 as the GPU holds them:
    /// row-major RGBA, 0 to 255. The bytes of all slices sum to 255 in every texel.
    /// </summary>
    public ReadOnlySpan<byte> Slice(int slice)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slice);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slice, SliceCount);
        return _texels.AsSpan(slice * Resolution * Resolution * 4, Resolution * Resolution * 4);
    }

    /// <summary>Every slice, one after the other.</summary>
    internal ReadOnlySpan<byte> Texels => _texels;

    /// <summary>Patches along each side.</summary>
    public int PatchesPerSide => (Resolution + PatchSize - 1) / PatchSize;

    /// <summary>One bit for each layer with weight in or right next to a patch, row-major.</summary>
    internal ReadOnlySpan<ushort> Patches => _patches;

    /// <summary>Starts with every texel fully on layer 0.</summary>
    public SplatMap(int resolution, Vector2 origin, float worldSize, int layerCount = 4)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(resolution, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(worldSize, 0f);
        ArgumentOutOfRangeException.ThrowIfLessThan(layerCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(layerCount, MaxLayers);
        Resolution = resolution;
        LayerCount = layerCount;
        Origin = origin;
        WorldSize = worldSize;
        var texels = resolution * resolution;
        _weights = new float[texels * layerCount];
        _texels = new byte[texels * 4 * SliceCount];
        _present = new ushort[texels];
        _patches = new ushort[PatchesPerSide * PatchesPerSide];
        _sums = new double[layerCount];
        Fill(0);
    }

    /// <summary>Weights of the layers at a world position, bilinearly filtered like the GPU does.</summary>
    public LayerWeights Sample(float x, float z)
    {
        var (i00, i10, i01, i11, fx, fy) = Corners(x, z);
        var weights = new LayerWeights();
        for (var l = 0; l < LayerCount; l++)
            weights[l] = Bilinear(_weights[i00 + l], _weights[i10 + l], _weights[i01 + l], _weights[i11 + l], fx, fy);
        return weights;
    }

    /// <summary>Weight of one layer at a world position; 0 for a layer the terrain does not have.</summary>
    public float Sample(int layer, float x, float z)
    {
        if ((uint)layer >= (uint)LayerCount) return 0;
        var (i00, i10, i01, i11, fx, fy) = Corners(x, z);
        return Bilinear(_weights[i00 + layer], _weights[i10 + layer], _weights[i01 + layer], _weights[i11 + layer], fx, fy);
    }

    private (int I00, int I10, int I01, int I11, float Fx, float Fy) Corners(float x, float z)
    {
        var u = Math.Clamp((x - Origin.X) / WorldSize * Resolution - 0.5f, 0f, Resolution - 1);
        var v = Math.Clamp((z - Origin.Y) / WorldSize * Resolution - 0.5f, 0f, Resolution - 1);
        int x0 = Math.Min((int)u, Resolution - 2), y0 = Math.Min((int)v, Resolution - 2);
        var first = (y0 * Resolution + x0) * LayerCount;
        return (first, first + LayerCount, first + Resolution * LayerCount, first + (Resolution + 1) * LayerCount, u - x0, v - y0);
    }

    private static float Bilinear(float w00, float w10, float w01, float w11, float fx, float fy) =>
        float.Lerp(float.Lerp(w00, w10, fx), float.Lerp(w01, w11, fx), fy);

    /// <summary>The exact weights of one texel.</summary>
    public LayerWeights Weights(int x, int y)
    {
        var weights = new LayerWeights();
        _weights.AsSpan((y * Resolution + x) * LayerCount, LayerCount).CopyTo(weights);
        return weights;
    }

    /// <summary>Share of the map a layer covers, from 0 to 1. The shares of all layers sum to 1.</summary>
    public float Coverage(int layer)
    {
        ValidateLayer(layer);
        return (float)Math.Clamp(_sums[layer] / (Resolution * Resolution), 0, 1);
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
        (_rules, _fallback) = (null, layer);
        _strokes.Clear();
        Array.Clear(_weights);
        for (var i = 0; i < Resolution * Resolution; i++) _weights[i * LayerCount + layer] = 1f;
        ReplaceAll();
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
        var stroke = new LandscapeBrush(layer, center, radius, Math.Min(strength, 1f), Math.Clamp(falloff, 0f, 1f));
        if (_field is { } field && AnyCover(field))
        {
            // The edit layers go over the stroke, so the ground under it is painted again from the start.
            _strokes.Add(stroke);
            var reach = TexelsOf(center - new Vector2(radius) - Origin, center + new Vector2(radius) - Origin);
            Repaint(field, reach);
            return reach;
        }
        var changed = Paint(stroke, new(0, 0, Resolution, Resolution));
        if (changed.IsEmpty) return default;
        _strokes.Add(stroke);
        Requantize(changed);
        _dirty = _dirty.Union(changed);
        return changed;
    }

    private static bool AnyCover(Heightfield field)
    {
        foreach (var edit in field.Edits)
            if (edit.Covers) return true;
        return false;
    }

    /// <summary>Paints one stroke inside a rectangle of texels, without keeping it or its bytes.</summary>
    internal TexelRect Paint(LandscapeBrush stroke, TexelRect clip)
    {
        var (layer, center, radius, strength, falloff) = stroke;
        var texel = WorldSize / Resolution;
        var min = (center - new Vector2(radius) - Origin) / texel;
        var max = (center + new Vector2(radius) - Origin) / texel;
        int x0 = (int)Math.Clamp(MathF.Floor(min.X), clip.X, clip.X + clip.Width);
        int y0 = (int)Math.Clamp(MathF.Floor(min.Y), clip.Y, clip.Y + clip.Height);
        int x1 = (int)Math.Clamp(MathF.Ceiling(max.X), clip.X, clip.X + clip.Width) - 1;
        int y1 = (int)Math.Clamp(MathF.Ceiling(max.Y), clip.Y, clip.Y + clip.Height) - 1;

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
            if (!Paint(layer, x, y, amount)) continue;
            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x);
            bottom = Math.Max(bottom, y);
        }

        return right < left ? default : new TexelRect(left, top, right - left + 1, bottom - top + 1);
    }

    private bool Paint(int layer, int x, int y, float amount)
    {
        var i = (y * Resolution + x) * LayerCount;
        if (amount <= 0f || _weights[i + layer] == 1f) return false;
        var texelWeights = _weights.AsSpan(i, LayerCount);
        Count(texelWeights, -1);
        for (var l = 0; l < texelWeights.Length; l++)
            texelWeights[l] = l == layer ? texelWeights[l] + amount * (1f - texelWeights[l]) : texelWeights[l] * (1f - amount);
        Limit(texelWeights, keep: layer);
        Count(texelWeights, 1);
        return true;
    }

    /// <summary>Moves each texel of a rectangle towards a layer by its own amount, row by row, without keeping it or its bytes.</summary>
    internal void Paint(int layer, TexelRect texels, ReadOnlySpan<float> amounts)
    {
        for (var y = 0; y < texels.Height; y++)
        for (var x = 0; x < texels.Width; x++)
            Paint(layer, texels.X + x, texels.Y + y, amounts[y * texels.Width + x]);
    }

    /// <summary>
    /// Replaces the whole map from rules on height and slope. Each texel's weights are the rules' claims,
    /// normalised; a texel nobody claims goes to <paramref name="fallbackLayer"/>.
    /// </summary>
    public void AutoPaint(Heightfield field, ReadOnlySpan<SplatRule> rules, int fallbackLayer = 0)
    {
        ValidateLayer(fallbackLayer);
        (_rules, _fallback, _field) = (rules.ToArray(), fallbackLayer, field);
        _strokes.Clear();
        AutoPaint(field, _rules, fallbackLayer, new(0, 0, Resolution, Resolution));
        foreach (var edit in field.Edits) edit.Paint(this, new(0, 0, Resolution, Resolution));
        ReplaceAll();
    }

    /// <summary>
    /// Paints the ground around changed heights again: the rules of the last <see cref="AutoPaint"/>, the strokes since and the
    /// terrain's edit layers. A map that no rules painted stays as it is, unless the layers paint it.
    /// </summary>
    /// <param name="cover">The edit layers paint differently there, whatever the heights do.</param>
    internal void Follow(Heightfield field, TexelRect samples, bool cover = false)
    {
        _field = field;
        if (_rules is null && !cover || samples.IsEmpty) return;
        // The slope looks two cells away, and sheltered snow as far as Shelter.
        var margin = new Vector2(Shelter(field) + field.CellSize);
        var min = new Vector2(samples.X, samples.Y) * field.CellSize - margin;
        var max = new Vector2(samples.X + samples.Width - 1, samples.Y + samples.Height - 1) * field.CellSize + margin;
        var rect = TexelsOf(min, max);
        if (_followedVersion != field.HeightsVersion) _followed.Clear();
        _followedVersion = field.HeightsVersion;
        if (rect.IsEmpty || _followed.Exists(done => done.Union(rect) == done)) return;
        _followed.Add(rect);
        Repaint(field, rect);
    }

    /// <summary>The texels around a rectangle, in metres from <see cref="Origin"/>.</summary>
    private TexelRect TexelsOf(Vector2 min, Vector2 max)
    {
        var texel = WorldSize / Resolution;
        int x0 = (int)MathF.Floor(min.X / texel), y0 = (int)MathF.Floor(min.Y / texel);
        return new TexelRect(x0, y0, (int)MathF.Ceiling(max.X / texel) - x0 + 1, (int)MathF.Ceiling(max.Y / texel) - y0 + 1).Clamp(Resolution, Resolution);
    }

    private void Repaint(Heightfield field, TexelRect rect)
    {
        if (rect.IsEmpty) return;
        Count(rect, -1);
        AutoPaint(field, _rules ?? [], _fallback, rect);
        Count(rect, 1);
        foreach (var stroke in _strokes) Paint(stroke, rect);
        foreach (var edit in field.Edits) edit.Paint(this, rect);
        Requantize(rect);
        _dirty = _dirty.Union(rect);
    }

    private void Count(TexelRect rect, int sign)
    {
        for (var y = rect.Y; y < rect.Y + rect.Height; y++)
        for (var x = rect.X; x < rect.X + rect.Width; x++)
            Count(_weights.AsSpan((y * Resolution + x) * LayerCount, LayerCount), sign);
    }

    /// <summary>How far around a place the ground decides whether snow lies sheltered there.</summary>
    private static float Shelter(Heightfield field) => Math.Max(field.CellSize * 2, field.WorldSize * 0.006f);

    /// <summary>Does the rows of a rectangle, on several threads when there are enough of them. A row must not touch another.</summary>
    private static void EachRow(TexelRect rect, Action<int> row)
    {
        if (OperatingSystem.IsBrowser() || rect.Width * rect.Height < 4096)
            for (var y = rect.Y; y < rect.Y + rect.Height; y++) row(y);
        else Parallel.For(rect.Y, rect.Y + rect.Height, row);
    }

    private void AutoPaint(Heightfield field, SplatRule[] rules, int fallbackLayer, TexelRect rect)
    {
        foreach (var rule in rules) ValidateLayer(rule.Layer);
        EachRow(rect, y => AutoPaint(field, rules, fallbackLayer, rect, y));
    }

    private void AutoPaint(Heightfield field, SplatRule[] rules, int fallbackLayer, TexelRect rect, int y)
    {
        var texel = WorldSize / Resolution;
        Span<float> claim = stackalloc float[LayerCount];
        var shelter = false;
        foreach (var rule in rules) shelter |= rule.ShelteredSnow;
        var reach = Shelter(field);
        for (var x = rect.X; x < rect.X + rect.Width; x++)
        {
            if (rules.Length == 0)
            {
                for (var l = 0; l < LayerCount; l++) _weights[(y * Resolution + x) * LayerCount + l] = l == fallbackLayer ? 1f : 0f;
                continue;
            }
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
                var h = height + jitter * (rule.Noise + rule.HeightNoise);
                if (rule.ShelteredSnow) h += hollow * rule.HeightBlend * 3f;
                var s = slope + jitter * rule.Noise;
                if (rule.ShelteredSnow) s = Math.Clamp(s - hollow * 22f, 0f, 90f);
                var heightWindow = Window(h, rule.MinHeight, rule.MaxHeight, rule.HeightBlend);
                var slopeWindow = Window(s, rule.MinSlopeDegrees, rule.MaxSlopeDegrees, rule.SlopeBlend);
                claim[rule.Layer] += rule.Weight * heightWindow * slopeWindow;
            }

            var total = 0f;
            foreach (var value in claim) total += value;
            var i = (y * Resolution + x) * LayerCount;
            if (total < 1e-4f)
            {
                for (var l = 0; l < LayerCount; l++) _weights[i + l] = l == fallbackLayer ? 1f : 0f;
                continue;
            }
            for (var l = 0; l < LayerCount; l++) _weights[i + l] = claim[l] / total;
            Limit(_weights.AsSpan(i, LayerCount));
        }
    }

    private void ReplaceAll()
    {
        Array.Clear(_sums);
        for (var i = 0; i < _weights.Length; i += LayerCount) Count(_weights.AsSpan(i, LayerCount), 1);
        _dirty = new TexelRect(0, 0, Resolution, Resolution);
        Requantize(_dirty);
    }

    private void Count(ReadOnlySpan<float> weights, int sign)
    {
        for (var l = 0; l < weights.Length; l++) _sums[l] += sign * weights[l];
    }

    /// <summary>Drops the weakest layers of a texel past <see cref="MaxPerTexel"/> and shares their weight among the rest.</summary>
    /// <param name="keep">A layer that stays however weak it is: the one being painted.</param>
    private static void Limit(Span<float> weights, int keep = -1)
    {
        if (weights.Length <= MaxPerTexel) return;
        var present = 0;
        foreach (var weight in weights)
            if (weight > 0) present++;
        if (present <= MaxPerTexel) return;
        for (; present > MaxPerTexel; present--)
        {
            var weakest = -1;
            for (var l = 0; l < weights.Length; l++)
                if (l != keep && weights[l] > 0 && (weakest < 0 || weights[l] < weights[weakest])) weakest = l;
            weights[weakest] = 0;
        }
        var total = 0f;
        foreach (var weight in weights) total += weight;
        foreach (ref var weight in weights) weight /= total;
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
        Span<float> fraction = stackalloc float[MaxLayers];
        var sum = 0;
        for (var l = 0; l < weights.Length; l++)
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
            for (var l = 1; l < weights.Length; l++)
                if (fraction[l] > fraction[best]) best = l;
            bytes[best]++;
            fraction[best] = -1f;
        }
    }

    private void Requantize(TexelRect rect)
    {
        EachRow(rect, y => Requantize(rect, y));

        var patches = PatchesOf(rect);
        for (var py = patches.Y; py < patches.Y + patches.Height; py++)
        for (var px = patches.X; px < patches.X + patches.Width; px++)
        {
            // Filtering at the patch's edge also reads the texels just outside it.
            var reach = new TexelRect(px * PatchSize - 1, py * PatchSize - 1, PatchSize + 2, PatchSize + 2).Clamp(Resolution, Resolution);
            var present = 0;
            for (var y = reach.Y; y < reach.Y + reach.Height; y++)
                foreach (var texel in _present.AsSpan(y * Resolution + reach.X, reach.Width)) present |= texel;
            _patches[py * PatchesPerSide + px] = (ushort)present;
        }
    }

    private void Requantize(TexelRect rect, int y)
    {
        Span<byte> bytes = stackalloc byte[MaxLayers];
        for (var x = rect.X; x < rect.X + rect.Width; x++)
        {
            var texel = y * Resolution + x;
            Quantize(_weights.AsSpan(texel * LayerCount, LayerCount), bytes);
            var present = 0;
            for (var l = 0; l < LayerCount; l++)
            {
                _texels[((l >> 2) * Resolution * Resolution + texel) * 4 + (l & 3)] = bytes[l];
                if (bytes[l] > 0) present |= 1 << l;
            }
            _present[texel] = (ushort)present;
        }
    }

    /// <summary>The patches whose layers can change with the texels of <paramref name="rect"/>.</summary>
    internal TexelRect PatchesOf(TexelRect rect)
    {
        if (rect.IsEmpty) return default;
        int x0 = Math.Max(rect.X - 1, 0) / PatchSize, y0 = Math.Max(rect.Y - 1, 0) / PatchSize;
        int x1 = Math.Min(rect.X + rect.Width, Resolution - 1) / PatchSize, y1 = Math.Min(rect.Y + rect.Height, Resolution - 1) / PatchSize;
        return new(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }

    private void ValidateLayer(int layer)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(layer);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(layer, LayerCount);
    }
}
