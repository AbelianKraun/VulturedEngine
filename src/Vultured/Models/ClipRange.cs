using System.Numerics;

namespace Vultured;

/// <summary>Cuts a range out of an animation clip, with the same motion inside it.</summary>
internal static class ClipRange
{
    private const float Closest = 1e-5f;

    public static AnimationClip Cut(AnimationClip clip, string name, float start, float end, bool loop) =>
        new(name, start <= 0 && end >= clip.Duration ? clip.Channels
            : [.. clip.Channels.Where(channel => channel.Times.Length > 0).Select(channel => Cut(channel, start, end))])
        {
            Loop = loop,
            Events = [.. clip.Events.Where(marker => marker.Time >= start && marker.Time <= end).Select(marker => marker with { Time = marker.Time - start })],
        };

    private static AnimationChannel Cut(AnimationChannel channel, float start, float end) => channel switch
    {
        VectorChannel vectors => Cut(channel, start, end, index => { var v = vectors.Values[index]; return [v.X, v.Y, v.Z]; }, null) is var (times, values)
            ? vectors with { Times = times, Values = [.. values.Select(v => new Vector3(v[0], v[1], v[2]))] } : channel,
        RotationChannel turns => Cut(channel, start, end, index => Parts(turns.Values[index]), time => Parts(turns.Sample(time))) is var (times, values)
            ? turns with { Times = times, Values = [.. values.Select(v => new Quaternion(v[0], v[1], v[2], v[3]))] } : channel,
        MorphWeightChannel weights => Cut(channel, start, end, index => weights.Values[index], null) is var (times, values)
            ? weights with { Times = times, Values = [.. values] } : channel,
        _ => channel,
    };

    private static float[] Parts(Quaternion value) => [value.X, value.Y, value.Z, value.W];

    /// <param name="value">The stored value at an index: three per key for a cubic spline.</param>
    /// <param name="between">Samples a linear channel whose values do not blend component by component.</param>
    private static (float[] Times, List<float[]> Values) Cut(AnimationChannel channel, float start, float end, Func<int, float[]> value, Func<float, float[]>? between)
    {
        var times = new List<float>();
        var values = new List<float[]>();
        var cubic = channel.Interpolation == AnimationInterpolation.CubicSpline;
        Edge(start);
        for (var key = 0; key < channel.Times.Length; key++)
        {
            if (channel.Times[key] <= start + Closest || channel.Times[key] >= end - Closest) continue;
            times.Add(channel.Times[key] - start);
            if (cubic) values.AddRange([value(key * 3), value(key * 3 + 1), value(key * 3 + 2)]);
            else values.Add(value(key));
        }
        Edge(end);
        return ([.. times], values);

        void Edge(float time)
        {
            times.Add(time - start);
            var last = channel.Times.Length - 1;
            var next = Array.FindIndex(channel.Times, at => at > time);
            var key = next < 0 ? last : Math.Max(0, next - 1);
            var inside = next > 0;
            var span = inside ? channel.Times[next] - channel.Times[key] : 1;
            var blend = inside ? (time - channel.Times[key]) / span : 0;
            if (!cubic)
            {
                values.Add(!inside || channel.Interpolation == AnimationInterpolation.Step ? value(key)
                    : between is not null ? between(time) : [.. value(key).Zip(value(next), (a, b) => a + (b - a) * blend)]);
                return;
            }
            // The value and speed of the spline here. With those a part of a cubic segment is the same curve.
            var from = value(key * 3 + 1);
            var speed = new float[from.Length];
            var at = (float[])from.Clone();
            if (inside)
            {
                var (leave, to, arrive) = (value(key * 3 + 2), value(next * 3 + 1), value(next * 3));
                var (t, t2) = (blend, blend * blend);
                for (var i = 0; i < at.Length; i++)
                {
                    var (m0, m1) = (leave[i] * span, arrive[i] * span);
                    at[i] = (2 * t2 * t - 3 * t2 + 1) * from[i] + (t2 * t - 2 * t2 + t) * m0 + (3 * t2 - 2 * t2 * t) * to[i] + (t2 * t - t2) * m1;
                    speed[i] = ((6 * t2 - 6 * t) * (from[i] - to[i]) + (3 * t2 - 4 * t + 1) * m0 + (3 * t2 - 2 * t) * m1) / span;
                }
            }
            values.AddRange([speed, at, speed]);
        }
    }
}
