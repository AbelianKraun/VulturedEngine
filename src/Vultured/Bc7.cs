using System.Buffers.Binary;
using System.Numerics;

namespace Vultured;

/// <summary>Controls BC7 endpoint refinement and partition search during cooking.</summary>
public enum Bc7Quality { Fast, Balanced, High }

internal static partial class Bc7
{
    private static ReadOnlySpan<byte> Weights(int bits) => bits switch
    {
        2 => [0, 21, 43, 64],
        3 => [0, 9, 18, 27, 37, 46, 55, 64],
        _ => [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64],
    };

    private static int Expand(int value, int bits) => (value << (8 - bits)) | (value >> (2 * bits - 8));
    private static int Interpolate(int a, int b, int weight) => ((64 - weight) * a + weight * b + 32) >> 6;

    private struct BlockBits(UInt128 value)
    {
        public UInt128 Value = value;
        private int _offset;

        public int Read(int bits)
        {
            var result = (int)((Value >> _offset) & (uint)((1 << bits) - 1));
            _offset += bits;
            return result;
        }

        public void Write(int value, int bits)
        {
            Value |= (UInt128)(uint)value << _offset;
            _offset += bits;
        }
    }

    public static void Decode(ReadOnlySpan<byte> source, Span<byte> rgba)
    {
        var stream = new BlockBits(BinaryPrimitives.ReadUInt128LittleEndian(source));
        var mode = BitOperations.TrailingZeroCount((uint)source[0]);
        if (mode >= 8)
        {
            rgba[..64].Clear();
            return;
        }

        int subsets = mode switch { 0 or 2 => 3, 1 or 3 or 7 => 2, _ => 1 };
        stream.Read(mode + 1);
        int partition = subsets > 1 ? stream.Read(mode == 0 ? 4 : 6) : 0;
        int rotation = mode is 4 or 5 ? stream.Read(2) : 0;
        bool select = mode == 4 && stream.Read(1) != 0;
        int rgbBits = ((ReadOnlySpan<byte>)[4, 6, 5, 7, 5, 7, 7, 5])[mode];
        int alphaBits = ((ReadOnlySpan<byte>)[0, 0, 0, 0, 6, 8, 7, 5])[mode];
        int indexBits = ((ReadOnlySpan<byte>)[3, 3, 2, 2, 2, 2, 4, 2])[mode];
        int secondaryBits = mode == 4 ? 3 : mode == 5 ? 2 : 0;
        bool hasP = mode is 0 or 1 or 3 or 6 or 7;
        Span<int> endpoints = stackalloc int[24];
        int count = 2 * subsets;
        for (int c = 0; c < 4; c++)
        for (int e = 0; e < count; e++)
            endpoints[e * 4 + c] = stream.Read(c == 3 ? alphaBits : rgbBits);

        int p = 0;
        for (int e = 0; e < count; e++)
        {
            if (hasP && (mode != 1 || e % 2 == 0)) p = stream.Read(1);
            for (int c = 0; c < 4; c++)
            {
                int bits = c == 3 ? alphaBits : rgbBits;
                ref int endpoint = ref endpoints[e * 4 + c];
                endpoint = bits == 0 ? 255 : hasP ? Expand(endpoint * 2 + p, bits + 1) : Expand(endpoint, bits);
            }
        }

        Span<byte> primary = stackalloc byte[16];
        Span<byte> secondary = stackalloc byte[16];
        for (int i = 0; i < 16; i++)
            primary[i] = Weights(indexBits)[stream.Read(indexBits - (i == Anchor(subsets, partition, Subset(subsets, partition, i)) ? 1 : 0))];
        if (secondaryBits != 0)
            for (int i = 0; i < 16; i++)
                secondary[i] = Weights(secondaryBits)[stream.Read(secondaryBits - (i == 0 ? 1 : 0))];

        for (int i = 0; i < 16; i++)
        {
            int e = Subset(subsets, partition, i) * 8;
            for (int c = 0; c < 4; c++)
            {
                bool useSecondary = secondaryBits != 0 && ((c == 3) != select);
                rgba[i * 4 + c] = (byte)Interpolate(endpoints[e + c], endpoints[e + c + 4],
                    useSecondary ? secondary[i] : primary[i]);
            }
            if (rotation != 0)
                (rgba[i * 4 + rotation - 1], rgba[i * 4 + 3]) = (rgba[i * 4 + 3], rgba[i * 4 + rotation - 1]);
        }
    }

    private static int Subset(int subsets, int partition, int texel) => subsets switch
    {
        2 => (Partitions2[partition] >> texel) & 1,
        3 => (int)(Partitions3[partition] >> (texel * 2)) & 3,
        _ => 0,
    };

    private static int Anchor(int subsets, int partition, int subset) => subset switch
    {
        0 => 0,
        1 => subsets == 2 ? Anchors2[partition] : Anchors3Second[partition],
        _ => Anchors3Third[partition],
    };

    private readonly record struct FitResult(Vector4 A, Vector4 B, int Pa, int Pb, float Error);

