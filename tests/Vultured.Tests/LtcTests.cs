using System.Numerics;
using Xunit.Abstractions;

namespace Vultured.Tests;

public class LtcTests(ITestOutputHelper output)
{
    /// <summary>Brute force: integrates Vultured's GGX BRDF (no Fresnel, or weighted by the Schlick term) over a rectangle.</summary>
    private static (double Plain, double Schlick) MonteCarlo(
        float roughness, Vector3 v, Vector3 center, Vector3 right, Vector3 up, bool twoSided, int samples = 400_000)
    {
        var normal = Vector3.Normalize(Vector3.Cross(right, up));
        var area = 4 * Vector3.Cross(right, up).Length();
        var alpha = (double)roughness * roughness;
        var a2 = alpha * alpha;
        var k = (roughness + 1.0) * (roughness + 1.0) / 8;
        double G1(double c) => c / (c * (1 - k) + k);
        var rng = new Random(7);
        double plain = 0, schlick = 0;
        for (var i = 0; i < samples; i++)
        {
            var q = center + right * (float)(rng.NextDouble() * 2 - 1) + up * (float)(rng.NextDouble() * 2 - 1);
            var toLight = q;
            var r2 = toLight.LengthSquared();
            var l = toLight / MathF.Sqrt(r2);
            var cosLight = Vector3.Dot(-l, normal);
            if (!twoSided && cosLight <= 0) continue;
            cosLight = MathF.Abs(cosLight);
            if (l.Z <= 0) continue;
            var h = Vector3.Normalize(l + v);
            var nh = h.Z;
            var denom = nh * nh * (a2 - 1) + 1;
            var d = a2 / (Math.PI * denom * denom);
            var nv = Math.Max(v.Z, 1e-4);
            var fCos = d * G1(nv) * G1(l.Z) / (4 * nv);
            var weight = area * cosLight / r2 / samples;
            plain += fCos * weight;
            schlick += fCos * Math.Pow(1 - Vector3.Dot(h, v), 5) * weight;
        }
        return (plain, schlick);
    }

    private static (float Plain, float Schlick) Ltc(
        float roughness, Vector3 v, Vector3 center, Vector3 right, Vector3 up, bool twoSided)
    {
        Span<Vector3> corners = stackalloc Vector3[4];
        LtcPolygon.Corners(center, right, up, corners);
        var fit = LtcTable.Sample(roughness, v.Z);
        var form = LtcPolygon.Integrate(Vector3.UnitZ, v, Vector3.Zero, fit, corners, twoSided);
        return (form * fit.Albedo, form * fit.Fresnel);
    }

    public static TheoryData<float, float> RoughnessAndAngle => new()
    {
        { 0.9f, 0f }, { 0.9f, 50f }, { 0.6f, 20f }, { 0.6f, 60f }, { 0.4f, 0f }, { 0.4f, 40f }, { 0.25f, 30f }, { 0.25f, 65f }, { 0.15f, 35f },
    };

    [Theory]
    [MemberData(nameof(RoughnessAndAngle))]
    public void Ltc_matches_Monte_Carlo_integration_of_the_ggx_brdf_over_a_rectangle(float roughness, float degrees)
    {
        var theta = degrees * MathF.PI / 180;
        var v = new Vector3(MathF.Sin(theta), 0, MathF.Cos(theta));
        // A 2 x 1.2 m panel 2.5 m up and to the side, tilted to face the shading point; plus one directly overhead.
        var configs = new (Vector3 Center, Vector3 Right, Vector3 Up)[]
        {
            (new Vector3(-1.2f, 0.3f, 2.2f), Vector3.Normalize(new Vector3(0.9f, 0.3f, 0.2f)) * 1.0f,
                Vector3.Normalize(new Vector3(-0.2f, 1f, 0.4f)) * 0.6f),
            (new Vector3(0, 0, 3f), Vector3.UnitX * 1.5f, -Vector3.UnitY * 1.5f),
        };
        foreach (var (center, right, up) in configs)
        {
            var normal = Vector3.Cross(right, up);
            // Face the shading point: flip the up vector if the panel looks away from the origin.
            var u = Vector3.Dot(normal, -center) < 0 ? -up : up;
            var reference = MonteCarlo(roughness, v, center, right, u, false);
            var ltc = Ltc(roughness, v, center, right, u, false);
            output.WriteLine($"r={roughness} theta={degrees}: plain MC {reference.Plain:F4} LTC {ltc.Plain:F4}; schlick MC {reference.Schlick:F5} LTC {ltc.Schlick:F5}");
            // LTC is a fit of the lobe, not exact: 12% of the value, widened to 35% at 65 degrees where the fit is weakest
            // (the plain term is the Fresnel-free reflectance, which carries almost all of the light).
            var tolerance = degrees >= 65 ? 0.35 : 0.12;
            Assert.InRange(ltc.Plain, reference.Plain * (1 - tolerance) - 0.003, reference.Plain * (1 + tolerance) + 0.003);
            // The Fresnel-weighted term is two orders smaller and only fitted by the same lobe shape: bound its absolute error.
            Assert.InRange(ltc.Schlick, reference.Schlick - 0.002, reference.Schlick + 0.002);
        }
    }

