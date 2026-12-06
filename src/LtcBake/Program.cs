// Offline fit of the linearly transformed cosines (Heitz, Dupuy, Hill, Neubelt 2016) to Vultured's GGX BRDF.
// Usage: dotnet run -c Release --project src/LtcBake -- <output.bin>
// Writes src/Vultured/Resources/ltc_ggx.bin: "LTC1", int size, then size*size cells of six float16:
// a, b, c, d (the inverse matrix [[a 0 b][0 1 0][c 0 d]] in the view-aligned frame), A (directional albedo
// without Fresnel) and B (the same weighted by the Schlick term (1 - v.h)^5). Rows are roughness, columns sqrt(1 - cos(theta)).
using System.Diagnostics;

const int Size = 64;
const int FitSamples = 4096;
const int StatSamples = 16384;
const double MinAlpha = 0.002; // Matches the shader's roughness floor of 0.045.

var output = args.Length > 0 ? args[0] : "ltc_ggx.bin";
var watch = Stopwatch.StartNew();
var cells = new Cell[Size, Size];

// The first column (normal incidence) is isotropic and seeds each row from the rougher one above it.
for (var a = Size - 1; a >= 0; a--)
    cells[a, 0] = Fit(a, 0, a == Size - 1 ? new Params(1, 1, 0) : cells[a + 1, 0].P);
Parallel.For(0, Size, a =>
{
    for (var t = 1; t < Size; t++) cells[a, t] = Fit(a, t, cells[a, t - 1].P);
});

using (var stream = File.Create(output))
using (var writer = new BinaryWriter(stream))
{
    writer.Write("LTC1"u8);
    writer.Write(Size);
    for (var a = 0; a < Size; a++)
    for (var t = 0; t < Size; t++)
    {
        var cell = cells[a, t];
        foreach (var value in new[] { cell.A00, cell.A02, cell.A20, cell.A22, cell.Albedo, cell.Fresnel })
            writer.Write((Half)value);
    }
}

double worst = 0, sum = 0;
foreach (var cell in cells)
{
    worst = Math.Max(worst, cell.Error);
    sum += cell.Error;
}
Console.WriteLine($"Fitted {Size}x{Size} cells in {watch.Elapsed.TotalSeconds:F1} s, L3 error mean {sum / (Size * Size):E2} worst {worst:E2}, wrote {output}");
return 0;

Cell Fit(int row, int column, Params start)
{
    var roughness = row / (double)(Size - 1);
    var alpha = Math.Max(roughness * roughness, MinAlpha);
    var x = column / (double)(Size - 1);
    var theta = Math.Min(1.57, Math.Acos(1 - x * x));
    var v = new V3(Math.Sin(theta), 0, Math.Cos(theta));
    var brdf = new Brdf(alpha, roughness, v);

    var stats = brdf.Sample(StatSamples);
    double albedo = 0, fresnel = 0;
    var mean = new V3(0, 0, 0);
    foreach (var s in stats)
    {
        var w = s.F / s.Pdf;
        albedo += w;
        fresnel += w * s.Schlick;
        mean += s.L * w;
    }
    albedo /= StatSamples;
    fresnel /= StatSamples;

    // Lobe axis: the mean reflected direction, which lies in the xz plane.
    var z = new V3(mean.X, 0, mean.Z).Normalized();
    var xAxis = column == 0 ? new V3(1, 0, 0) : (v - z * v.Dot(z)).Normalized();
    var y = z.Cross(xAxis);
    if (y.Y < 0) throw new InvalidOperationException($"Left-handed frame at {row},{column}");

    var samples = brdf.Sample(FitSamples);
    var target = samples.Select(s => s.F / albedo).ToArray();
    double Error(double[] p)
    {
        var prm = new Params(Math.Abs(p[0]), Math.Abs(p[1]), p[2]);
        var inv = Inverse(prm, xAxis, y, z);
        var total = 0.0;
        for (var i = 0; i < samples.Length; i++)
        {
            var e = Math.Abs(target[i] - Density(inv, samples[i].L));
            total += e * e * e / samples[i].Pdf;
        }
        return total / samples.Length;
    }

    // Restarting the simplex around the result escapes the shallow stalls Nelder-Mead gets into.
    var best = NelderMead(Error, [start.M11, start.M22, start.M13], 0.1, 400, 1e-9, out var error);
    foreach (var step in new[] { 0.05, 0.02, 0.005 })
        best = NelderMead(Error, best, step, 400, 1e-9, out error);
    var fitted = new Params(Math.Abs(best[0]), Math.Abs(best[1]), best[2]);
    var m = Inverse(fitted, xAxis, y, z);
    var s11 = m[1, 1];
    return new Cell(fitted, m[0, 0] / s11, m[0, 2] / s11, m[2, 0] / s11, m[2, 2] / s11, albedo, fresnel, error);
}