    public static void Encode(ReadOnlySpan<byte> rgba, Span<byte> output, Bc7Quality quality)
    {
        Span<Vector4> pixels = stackalloc Vector4[16];
        bool opaque = true;
        for (int i = 0; i < 16; i++)
        {
            pixels[i] = new(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]);
            opaque &= rgba[i * 4 + 3] == 255;
        }

        int refinements = (int)quality;
        Span<byte> index = stackalloc byte[16];
        var fit = Fit(pixels, 0xffff, 0, 7, 4, 2, refinements, index, opaque);
        var best = Pack(6, 0, 0, fit, default, index, []);
        float bestError = fit.Error;

        if (!opaque || quality == Bc7Quality.High)
        {
            Span<Vector4> rgb = stackalloc Vector4[16];
            Span<Vector4> alpha = stackalloc Vector4[16];
            Span<byte> alphaIndex = stackalloc byte[16];
            int rotations = quality == Bc7Quality.High ? 4 : 1;
            for (int rotation = 0; rotation < rotations; rotation++)
            {
                for (int i = 0; i < 16; i++)
                {
                    var color = pixels[i];
                    if (rotation != 0)
                        (color[rotation - 1], color.W) = (color.W, color[rotation - 1]);
                    rgb[i] = new(color.X, color.Y, color.Z, 0);
                    alpha[i] = new(0, 0, 0, color.W);
                }
                var rgbFit = Fit(rgb, 0xffff, 0, 7, 2, 0, refinements, index);
                var alphaFit = Fit(alpha, 0xffff, 0, 8, 2, 0, refinements, alphaIndex);
                if (rgbFit.Error + alphaFit.Error >= bestError) continue;
                bestError = rgbFit.Error + alphaFit.Error;
                var combined = rgbFit with
                {
                    A = rgbFit.A with { W = alphaFit.A.W },
                    B = rgbFit.B with { W = alphaFit.B.W },
                };
                best = Pack(5, 0, rotation, combined, default, index, alphaIndex);
            }
        }

