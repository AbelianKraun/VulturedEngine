using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>The part of a <see cref="FramePicture"/> to show.</summary>
internal enum PictureChannel { Rgb, R, G, B, A }

/// <summary>How to turn the values of a <see cref="FramePicture"/> into a picture.</summary>
/// <param name="Min">The value shown black.</param>
/// <param name="Max">The value shown white. Less than <paramref name="Min"/> shows a negative.</param>
/// <param name="Gamma">Encodes light for the screen. Without it the values themselves show, as a normal map needs.</param>
internal readonly record struct PictureView(PictureChannel Channel = PictureChannel.Rgb, float Min = 0, float Max = 1, bool Gamma = false)
{
    // A struct would otherwise begin with an empty range.
    public PictureView() : this(PictureChannel.Rgb) { }
}

/// <summary>What an image of the renderer held after a draw, read back from the graphics card.</summary>
/// <param name="texels">Four half floats per pixel, or one float for a depth image; the top row first.</param>
internal sealed class FramePicture(string name, string format, int width, int height, bool isDepth, byte[] texels)
{
    public string Name => name;
    public string Format => format;
    public int Width => width;
    public int Height => height;
    public bool IsDepth => isDepth;
    /// <summary>Whether it probably holds light, which a screen needs encoded.</summary>
    public bool HoldsLight => format.Contains("Srgb", StringComparison.Ordinal) || format is "R16G16B16A16Sfloat" or "B10G11R11UfloatPack32";

    public static int BytesPerPixel(bool depth) => depth ? 4 : 8;

    /// <summary>The value at a pixel; a depth is in X, Y and Z.</summary>
    public Vector4 this[int x, int y]
    {
        get
        {
            var index = y * width + x;
            if (isDepth) return new(new Vector3(MemoryMarshal.Cast<byte, float>(texels)[index]), 1);
            var pixel = MemoryMarshal.Cast<byte, Half>(texels.AsSpan(index * 8, 8));
            return new((float)pixel[0], (float)pixel[1], (float)pixel[2], (float)pixel[3]);
        }
    }

    /// <summary><paramref name="view"/> with the values its channel has spread from black to white.</summary>
    public PictureView Fit(PictureView view)
    {
        var (min, max) = Range(view.Channel);
        return view with { Min = min, Max = max };
    }

    /// <summary>
    /// The least and the greatest value of a channel. Leaves out what is not finite and, in a depth image that has
    /// anything drawn, the 1 it was cleared to.
    /// </summary>
    public (float Min, float Max) Range(PictureChannel channel)
    {
        var (min, max) = (float.PositiveInfinity, float.NegativeInfinity);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var pixel = this[x, y];
                if (channel == PictureChannel.Rgb)
                {
                    Take(pixel.X);
                    Take(pixel.Y);
                    Take(pixel.Z);
                }
                else Take(Pick(pixel, channel));
            }
        return min > max ? (0, 1) : min == max ? (min, min + 1) : (min, max);

        void Take(float value)
        {
            if (!float.IsFinite(value) || isDepth && value == 1) return;
            (min, max) = (MathF.Min(min, value), MathF.Max(max, value));
        }
    }

    /// <summary>
    /// How to show it when <paramref name="min"/>, <paramref name="max"/> and <paramref name="gamma"/> are not all said: a depth
    /// over the range it has, light encoded for the screen, and anything else from 0 to 1 as it is.
    /// </summary>
    public PictureView View(PictureChannel channel = PictureChannel.Rgb, float? min = null, float? max = null, bool? gamma = null)
    {
        var (low, high) = isDepth && (min is null || max is null) ? Range(channel) : (0, 1);
        return new(channel, min ?? low, max ?? high, gamma ?? HoldsLight && channel == PictureChannel.Rgb);
    }

    /// <summary>RGBA bytes to show or save, opaque, the top row first. A single channel is grey.</summary>
    public byte[] ToRgba(PictureView view)
    {
        var rgba = new byte[width * height * 4];
        var scale = view.Max == view.Min ? 0 : 1 / (view.Max - view.Min);
        Parallel.For(0, height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                var pixel = this[x, y];
                if (view.Channel != PictureChannel.Rgb) pixel = new(Pick(pixel, view.Channel));
                var at = (y * width + x) * 4;
                for (var channel = 0; channel < 3; channel++) rgba[at + channel] = Encode((pixel[channel] - view.Min) * scale);
                rgba[at + 3] = 255;
            }
        });
        return rgba;

        byte Encode(float value)
        {
            // Not a number becomes black.
            value = value > 0 ? MathF.Min(value, 1) : 0;
            if (view.Gamma) value = value <= 0.0031308f ? value * 12.92f : 1.055f * MathF.Pow(value, 1 / 2.4f) - 0.055f;
            return (byte)(value * 255 + 0.5f);
        }
    }

    private static float Pick(Vector4 pixel, PictureChannel channel) => channel switch
    {
        PictureChannel.G => pixel.Y, PictureChannel.B => pixel.Z, PictureChannel.A => pixel.W, _ => pixel.X,
    };
}