    [Fact]
    public void Rough_surface_at_normal_incidence_has_a_nearly_cosine_lobe()
    {
        var fit = LtcTable.Sample(1f, 1f);
        Assert.InRange(fit.A, 0.7f, 1.3f);
        Assert.InRange(fit.D, 0.7f, 1.3f);
        Assert.InRange(MathF.Abs(fit.B), 0f, 0.25f);
        Assert.InRange(MathF.Abs(fit.C), 0f, 0.25f);
    }

    [Fact]
    public void Cosine_lobe_form_factor_of_a_huge_rectangle_is_one_and_of_a_small_one_matches_the_point_approximation()
    {
        var corners = new Vector3[4];
        LtcPolygon.Corners(new Vector3(0, 0, 1), Vector3.UnitX * 1000, Vector3.UnitY * 1000, corners);
        LtcPolygon.Corners(new Vector3(0, 0, 1), Vector3.UnitX * 1000, -Vector3.UnitY * 1000, corners);
        Assert.Equal(1f, LtcPolygon.Integrate(Vector3.UnitZ, Vector3.UnitZ, Vector3.Zero, null, corners, true), 3);

        // Area 0.04 m^2 at 3 m, seen head on: form factor ~ area / (pi d^2).
        LtcPolygon.Corners(new Vector3(0, 0, 3), Vector3.UnitX * 0.1f, -Vector3.UnitY * 0.1f, corners);
        var form = LtcPolygon.Integrate(Vector3.UnitZ, Vector3.UnitZ, Vector3.Zero, null, corners, true);
        Assert.Equal(0.04 / (Math.PI * 9), form, 4);
    }

    [Fact]
    public void One_sided_rectangle_gives_nothing_to_points_behind_it_and_two_sided_does()
    {
        var corners = new Vector3[4];
        LtcPolygon.Corners(new Vector3(0, 0, 1), Vector3.UnitX, Vector3.UnitY, corners); // Faces +z, away from the origin.
        var back = LtcPolygon.Integrate(Vector3.UnitZ, Vector3.UnitZ, Vector3.Zero, null, corners, false);
        var both = LtcPolygon.Integrate(Vector3.UnitZ, Vector3.UnitZ, Vector3.Zero, null, corners, true);
        LtcPolygon.Corners(new Vector3(0, 0, 1), Vector3.UnitX, -Vector3.UnitY, corners); // Faces -z, towards the origin.
        var front = LtcPolygon.Integrate(Vector3.UnitZ, Vector3.UnitZ, Vector3.Zero, null, corners, false);
        Assert.Equal(0f, back);
        Assert.Equal(front, both, 4);
        Assert.True(front > 0.1f);
    }

    [Fact]
    public void Rectangle_below_the_horizon_contributes_nothing()
    {
        var corners = new Vector3[4];
        LtcPolygon.Corners(new Vector3(0, 0, -1), Vector3.UnitX, Vector3.UnitY, corners);
        Assert.Equal(0f, LtcPolygon.Integrate(Vector3.UnitZ, Vector3.UnitZ, Vector3.Zero, null, corners, true));
    }

    private static (Vector2 Uv, float Lod) ImageLookup(Vector3 center, Vector3 right, Vector3 up)
    {
        var corners = new Vector3[4];
        LtcPolygon.Corners(center, right, up, corners);
        var form = LtcPolygon.Integrate(Vector3.UnitZ, Vector3.UnitZ, Vector3.Zero, null, corners, false, out var lobe, out var direction);
        Assert.True(form > 0);
        return LtcImage.Lookup(lobe, direction, 256);
    }

    [Fact]
    public void Image_is_read_at_the_centre_when_the_rectangle_faces_the_point_head_on()
    {
        var (uv, _) = ImageLookup(new Vector3(0, 0, 2), Vector3.UnitX, -Vector3.UnitY);
        Assert.Equal(0.5f, uv.X, 2);
        Assert.Equal(0.5f, uv.Y, 2);
    }

    [Fact]
    public void Image_lookup_follows_the_lit_part_with_the_top_of_the_image_towards_up()
    {
        // A vertical panel in the x = 1 plane facing the point, half of it below the horizon: only the upper half is seen.
        var (uv, _) = ImageLookup(new Vector3(1, 0, 0), new Vector3(0, -1, 0), new Vector3(0, 0, 1));
        Assert.Equal(0.5f, uv.X, 2);
        Assert.InRange(uv.Y, 0.05f, 0.45f); // Row 0 of the image is its top.
    }

    [Fact]
    public void Image_mip_level_grows_by_one_per_doubling_of_the_distance()
    {
        var near = ImageLookup(new Vector3(0, 0, 2), Vector3.UnitX, -Vector3.UnitY).Lod;
        var far = ImageLookup(new Vector3(0, 0, 4), Vector3.UnitX, -Vector3.UnitY).Lod;
        Assert.Equal(near + 1, far, 2);
    }
}

