using System.Numerics;

namespace Vultured;

public enum AnimationInterpolation { Linear, Step, CubicSpline }

public enum AnimationPath { Translation, Rotation, Scale, MorphWeights, SpriteSwap, DrawOrder }

/// <summary>
/// Keyframes of one node property. <see cref="Times"/> is strictly increasing. With
/// <see cref="AnimationInterpolation.CubicSpline"/> every key stores three values in glTF order:
/// in-tangent, value, out-tangent; otherwise one value per key.
/// </summary>
[System.Text.Json.Serialization.JsonDerivedType(typeof(VectorChannel), "vector")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(RotationChannel), "rotation")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(MorphWeightChannel), "morph")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(SpriteSwapChannel), "sprite")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(DrawOrderChannel), "order")]
public abstract record AnimationChannel(int TargetNode, AnimationPath Path, AnimationInterpolation Interpolation, float[] Times)
{
    protected int ValuesPerKey => Interpolation == AnimationInterpolation.CubicSpline ? 3 : 1;

    /// <summary>Time of the last key.</summary>
    public float Duration => Times.Length == 0 ? 0 : Times[^1];

    /// <summary>Finds the key segment holding <paramref name="time"/>; the blend runs 0..1 across it.</summary>
    protected (int Key, float Blend, float Span) Locate(float time)
    {
        var last = Times.Length - 1;
        if (time <= Times[0]) return (0, 0, 0);
        if (time >= Times[last]) return (last, 0, 0);
        var i = Array.BinarySearch(Times, time);
        if (i < 0) i = ~i - 1;
        var span = Times[i + 1] - Times[i];
        return (i, (time - Times[i]) / span, span);
    }

    protected static float Hermite(float p0, float m0, float p1, float m1, float t)
    {
        var t2 = t * t;
        var t3 = t2 * t;
        return (2 * t3 - 3 * t2 + 1) * p0 + (t3 - 2 * t2 + t) * m0 + (-2 * t3 + 3 * t2) * p1 + (t3 - t2) * m1;
    }
}

/// <summary>Translation or scale keyframes.</summary>
public sealed record VectorChannel(
    int TargetNode, AnimationPath Path, AnimationInterpolation Interpolation, float[] Times, Vector3[] Values)
    : AnimationChannel(TargetNode, Path, Interpolation, Times)
{
    public Vector3 Sample(float time)
    {
        var (key, blend, span) = Locate(time);
        var stride = ValuesPerKey;
        var value = Values[key * stride + stride / 2];
        if (blend == 0 || Interpolation == AnimationInterpolation.Step) return value;

        var next = Values[(key + 1) * stride + stride / 2];
        if (Interpolation == AnimationInterpolation.Linear) return Vector3.Lerp(value, next, blend);

        var outTangent = Values[key * stride + 2] * span;
        var inTangent = Values[(key + 1) * stride] * span;
        return new Vector3(
            Hermite(value.X, outTangent.X, next.X, inTangent.X, blend),
            Hermite(value.Y, outTangent.Y, next.Y, inTangent.Y, blend),
            Hermite(value.Z, outTangent.Z, next.Z, inTangent.Z, blend));
    }
}

/// <summary>Rotation keyframes.</summary>
public sealed record RotationChannel(
    int TargetNode, AnimationInterpolation Interpolation, float[] Times, Quaternion[] Values)
    : AnimationChannel(TargetNode, AnimationPath.Rotation, Interpolation, Times)
{
    public Quaternion Sample(float time)
    {
        var (key, blend, span) = Locate(time);
        var stride = ValuesPerKey;
        var value = Values[key * stride + stride / 2];
        if (blend == 0 || Interpolation == AnimationInterpolation.Step) return value;

        var next = Values[(key + 1) * stride + stride / 2];
        if (Interpolation == AnimationInterpolation.Linear) return Quaternion.Slerp(value, next, blend);

        var outTangent = Values[key * stride + 2];
        var inTangent = Values[(key + 1) * stride];
        return Quaternion.Normalize(new Quaternion(
            Hermite(value.X, outTangent.X * span, next.X, inTangent.X * span, blend),
            Hermite(value.Y, outTangent.Y * span, next.Y, inTangent.Y * span, blend),
            Hermite(value.Z, outTangent.Z * span, next.Z, inTangent.Z * span, blend),
            Hermite(value.W, outTangent.W * span, next.W, inTangent.W * span, blend)));
    }
}

