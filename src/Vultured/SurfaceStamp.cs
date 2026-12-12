using System.Numerics;

namespace Vultured;

/// <summary>
/// The 3D stamp of <see cref="DynamicTexture.PaintSphere(SurfaceTexels, Matrix4x4, Vector3, float, PaintBrush, Vector3?)"/>.
/// It runs interpreted in the browser player, so it keeps to locals and arrays: a grid finds the texels near the
/// sphere, each changed texel is blended and quantised with dithering (so many faint stamps add up instead of rounding
/// away), and the gutter texels around it copy the result.
/// </summary>
internal static class SurfaceStamp
{
    internal readonly record struct Result(TexelRect Dirty, float Change);

    /// <summary>sRGB byte value (0–255, fractional) of a linear value, sampled 4096 times and interpolated.</summary>
    private static readonly float[] LinearToSrgb = [.. Enumerable.Range(0, 4097).Select(i => TexturePaint.ToSrgb(Math.Min(i, 4096) / 4096f) * 255f)];

    public static Result Run(DynamicTexture owner, byte[] rgba, bool srgb, SurfaceTexels t, Matrix4x4 world, Vector3 center,
        float radius, PaintBrush brush, Vector3? direction, uint stamp)
    {
        var strength = brush.Opacity * brush.Color.W;
        if (strength <= 0 || t.Count == 0 || !Matrix4x4.Invert(world, out var inverse)) return default;

        // Uniform scale (with any rotation) measures in object space; any other matrix measures each point in world space.
        var ax = new Vector3(world.M11, world.M12, world.M13);
        var ay = new Vector3(world.M21, world.M22, world.M23);
        var az = new Vector3(world.M31, world.M32, world.M33);
        var (sx, sy, sz) = (ax.Length(), ay.Length(), az.Length());
        var uniform = MathF.Abs(sx - sy) <= 1e-4f * sx && MathF.Abs(sx - sz) <= 1e-4f * sx
            && MathF.Abs(Vector3.Dot(ax, ay)) <= 1e-4f * sx * sy && MathF.Abs(Vector3.Dot(ax, az)) <= 1e-4f * sx * sz
            && MathF.Abs(Vector3.Dot(ay, az)) <= 1e-4f * sy * sz;
        var local = Vector3.Transform(center, inverse);
        var localRadius = uniform ? radius / sx : 0;
        // Half extents of the world sphere in object space: the radius times the lengths of the inverse's rows.
        var reach = uniform ? new Vector3(localRadius) : radius * new Vector3(
            new Vector3(inverse.M11, inverse.M21, inverse.M31).Length(),
            new Vector3(inverse.M12, inverse.M22, inverse.M32).Length(),
            new Vector3(inverse.M13, inverse.M23, inverse.M33).Length());
        float fx = 0, fy = 0, fz = 0;
        var facing = false;
        if (direction is { } d && d.LengthSquared() > 1e-12f)
        {
            var objectDirection = Vector3.TransformNormal(d, inverse);
            (fx, fy, fz, facing) = (objectDirection.X, objectDirection.Y, objectDirection.Z, true);
        }

        var cell = t.CellSize;
        var origin = t.GridOrigin;
        int Cell(float value, float start, int count) => Math.Clamp((int)MathF.Floor((value - start) / cell), 0, count - 1);
        var min = local - reach;
        var max = local + reach;
        var bounds = t.Bounds;
        if (max.X < bounds.Min.X || max.Y < bounds.Min.Y || max.Z < bounds.Min.Z
            || min.X > bounds.Max.X || min.Y > bounds.Max.Y || min.Z > bounds.Max.Z) return default;
        int cx0 = Cell(min.X, origin.X, t.CellsX), cx1 = Cell(max.X, origin.X, t.CellsX);
        int cy0 = Cell(min.Y, origin.Y, t.CellsY), cy1 = Cell(max.Y, origin.Y, t.CellsY);
        int cz0 = Cell(min.Z, origin.Z, t.CellsZ), cz1 = Cell(max.Z, origin.Z, t.CellsZ);

        var xs = t.X;
        var ys = t.Y;
        var zs = t.Z;
        var normals = t.Normals;
        var texels = t.Texels;
        var cellStart = t.CellStart;
        var gutterStart = t.GutterStart;
        var gutter = t.Gutter;
        var linear = TexturePaint.SrgbToLinear;
        var encode = LinearToSrgb;
        var mode = brush.BlendMode;
        float cr = brush.Color.X, cg = brush.Color.Y, cb = brush.Color.Z;
        float hardness = brush.Hardness, soft = 1 - brush.Hardness;
        float lx = local.X, ly = local.Y, lz = local.Z;
        float wx = center.X, wy = center.Y, wz = center.Z;
        var inverseRadius = 1 / (uniform ? localRadius : radius);
        var radius2 = uniform ? localRadius * localRadius : radius * radius;
        var others = owner.TracksOtherThan(t);
        long surfaceDelta = 0, changed = 0;
        int width = t.Width, minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;

        for (var cz = cz0; cz <= cz1; cz++)
        for (var cy = cy0; cy <= cy1; cy++)
        {
            var row = (cz * t.CellsY + cy) * t.CellsX;
            for (int i = cellStart[row + cx0], end = cellStart[row + cx1 + 1]; i < end; i++)
            {
                float px = xs[i], py = ys[i], pz = zs[i], dx, dy, dz;
                if (uniform) (dx, dy, dz) = (px - lx, py - ly, pz - lz);
                else
                {
                    dx = px * world.M11 + py * world.M21 + pz * world.M31 + world.M41 - wx;
                    dy = px * world.M12 + py * world.M22 + pz * world.M32 + world.M42 - wy;
                    dz = px * world.M13 + py * world.M23 + pz * world.M33 + world.M43 - wz;
                }
                var distance2 = dx * dx + dy * dy + dz * dz;
                if (distance2 >= radius2) continue;
                if (facing && normals[i * 3] * fx + normals[i * 3 + 1] * fy + normals[i * 3 + 2] * fz > 0) continue;
                var normalized = MathF.Sqrt(distance2) * inverseRadius;
                var amount = strength;
                if (normalized > hardness)
                {
                    var s = (normalized - hardness) / soft;
                    amount *= 1 - s * s * (3 - 2 * s);
                }
                if (amount <= 0) continue;

                var pixel = texels[i];
                var o = pixel * 4;
                int a0 = rgba[o + 3];
                var alpha = a0 * (1 / 255f);
                // Four dither offsets in [0, 1) from one hash of the texel and the stamp.
                var h = (uint)pixel * 0x9E3779B1u ^ stamp * 0x85EBCA6Bu;
                h ^= h >> 15;
                h *= 0x2C1B3C6Du;
                h ^= h >> 12;
                int nr = rgba[o], ng = rgba[o + 1], nb = rgba[o + 2], na;
                if (mode == PaintBlendMode.Erase) na = Quantize(alpha * (1 - amount), h >> 24);
                else
                {
                    float r, g, b;
                    if (srgb) (r, g, b) = (linear[nr], linear[ng], linear[nb]);
                    else (r, g, b) = (nr * (1 / 255f), ng * (1 / 255f), nb * (1 / 255f));
                    var outAlpha = alpha;
                    switch (mode)
                    {
                        case PaintBlendMode.Normal:
                            var retained = alpha * (1 - amount);
                            outAlpha = amount + retained;
                            var scale = 1 / outAlpha;
                            (r, g, b) = ((cr * amount + r * retained) * scale, (cg * amount + g * retained) * scale, (cb * amount + b * retained) * scale);
                            break;
                        case PaintBlendMode.Additive:
                            (r, g, b) = (MathF.Min(1, r + cr * amount), MathF.Min(1, g + cg * amount), MathF.Min(1, b + cb * amount));
                            outAlpha = MathF.Min(1, alpha + amount);
                            break;
                        default: // Multiply
                            (r, g, b) = (r * (1 + (cr - 1) * amount), g * (1 + (cg - 1) * amount), b * (1 + (cb - 1) * amount));
                            break;
                    }
                    if (srgb) (nr, ng, nb) = (QuantizeSrgb(encode, r, h), QuantizeSrgb(encode, g, h >> 8), QuantizeSrgb(encode, b, h >> 16));
                    else (nr, ng, nb) = (Quantize(r, h), Quantize(g, h >> 8), Quantize(b, h >> 16));
                    na = Quantize(outAlpha, h >> 24);
                }
                if (nr == rgba[o] && ng == rgba[o + 1] && nb == rgba[o + 2] && na == a0) continue;
                (rgba[o], rgba[o + 1], rgba[o + 2], rgba[o + 3]) = ((byte)nr, (byte)ng, (byte)nb, (byte)na);
                var delta = na - a0;
                surfaceDelta += delta;
                changed += Math.Abs(delta);
                if (others && delta != 0) owner.OtherAlphaChanged(t, pixel, delta);
                Include(pixel);
                for (var g = gutterStart[i]; g < gutterStart[i + 1]; g++)
                {
                    var target = gutter[g];
                    var q = target * 4;
                    var gutterDelta = na - rgba[q + 3];
                    (rgba[q], rgba[q + 1], rgba[q + 2], rgba[q + 3]) = ((byte)nr, (byte)ng, (byte)nb, (byte)na);
                    if (gutterDelta != 0) owner.AlphaChanged(target, gutterDelta);
                    Include(target);
                }
            }
        }
        if (surfaceDelta != 0) owner.SurfaceAlphaChanged(t, surfaceDelta);
        var dirty = maxX < 0 ? default : new TexelRect(minX, minY, maxX - minX + 1, maxY - minY + 1);
        return new Result(dirty, changed / (255f * t.Count));

        void Include(int pixel)
        {
            int x = pixel % width, y = pixel / width;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }
    }

    private static int Quantize(float value, uint dither)
    {
        var q = (int)(value * 255f + (dither & 255) * (1 / 256f));
        return q < 0 ? 0 : q > 255 ? 255 : q;
    }

    private static int QuantizeSrgb(float[] encode, float value, uint dither)
    {
        var f = (value < 0 ? 0 : value > 1 ? 1 : value) * 4096f;
        var i = (int)f;
        if (i >= 4096) i = 4095;
        var v = encode[i] + (encode[i + 1] - encode[i]) * (f - i);
        var q = (int)(v + (dither & 255) * (1 / 256f));
        return q > 255 ? 255 : q;
    }
}
