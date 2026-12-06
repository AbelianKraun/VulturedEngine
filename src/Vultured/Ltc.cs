using System.Numerics;

namespace Vultured;

/// <summary>One table lookup: the inverse LTC matrix [[A 0 B][0 1 0][C 0 D]] and the BRDF's two reflectance terms.</summary>
internal readonly record struct LtcFit(float A, float B, float C, float D, float Albedo, float Fresnel);

/// <summary>
/// Linearly transformed cosines (Heitz, Dupuy, Hill, Neubelt 2016) fitted to Vultured's GGX BRDF by <c>src/LtcBake</c>.
/// The table is rows of roughness by columns of sqrt(1 - cos(theta)), and is baked into the ltc_ggx.bin resource.
/// </summary>
internal static class LtcTable
{
    public const int Size = 64;
    private const int Floats = 6;

    private static readonly Lazy<float[]> Data = new(Load);

    /// <summary>The table as RGBA16F texels: layer 0 holds (a, b, c, d), layer 1 holds (albedo, fresnel, 0, 0). Row-major.</summary>
    public static Half[] Texels(int layer)
    {
        var data = Data.Value;
        var texels = new Half[Size * Size * 4];
        for (var cell = 0; cell < Size * Size; cell++)
            for (var k = 0; k < 4; k++)
            {
                var source = layer == 0 ? k : 4 + k;
                texels[cell * 4 + k] = (Half)(source < Floats ? data[cell * Floats + source] : 0f);
            }
        return texels;
    }

    /// <summary>Bilinear lookup, as the GPU does with texel centres at (i + 0.5) / Size.</summary>
    public static LtcFit Sample(float roughness, float cosTheta)
    {
        var data = Data.Value;
        var x = MathF.Sqrt(Math.Clamp(1 - cosTheta, 0, 1)) * (Size - 1);
        var y = Math.Clamp(roughness, 0, 1) * (Size - 1);
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        int x1 = Math.Min(x0 + 1, Size - 1), y1 = Math.Min(y0 + 1, Size - 1);
        float fx = x - x0, fy = y - y0;

        Span<float> result = stackalloc float[Floats];
        for (var k = 0; k < Floats; k++)
        {
            float At(int cx, int cy) => data[(cy * Size + cx) * Floats + k];
            result[k] = (At(x0, y0) * (1 - fx) + At(x1, y0) * fx) * (1 - fy) + (At(x0, y1) * (1 - fx) + At(x1, y1) * fx) * fy;
        }
        return new LtcFit(result[0], result[1], result[2], result[3], result[4], result[5]);
    }

    private static float[] Load()
    {
        using var stream = typeof(LtcTable).Assembly.GetManifestResourceStream("ltc_ggx.bin")
            ?? throw new InvalidOperationException("The ltc_ggx.bin resource is missing; rebuild it with src/LtcBake.");
        using var reader = new BinaryReader(stream);
        if (reader.ReadInt32() != 0x3143544C) throw new InvalidDataException("ltc_ggx.bin: bad magic.");
        if (reader.ReadInt32() != Size) throw new InvalidDataException("ltc_ggx.bin: unexpected table size.");
        var data = new float[Size * Size * Floats];
        for (var i = 0; i < data.Length; i++) data[i] = (float)reader.ReadHalf();
        return data;
    }
}

/// <summary>CPU reference for the rectangle shading in surface_lighting.glsl; tests compare it against Monte Carlo integration.</summary>
internal static class LtcPolygon
{
    /// <summary>The corners of a rectangle, counter-clockwise seen from the side its normal points to.</summary>
    public static void Corners(Vector3 center, Vector3 right, Vector3 up, Span<Vector3> corners)
    {
        corners[0] = center - right - up;
        corners[1] = center + right - up;
        corners[2] = center + right + up;
        corners[3] = center - right + up;
    }

    /// <summary>
    /// Fraction of a cosine distribution (in the space the matrix maps to) covered by the rectangle: 1 when it fills
    /// the whole hemisphere. <paramref name="fit"/> is null for the plain cosine lobe (diffuse).
    /// </summary>
    public static float Integrate(Vector3 n, Vector3 v, Vector3 p, LtcFit? fit, ReadOnlySpan<Vector3> corners, bool twoSided) =>
        Integrate(n, v, p, fit, corners, twoSided, out _, out _);