// inverse(M) for M = [X Y Z] * [[m11 0 m13][0 m22 0][0 0 1]].
static double[,] Inverse(Params p, V3 x, V3 y, V3 z)
{
    var frame = new[,] { { x.X, x.Y, x.Z }, { y.X, y.Y, y.Z }, { z.X, z.Y, z.Z } }; // Rows: the transposed frame.
    var sInv = new[,] { { 1 / p.M11, 0, -p.M13 / p.M11 }, { 0, 1 / p.M22, 0 }, { 0, 0, 1.0 } };
    var r = new double[3, 3];
    for (var i = 0; i < 3; i++)
    for (var j = 0; j < 3; j++)
    for (var k = 0; k < 3; k++)
        r[i, j] += sInv[i, k] * frame[k, j];
    return r;
}

// Density of the transformed cosine at direction l: cos(lo) / pi times the Jacobian of l -> lo.
static double Density(double[,] m, V3 l)
{
    var lo = new V3(
        m[0, 0] * l.X + m[0, 1] * l.Y + m[0, 2] * l.Z,
        m[1, 0] * l.X + m[1, 1] * l.Y + m[1, 2] * l.Z,
        m[2, 0] * l.X + m[2, 1] * l.Y + m[2, 2] * l.Z);
    var len = Math.Sqrt(lo.Dot(lo));
    if (lo.Z <= 0 || len < 1e-12) return 0;
    var det = m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1])
        - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0])
        + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);
    return lo.Z / len / Math.PI * Math.Abs(det) / (len * len * len);
}

static double[] NelderMead(Func<double[], double> f, double[] start, double step, int maxIterations, double tolerance, out double best)
{
    const int n = 3;
    var simplex = new double[n + 1][];
    var values = new double[n + 1];
    for (var i = 0; i <= n; i++)
    {
        simplex[i] = (double[])start.Clone();
        if (i > 0) simplex[i][i - 1] += step;
        values[i] = f(simplex[i]);
    }

    static double[] Along(double[] centroid, double[] worst, double t) =>
        [centroid[0] + t * (worst[0] - centroid[0]), centroid[1] + t * (worst[1] - centroid[1]), centroid[2] + t * (worst[2] - centroid[2])];

    for (var iteration = 0; iteration < maxIterations; iteration++)
    {
        var order = Enumerable.Range(0, n + 1).OrderBy(i => values[i]).ToArray();
        simplex = order.Select(i => simplex[i]).ToArray();
        values = order.Select(i => values[i]).ToArray();
        if (Math.Abs(values[n] - values[0]) < tolerance * (Math.Abs(values[0]) + 1e-12)) break;

        var centroid = new double[n];
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
                centroid[j] += simplex[i][j] / n;

        var reflected = Along(centroid, simplex[n], -1);
        var fr = f(reflected);
        if (fr < values[0])
        {
            var expanded = Along(centroid, simplex[n], -2);
            var fe = f(expanded);
            if (fe < fr) (simplex[n], values[n]) = (expanded, fe);
            else (simplex[n], values[n]) = (reflected, fr);
        }
        else if (fr < values[n - 1])
            (simplex[n], values[n]) = (reflected, fr);
        else
        {
            var contracted = Along(centroid, simplex[n], fr < values[n] ? -0.5 : 0.5);
            var fc = f(contracted);
            if (fc < Math.Min(fr, values[n])) (simplex[n], values[n]) = (contracted, fc);
            else
                for (var i = 1; i <= n; i++)
                {
                    for (var j = 0; j < n; j++) simplex[i][j] = simplex[0][j] + 0.5 * (simplex[i][j] - simplex[0][j]);
                    values[i] = f(simplex[i]);
                }
        }
    }
    var bestIndex = Array.IndexOf(values, values.Min());
    best = values[bestIndex];
    return simplex[bestIndex];
}