        if (opaque && quality != Bc7Quality.Fast && bestError > 0)
        {
            // Search the first eight spatial partitions in Balanced, all 64 in High.
            int partitions = quality == Bc7Quality.High ? 64 : 8;
            for (int i = 0; i < 16; i++) pixels[i].W = 0;
            for (int partition = 0; partition < partitions; partition++)
            {
                int mask = Partitions2[partition];
                var first = Fit(pixels, mask ^ 0xffff, 0, 6, 3, 1, refinements, index);
                if (first.Error >= bestError) continue;
                var second = Fit(pixels, mask, Anchors2[partition], 6, 3, 1, refinements, index);
                if (first.Error + second.Error >= bestError) continue;
                bestError = first.Error + second.Error;
                best = Pack(1, partition, 0, first, second, index, []);
            }
        }
        BinaryPrimitives.WriteUInt128LittleEndian(output, best);
    }

    // pBits: 0 = absent, 1 = shared by both endpoints, 2 = independent endpoints.
    private static FitResult Fit(ReadOnlySpan<Vector4> pixels, int mask, int anchor, int bits, int indexBits,
        int pBits, int refinements, Span<byte> indices, bool opaque = false)
    {
        var mean = Vector4.Zero;
        for (int i = 0; i < 16; i++)
        {
            if ((mask & (1 << i)) == 0) continue;
            mean += pixels[i];
        }
        mean /= BitOperations.PopCount((uint)mask);
        var variance = Vector4.Zero;
        for (int i = 0; i < 16; i++)
        {
            if ((mask & (1 << i)) == 0) continue;
            var centered = pixels[i] - mean;
            variance += centered * centered;
        }
        // Seed the principal direction with the channel of greatest variance. A range vector
        // alone can be perpendicular to a ramp whose channels move in opposite directions.
        int channel = 0;
        for (int c = 1; c < 4; c++)
            if (variance[c] > variance[channel]) channel = c;
        var axis = Vector4.Zero;
        axis[channel] = 1;
        for (int step = 0; step < 2; step++)
        {
            var projected = Vector4.Zero;
            for (int i = 0; i < 16; i++)
            {
                if ((mask & (1 << i)) == 0) continue;
                var centered = pixels[i] - mean;
                projected += centered * Vector4.Dot(centered, axis);
            }
            axis = projected / MathF.Max(1f, projected.Length());
        }

        float lo = 0, hi = 0;
        for (int i = 0; i < 16; i++)
        {
            if ((mask & (1 << i)) == 0) continue;
            float projection = Vector4.Dot(pixels[i] - mean, axis);
            lo = MathF.Min(lo, projection);
            hi = MathF.Max(hi, projection);
        }
        var a = mean + lo * axis;
        var b = mean + hi * axis;

        var weights = Weights(indexBits);
        Span<byte> trial = stackalloc byte[16];
        Span<Vector4> palette = stackalloc Vector4[16];
        var best = new FitResult(default, default, 0, 0, float.PositiveInfinity);
        for (int step = 0; step <= refinements; step++)
        {
            for (int pa = opaque ? 1 : 0; pa < (pBits == 0 ? 1 : 2); pa++)
            for (int pb = pBits == 1 ? pa : opaque ? 1 : 0; pb < (pBits == 2 ? 2 : pa + 1); pb++)
            {
                var qa = Quantize(a, bits, pBits != 0, pa);
                var qb = Quantize(b, bits, pBits != 0, pb);
                var ea = Expand(qa, bits, pBits != 0, pa);
                var eb = Expand(qb, bits, pBits != 0, pb);
                if (pBits == 1) ea.W = eb.W = 0;
                for (int j = 0; j < weights.Length; j++)
                {
                    int w = weights[j];
                    var value = ((64 - w) * ea + w * eb + new Vector4(32)) / 64f;
                    palette[j] = new Vector4((int)value.X, (int)value.Y, (int)value.Z, (int)value.W);
                }

                float error = 0;
                for (int i = 0; i < 16; i++)
                {
                    if ((mask & (1 << i)) == 0) continue;
                    float distance = float.PositiveInfinity;
                    for (int j = 0; j < weights.Length; j++)
                    {
                        float candidate = Vector4.DistanceSquared(pixels[i], palette[j]);
                        if (candidate >= distance) continue;
                        distance = candidate;
                        trial[i] = (byte)j;
                    }
                    error += distance;
                }

                if (error >= best.Error) continue;
                best = new(qa, qb, pa, pb, error);
                for (int i = 0; i < 16; i++)
                    if ((mask & (1 << i)) != 0) indices[i] = trial[i];
            }

            if (step == refinements || best.Error == 0) break;
            // Solve the two-endpoint least-squares system for the chosen indices.
            float aa = 0, ab = 0, bb = 0;
            var ax = Vector4.Zero;
            var bx = Vector4.Zero;
            for (int i = 0; i < 16; i++)
            {
                if ((mask & (1 << i)) == 0) continue;
                float t = weights[indices[i]] / 64f;
                float s = 1 - t;
                aa += s * s;
                ab += s * t;
                bb += t * t;
                ax += s * pixels[i];
                bx += t * pixels[i];
            }
            float determinant = aa * bb - ab * ab;
            if (determinant < 1e-5f) break;
            a = (bb * ax - ab * bx) / determinant;
            b = (aa * bx - ab * ax) / determinant;
            if (opaque) a.W = b.W = 255;
        }

        if (indices[anchor] < weights.Length / 2) return best;
        for (int i = 0; i < 16; i++)
            if ((mask & (1 << i)) != 0) indices[i] = (byte)(weights.Length - 1 - indices[i]);
        return new(best.B, best.A, best.Pb, best.Pa, best.Error);
    }

    private static Vector4 Quantize(Vector4 color, int bits, bool hasP, int p)
    {
        int max = (1 << bits) - 1;
        float scale = (hasP ? 2 * max + 1 : max) / 255f;
        var value = color * scale;
        if (hasP) value = (value - new Vector4(p)) * 0.5f;
        return Vector4.Clamp(Vector4.Round(value), Vector4.Zero, new Vector4(max));
    }

    private static Vector4 Expand(Vector4 color, int bits, bool hasP, int p)
    {
        if (hasP)
        {
            color = color * 2 + new Vector4(p);
            bits++;
        }
        return new(Expand((int)color.X, bits), Expand((int)color.Y, bits),
            Expand((int)color.Z, bits), Expand((int)color.W, bits));
    }

    private static UInt128 Pack(int mode, int partition, int rotation, FitResult first, FitResult second,
        ReadOnlySpan<byte> indices, ReadOnlySpan<byte> alpha)
    {
        var stream = new BlockBits(0);
        stream.Write(1 << mode, mode + 1);
        if (mode == 1) stream.Write(partition, 6);
        if (mode == 5) stream.Write(rotation, 2);
        int bits = mode == 1 ? 6 : 7;
        for (int c = 0; c < (mode == 6 ? 4 : 3); c++)
        {
            stream.Write((int)first.A[c], bits);
            stream.Write((int)first.B[c], bits);
            if (mode != 1) continue;
            stream.Write((int)second.A[c], bits);
            stream.Write((int)second.B[c], bits);
        }
        if (mode == 5)
        {
            stream.Write((int)first.A.W, 8);
            stream.Write((int)first.B.W, 8);
        }
        else
        {
            stream.Write(first.Pa, 1);
            stream.Write(mode == 6 ? first.Pb : second.Pa, 1);
        }
        int indexBits = mode == 1 ? 3 : mode == 5 ? 2 : 4;
        for (int i = 0; i < 16; i++)
        {
            bool anchor = i == 0 || (mode == 1 && i == Anchors2[partition]);
            stream.Write(indices[i], indexBits - (anchor ? 1 : 0));
        }
        for (int i = 0; i < alpha.Length; i++)
            stream.Write(alpha[i], i == 0 ? 1 : 2);
        return stream.Value;
    }
}