/// <summary>One array of target weights per value or tangent.</summary>
public sealed record MorphWeightChannel(int TargetNode, AnimationInterpolation Interpolation, float[] Times, float[][] Values)
    : AnimationChannel(TargetNode, AnimationPath.MorphWeights, Interpolation, Times)
{
    /// <summary>Writes the weights at <paramref name="time"/>, as many as both the clip and <paramref name="weights"/> have.</summary>
    public void Sample(float time, Span<float> weights)
    {
        var (key, blend, span) = Locate(time);
        var stride = ValuesPerKey;
        var from = Values[key * stride + stride / 2];
        var count = Math.Min(weights.Length, from.Length);
        if (blend == 0 || Interpolation == AnimationInterpolation.Step)
        {
            from.AsSpan(0, count).CopyTo(weights);
            return;
        }
        var to = Values[(key + 1) * stride + stride / 2];
        for (var target = 0; target < count; target++)
            weights[target] = Interpolation == AnimationInterpolation.Linear ? float.Lerp(from[target], to[target], blend)
                : Hermite(from[target], Values[key * stride + 2][target] * span, to[target], Values[(key + 1) * stride][target] * span, blend);
    }
}

/// <summary>The sprite a part of a <see cref="SpriteRig"/> shows from each key on; null shows none. The target is the number of the part.</summary>
public sealed record SpriteSwapChannel(int TargetNode, float[] Times, string?[] Values)
    : AnimationChannel(TargetNode, AnimationPath.SpriteSwap, AnimationInterpolation.Step, Times)
{
    public string? Sample(float time) => Values[Locate(time).Key];
}

/// <summary>The place in the drawing order that a part of a <see cref="SpriteRig"/> has from each key on. The target is the number of the part.</summary>
public sealed record DrawOrderChannel(int TargetNode, float[] Times, int[] Values)
    : AnimationChannel(TargetNode, AnimationPath.DrawOrder, AnimationInterpolation.Step, Times)
{
    public int Sample(float time) => Values[Locate(time).Key];
}

/// <summary>A named moment on a clip, such as a footstep, in seconds from its start.</summary>
public sealed record AnimationMarker(string Name, float Time);

/// <summary>A named set of channels that animate nodes. Sampling outside the keys holds the first or last value.</summary>
public sealed class AnimationClip(string name, IReadOnlyList<AnimationChannel> channels)
{
    public string Name { get; } = name;
    public IReadOnlyList<AnimationChannel> Channels { get; } = channels;
    /// <summary>The time of the last key, unless the clip was made longer.</summary>
    public float Duration { get; init; } = channels.Count == 0 ? 0 : channels.Max(c => c.Duration);
    /// <summary>Whether the clip repeats. One that does not plays once and holds its last pose, even where an Animator loops.</summary>
    public bool Loop { get; init; } = true;

    /// <summary>
    /// The markers an <see cref="Animator"/> raises as <see cref="AnimationEvent"/>s when playback passes them. A project
    /// authors them in the model's import settings; a script adds its own with <see cref="Animator.AddEvent"/>.
    /// </summary>
    public IReadOnlyList<AnimationMarker> Events { get; init => field = value ?? []; } = [];

    /// <summary>Maps an ever-growing playback time into the clip: wraps when <paramref name="loop"/>, else clamps.</summary>
    public float Wrap(float time, bool loop)
    {
        if (Duration <= 0) return 0;
        return loop && Loop ? time - MathF.Floor(time / Duration) * Duration : Math.Clamp(time, 0, Duration);
    }
}