readonly record struct Params(double M11, double M22, double M13);

readonly record struct Cell(Params P, double A00, double A02, double A20, double A22, double Albedo, double Fresnel, double Error);

readonly record struct Sample(V3 L, double F, double Pdf, double Schlick);

readonly record struct V3(double X, double Y, double Z)
{
    public static V3 operator +(V3 a, V3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static V3 operator -(V3 a, V3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static V3 operator *(V3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public double Dot(V3 o) => X * o.X + Y * o.Y + Z * o.Z;
    public V3 Cross(V3 o) => new(Y * o.Z - Z * o.Y, Z * o.X - X * o.Z, X * o.Y - Y * o.X);
    public V3 Normalized() => this * (1 / Math.Sqrt(Dot(this)));
}

/// <summary>Vultured's specular BRDF without Fresnel (GGX, Smith-Schlick with k = (r + 1)^2 / 8), times the cosine.</summary>
sealed class Brdf(double alpha, double roughness, V3 v)
{
    private readonly double _k = (roughness + 1) * (roughness + 1) / 8;

    private double G1(double c) => c / (c * (1 - _k) + _k);

    /// <summary>GGX-distributed half vectors give light directions with pdf D(h) (n.h) / (4 v.h).</summary>
    public Sample[] Sample(int count)
    {
        var a2 = alpha * alpha;
        var result = new List<Sample>(count);
        for (var i = 0; i < count; i++)
        {
            double u1 = RadicalInverse(i), u2 = (i + 0.5) / count;
            var phi = 2 * Math.PI * u1;
            var cosH = Math.Sqrt((1 - u2) / (1 + (a2 - 1) * u2));
            var sinH = Math.Sqrt(Math.Max(0, 1 - cosH * cosH));
            var h = new V3(sinH * Math.Cos(phi), sinH * Math.Sin(phi), cosH);
            var vh = v.Dot(h);
            if (vh <= 0) continue;
            var l = h * (2 * vh) - v;
            if (l.Z <= 1e-6) continue;
            var denom = cosH * cosH * (a2 - 1) + 1;
            var d = a2 / (Math.PI * denom * denom);
            var nv = Math.Max(v.Z, 1e-4);
            var f = d * G1(nv) * G1(l.Z) / (4 * nv);
            result.Add(new Sample(l, f, d * cosH / (4 * vh), Math.Pow(1 - vh, 5)));
        }
        return [.. result];
    }

    private static double RadicalInverse(int n)
    {
        var bits = (uint)n;
        bits = (bits << 16) | (bits >> 16);
        bits = ((bits & 0x55555555u) << 1) | ((bits & 0xAAAAAAAAu) >> 1);
        bits = ((bits & 0x33333333u) << 2) | ((bits & 0xCCCCCCCCu) >> 2);
        bits = ((bits & 0x0F0F0F0Fu) << 4) | ((bits & 0xF0F0F0F0u) >> 4);
        bits = ((bits & 0x00FF00FFu) << 8) | ((bits & 0xFF00FF00u) >> 8);
        return bits * 2.3283064365386963e-10;
    }
}
