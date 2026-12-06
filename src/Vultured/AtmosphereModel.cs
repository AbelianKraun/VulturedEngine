using System.Numerics;

namespace Vultured;

// Kilometres and inverse kilometres. Constants and mappings also used by atmosphere_model.glsl.
internal static class AtmosphereModel
{
    internal const double Ground = 6360;
    internal const double Top = 6460;
    internal const float SolarIrradiance = 4.5f;
    internal const float SunRadius = 0.004675f;
    internal static readonly Vector3 LunarTint = new(0.7f, 0.8f, 1f);
    internal static readonly Vector3 NightAmbient = new(0.0025f, 0.004f, 0.008f);
    private static readonly Vector3 Rayleigh = new(0.005802f, 0.013558f, 0.0331f);
    private static readonly Vector3 MieExtinction = new(0.00444f);
    private static readonly Vector3 Ozone = new(0.000650f, 0.001881f, 0.000085f);

    internal static float ObserverAltitude(float metres) => Math.Clamp(metres * 0.001f, 0.002f, 99.999f);

    internal static (double U, double V) TransmittanceUv(double radius, double mu)
    {
        var horizon = Math.Sqrt((Top - Ground) * (Top + Ground));
        var rho = Math.Sqrt((radius - Ground) * (radius + Ground));
        var distance = DistanceToTop(radius, mu);
        return ((distance - (Top - radius)) / (rho + horizon - (Top - radius)), rho / horizon);
    }

    internal static (double Radius, double Mu) TransmittanceRay(double u, double v)
    {
        var horizon = Math.Sqrt((Top - Ground) * (Top + Ground));
        var rho = horizon * v;
        var radius = Math.Sqrt(rho * rho + Ground * Ground);
        var distance = Top - radius + u * (rho + horizon - (Top - radius));
        var mu = distance <= 0 ? 1 : ((Top - radius) * (Top + radius) - distance * distance) / (2 * radius * distance);
        return (radius, Math.Clamp(mu, -1, 1));
    }

    internal static double SkyViewV(double radius, double mu)
    {
        var horizon = Math.Acos(HorizonMu(radius));
        var zenith = Math.Acos(Math.Clamp(mu, -1, 1));
        return zenith <= horizon
            ? 0.5 * (1 - Math.Sqrt(1 - zenith / horizon))
            : 0.5 * (1 + Math.Sqrt((zenith - horizon) / (Math.PI - horizon)));
    }

    internal static double SkyViewCosine(double radius, double v)
    {
        var horizon = Math.Acos(HorizonMu(radius));
        var t = 2 * v - 1;
        return Math.Cos(t < 0 ? horizon * (1 - t * t) : horizon + (Math.PI - horizon) * t * t);
    }

    internal static float FroxelSlice(float distance, float far) => MathF.Sqrt(Math.Clamp(distance / far, 0, 1));
    internal static float FroxelDistance(float slice, float far) => slice * slice * far;

    // Same smoothstep used in atmosphere_sky.glsl, on linear HDR sky luminance.
    internal static float StarFade(float luminance) => 1 - Smooth(0.003f, 0.03f, luminance);

    internal static float Exposure(float solarElevationSine) => 1 + 3 * (1 - Smooth(-0.2f, 0.12f, solarElevationSine));

    internal static Vector3 DirectTransmittance(float altitude, float mu, float angularRadius)
    {
        var radius = Ground + altitude;
        var horizon = HorizonMu(radius);
        var visibility = Smooth((float)horizon - angularRadius, (float)horizon + angularRadius, mu);
        return visibility == 0 ? Vector3.Zero : visibility * Transmittance(radius, Math.Max(mu, horizon));
    }

    private static Vector3 Transmittance(double radius, double mu)
    {
        const int steps = 64;
        var length = DistanceToTop(radius, mu);
        var opticalDepth = Vector3.Zero;
        for (var i = 0; i < steps; i++)
        {
            // Quadratic steps resolve the thin aerosol layer on long, near-horizontal rays.
            var a = i / (double)steps;
            var b = (i + 1d) / steps;
            var distance = length * (a * a + b * b) * 0.5;
            var height = Math.Max(0, Math.Sqrt(radius * radius + distance * (distance + 2 * radius * mu)) - Ground);
            var extinction = Rayleigh * (float)Math.Exp(-height / 8) + MieExtinction * (float)Math.Exp(-height / 1.2)
                + Ozone * (float)Math.Max(0, 1 - Math.Abs(height - 25) / 15);
            opticalDepth += extinction * (float)(length * (b * b - a * a));
        }
        return new Vector3(MathF.Exp(-opticalDepth.X), MathF.Exp(-opticalDepth.Y), MathF.Exp(-opticalDepth.Z));
    }

    private static double DistanceToTop(double radius, double mu)
    {
        var b = radius * mu;
        return Math.Max(0, Math.Sqrt(b * b + (Top - radius) * (Top + radius)) - b);
    }

    private static double HorizonMu(double radius) => -Math.Sqrt((radius - Ground) * (radius + Ground)) / radius;

    internal static float Smooth(float edge0, float edge1, float value)
    {
        var t = Math.Clamp((value - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