    /// <summary>
    /// As above, also returning the rectangle's corners in lobe space (the space the integral is taken in, which
    /// <see cref="LtcImage"/> needs) and the unit direction in that space towards the lit part's centre of mass.
    /// </summary>
    public static float Integrate(
        Vector3 n, Vector3 v, Vector3 p, LtcFit? fit, ReadOnlySpan<Vector3> corners, bool twoSided,
        out Vector3[] lobeCorners, out Vector3 meanDirection)
    {
        var t1 = v - n * Vector3.Dot(v, n);
        t1 = t1.LengthSquared() > 1e-10f ? Vector3.Normalize(t1) : (MathF.Abs(n.X) < 0.9f ? Vector3.Normalize(Vector3.Cross(n, Vector3.UnitX)) : Vector3.Normalize(Vector3.Cross(n, Vector3.UnitY)));
        var t2 = Vector3.Cross(n, t1);

        Span<Vector3> l = stackalloc Vector3[4];
        for (var i = 0; i < 4; i++)
        {
            var d = corners[i] - p;
            var local = new Vector3(Vector3.Dot(d, t1), Vector3.Dot(d, t2), Vector3.Dot(d, n));
            l[i] = fit is { } f
                ? new Vector3(f.A * local.X + f.B * local.Z, local.Y, f.C * local.X + f.D * local.Z)
                : local;
        }

        lobeCorners = l.ToArray();
        meanDirection = Vector3.Zero;
        Span<Vector3> clipped = stackalloc Vector3[5];
        var count = ClipToHorizon(l, clipped);
        if (count < 3) return 0;
        var sum = Vector3.Zero;
        for (var i = 0; i < count; i++)
            sum += EdgeVector(Vector3.Normalize(clipped[i]), Vector3.Normalize(clipped[(i + 1) % count]));
        sum /= -2 * MathF.PI; // The edge sum is positive for corners that wind clockwise seen from the point, i.e. a back face.
        var length = sum.Length();
        if (length > 1e-6f) meanDirection = (twoSided && sum.Z < 0 ? -sum : sum) / length;
        return twoSided ? MathF.Abs(sum.Z) : MathF.Max(sum.Z, 0);
    }

    public static Vector3 EdgeVector(Vector3 v1, Vector3 v2)
    {
        var x = Math.Clamp(Vector3.Dot(v1, v2), -1f, 1f);
        var s = MathF.Sqrt(1 - x * x);
        return Vector3.Cross(v1, v2) * (s < 1e-4f ? 1f : MathF.Acos(x) / s);
    }

    /// <summary>Clips the quad against z = 0, keeping z &gt;= 0 (Sutherland-Hodgman). Returns the vertex count, at most five.</summary>
    public static int ClipToHorizon(ReadOnlySpan<Vector3> quad, Span<Vector3> result)
    {
        var n = 0;
        for (var i = 0; i < 4; i++)
        {
            Vector3 a = quad[i], b = quad[(i + 1) & 3];
            if (a.Z >= 0) result[n++] = a;
            if ((a.Z >= 0) != (b.Z >= 0)) result[n++] = Vector3.Lerp(a, b, a.Z / (a.Z - b.Z));
        }
        return n;
    }
}

/// <summary>
/// The texture-filtered polygon of the LTC paper: the light's image is read where the lobe's mean direction meets the
/// rectangle, at a mip that grows with the distance to the rectangle's plane relative to its size. Mirrors surface_lighting.glsl.
/// </summary>
internal static class LtcImage
{
    /// <summary>
    /// Image coordinates (x right, y down, 0..1) and mip level for a rectangle given by its lobe-space corners
    /// (bottom-left, bottom-right, top-right, top-left) seen along <paramref name="meanDirection"/> from the origin.
    /// </summary>
    public static (Vector2 Uv, float Lod) Lookup(ReadOnlySpan<Vector3> quad, Vector3 meanDirection, float imageSize)
    {
        Vector3 v1 = quad[1] - quad[0], v2 = quad[3] - quad[0];
        var normal = Vector3.Cross(v1, v2);
        var area = normal.Length();
        var planeDistance = Vector3.Dot(normal, quad[0]); // Signed, times the area.
        var denominator = Vector3.Dot(normal, meanDirection);
        if (area < 1e-8f || MathF.Abs(denominator) < 1e-8f) return (new Vector2(0.5f), MathF.Log2(imageSize));

        var hit = meanDirection * (planeDistance / denominator) - quad[0];
        float a = Vector3.Dot(v1, v1), b = Vector3.Dot(v1, v2), c = Vector3.Dot(v2, v2);
        float e = Vector3.Dot(hit, v1), f = Vector3.Dot(hit, v2);
        var det = a * c - b * b;
        var s = (e * c - f * b) / det;
        var u = (f * a - e * b) / det;
        var lod = MathF.Log2(MathF.Max(imageSize * MathF.Abs(planeDistance) / area / MathF.Sqrt(area), 1f));
        return (new Vector2(Math.Clamp(s, 0f, 1f), Math.Clamp(1 - u, 0f, 1f)), lod);
    }
}
