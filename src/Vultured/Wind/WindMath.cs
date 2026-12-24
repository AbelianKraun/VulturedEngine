using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>One wind zone as both the CPU query and the shaders read it. Layout of WindSource in wind_source.glsl (std140).</summary>
/// <param name="X">With <paramref name="Y"/> and <paramref name="Z"/>, takes a world point to the zone's frame, where its volume reaches from -1 to 1.</param>
/// <param name="Flow">Unit direction of a directional zone or axis of a vortex, and the <see cref="WindZoneMode"/> in W.</param>
/// <param name="Center">World centre, and the falloff in W.</param>
/// <param name="Speeds">Strength, lift and pull in m/s, and the turbulence.</param>
/// <param name="Gusts">Gustiness, gust phase, turbulence phase.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct WindSource(Vector4 X, Vector4 Y, Vector4 Z, Vector4 Flow, Vector4 Center, Vector4 Speeds, Vector4 Gusts);

/// <summary>The wind's formulas. wind.glsl has the same ones, so that what the CPU moves and what the shaders bend agree.</summary>
internal static class WindMath
{
    /// <summary>Zones the shaders read, the nearest to the camera. The CPU query has no limit.</summary>
    internal const int MaxSources = 16;

    /// <summary>Radians of a gust per metre along the flow.</summary>
    private const float GustWave = 0.35f;
    // Every phase below is multiplied by whole tenths, so the waves meet where it wraps.
    private const float Wrap = 20 * MathF.PI;
    private const float EddySpeed = 2;
    /// <summary>Share of the gap to the wind's speed that particles of influence 1 close per second.</summary>
    internal const float CarryRate = 3;
    // Share of a zone's radius inside which circling and outward air slows to nothing at the centre.
    private const float Core = 6;

    internal static float AdvanceGust(float phase, float frequency, float seconds) => (phase + frequency * MathF.Tau * seconds) % Wrap;

    internal static float AdvanceEddies(float phase, float seconds) => (phase + EddySpeed * seconds) % Wrap;

    /// <param name="travel">Metres the air has come along the flow.</param>
    internal static float Gust(float gustiness, float travel, float phase)
    {
        var wave = travel * GustWave - phase;
        return 1 + gustiness * (0.6f * MathF.Sin(wave) + 0.4f * MathF.Sin(2.3f * wave + 1.7f));
    }

    internal static Vector3 Eddies(Vector3 p, float phase) => new(
        MathF.Sin(p.Z * 0.9f + p.Y * 0.5f + phase * 1.3f),
        0.5f * MathF.Sin(p.X * 1.1f + p.Z * 0.7f + phase * 1.7f),
        MathF.Sin(p.X * 0.8f - p.Y * 0.6f + phase * 1.1f));

    /// <summary>Share of a zone's strength at a world position: 0 outside.</summary>
    internal static float Weight(in WindSource zone, Vector3 position) => WeightIn(zone, Local(zone, position));

    private static Vector3 Local(in WindSource zone, Vector3 position)
    {
        var p = new Vector4(position, 1);
        return new(Vector4.Dot(zone.X, p), Vector4.Dot(zone.Y, p), Vector4.Dot(zone.Z, p));
    }

    private static float WeightIn(in WindSource zone, Vector3 local)
    {
        var share = Vector3.Abs(local);
        var distance = (WindZoneMode)zone.Flow.W switch
        {
            WindZoneMode.Directional => MathF.Max(share.X, MathF.Max(share.Y, share.Z)),
            WindZoneMode.Radial => local.Length(),
            _ => MathF.Max(share.Y, new Vector2(local.X, local.Z).Length()),
        };
        if (!(distance <= 1)) return 0;
        var falloff = zone.Center.W;
        if (falloff <= 0) return 1;
        var t = Math.Clamp((1 - distance) / falloff, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>The air a zone moves at a world position, in m/s.</summary>
    internal static Vector3 Velocity(in WindSource zone, Vector3 position)
    {
        var local = Local(zone, position);
        var weight = WeightIn(zone, local);
        if (weight == 0) return Vector3.Zero;
        var (strength, lift, pull) = (zone.Speeds.X, zone.Speeds.Y, zone.Speeds.Z);
        var flow = zone.Flow.AsVector3();
        var way = position - zone.Center.AsVector3();
        Vector3 velocity;
        float travel;
        switch ((WindZoneMode)zone.Flow.W)
        {
            case WindZoneMode.Directional:
                (velocity, travel) = (flow * strength, Vector3.Dot(way, flow));
                break;
            case WindZoneMode.Radial:
                travel = way.Length();
                velocity = way * (strength * MathF.Min(local.Length() * Core, 1) / MathF.Max(travel, 1e-5f));
                break;
            default:
                var outward = way - flow * Vector3.Dot(way, flow);
                travel = outward.Length();
                var spin = MathF.Min(new Vector2(local.X, local.Z).Length() * Core, 1) / MathF.Max(travel, 1e-5f);
                velocity = (Vector3.Cross(flow, outward) * strength - outward * pull) * spin + flow * lift;
                break;
        }
        return (velocity * Gust(zone.Gusts.X, travel, zone.Gusts.Y) + Eddies(position, zone.Gusts.Z) * (MathF.Abs(strength) * zone.Speeds.W)) * weight;
    }

    /// <summary>The global wind at a world position.</summary>
    /// <param name="mean">Its velocity without gusts.</param>
    /// <param name="gusts">Gustiness, gust phase, turbulence, turbulence phase.</param>
    internal static Vector3 Global(Vector3 mean, Vector4 gusts, Vector3 position)
    {
        if (gusts.X == 0 && gusts.Z == 0) return mean;
        var speed = mean.Length();
        if (speed < 1e-4f) return mean;
        return mean * Gust(gusts.X, Vector3.Dot(position, mean) / speed, gusts.Y) + Eddies(position, gusts.W) * (speed * gusts.Z);
    }

    /// <summary>
    /// The velocity the air adds in a step to something light that it carries: up to its own speed along its direction,
    /// closing <paramref name="rate"/> of the gap per second. It never slows what already moves faster.
    /// </summary>
    internal static Vector3 Carry(Vector3 velocity, Vector3 wind, float rate, float seconds)
    {
        var speed = wind.Length();
        if (speed < 1e-4f) return Vector3.Zero;
        var direction = wind / speed;
        return direction * (MathF.Max(0, speed - Vector3.Dot(velocity, direction)) * ForceZones.Slowed(rate, seconds));
    }

    internal static void CheckGusts(string what, float gustiness, float frequency, float turbulence)
    {
        if (!(gustiness is >= 0 and <= 1)) throw new ArgumentException($"The {what} gustiness must be from 0 to 1.");
        if (!(frequency is >= 0 and <= 10)) throw new ArgumentException($"The {what} gust frequency must be from 0 to 10 per second.");
        if (!(turbulence is >= 0 and <= 2)) throw new ArgumentException($"The {what} turbulence must be from 0 to 2.");
    }
}
