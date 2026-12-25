using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vultured;

/// <summary>
/// Gives a sprite rig the form of an imported model, bones as nodes and clips as <see cref="AnimationClip"/>s, so that the
/// Animator, its controllers, layers and constraints play it as they play a glTF character.
/// </summary>
internal static class SpriteRigModel
{
    /// <summary>The largest turn between two keys, well inside the half turn a quaternion can tell the direction of.</summary>
    private const float MaxTurn = 90;

    private static readonly ConditionalWeakTable<SpriteRigAsset, ImportedModel> Known = new();

    /// <summary>The model of a rig; the same rig gives the same one.</summary>
    public static ImportedModel Of(SpriteRigAsset rig) => Known.GetValue(rig, static asset => Create(asset));

    private static ImportedModel Create(SpriteRigAsset rig)
    {
        rig.Validate();
        var bones = Indices(rig.Bones.Select(bone => bone.Name));
        var children = rig.Bones.Select(_ => new List<int>()).ToArray();
        var roots = new List<int>();
        for (var bone = 0; bone < rig.Bones.Length; bone++)
            (rig.Bones[bone].Parent is { } parent ? children[bones[parent]] : roots).Add(bone);
        ImportedNode[] nodes = [.. rig.Bones.Select((bone, index) => new ImportedNode(bone.Name, new(bone.Position, 0), Turn(bone.Rotation), new(bone.Scale, 1),
            bone.Parent is { } parent ? bones[parent] : -1, children[index], -1, -1))];
        var skin = new ImportedSkin("Bones", [.. Enumerable.Range(0, nodes.Length)], [.. nodes.Select(_ => Matrix4x4.Identity)]);
        return new("Rig", nodes, roots, [], [], [], [skin], [.. rig.Clips.Select(clip => Clip(rig, clip))]) { SpriteRig = rig };
    }

    /// <summary>A clip of the rig as the Animator plays it.</summary>
    public static AnimationClip Clip(SpriteRigAsset rig, RigClip2D clip)
    {
        var bones = Indices(rig.Bones.Select(bone => bone.Name));
        var parts = Indices(rig.Parts.Select(part => part.Name));
        var channels = new List<AnimationChannel>();
        foreach (var track in clip.Bones)
        {
            var bone = bones[track.Bone];
            if (track.Position.Length > 0) channels.Add(Vectors(bone, AnimationPath.Translation, track.Ease, track.Position, 0));
            if (track.Rotation.Length > 0) channels.Add(Angles(bone, track.Ease, track.Rotation));
            if (track.Scale.Length > 0) channels.Add(Vectors(bone, AnimationPath.Scale, track.Ease, track.Scale, 1));
        }
        foreach (var track in clip.Parts)
        {
            var part = parts[track.Part];
            if (track.Sprites.Length > 0) channels.Add(new SpriteSwapChannel(part, [.. track.Sprites.Select(key => key.Time)], [.. track.Sprites.Select(key => key.Sprite)]));
            if (track.Order.Length > 0) channels.Add(new DrawOrderChannel(part, [.. track.Order.Select(key => key.Time)], [.. track.Order.Select(key => key.Order)]));
        }
        return new(clip.Name, channels) { Loop = clip.Loop, Events = clip.Events, Duration = clip.Length };
    }

    public static Quaternion Turn(float degrees) => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, degrees * (MathF.PI / 180));

    /// <summary>The angle of a rotation about Z, in degrees from -180 to 180.</summary>
    public static float Angle(Quaternion rotation) => 180 / MathF.PI * MathF.IEEERemainder(2 * MathF.Atan2(rotation.Z, rotation.W), MathF.Tau);

    private static Dictionary<string, int> Indices(IEnumerable<string> names) =>
        names.Select((name, index) => (name, index)).ToDictionary(entry => entry.name, entry => entry.index, StringComparer.Ordinal);

    private static AnimationInterpolation Interpolation(RigEase2D ease) => ease switch
    {
        RigEase2D.Step => AnimationInterpolation.Step, RigEase2D.Smooth => AnimationInterpolation.CubicSpline, _ => AnimationInterpolation.Linear,
    };

    private static VectorChannel Vectors(int bone, AnimationPath path, RigEase2D ease, RigVectorKey2D[] keys, float z)
    {
        float[] times = [.. keys.Select(key => key.Time)];
        Vector3[] values = [.. keys.Select(key => new Vector3(key.X, key.Y, z))];
        if (ease != RigEase2D.Smooth) return new(bone, path, Interpolation(ease), times, values);
        var smooth = new Vector3[values.Length * 3];
        for (var key = 0; key < values.Length; key++)
        {
            var slope = new Vector3(Slope(times, index => values[index].X, key), Slope(times, index => values[index].Y, key), 0);
            (smooth[key * 3], smooth[key * 3 + 1], smooth[key * 3 + 2]) = (slope, values[key], slope);
        }
        return new(bone, path, AnimationInterpolation.CubicSpline, times, smooth);
    }

    /// <summary>Splits the turns a quaternion would take the short way round, or bend away from the angle between.</summary>
    private static RotationChannel Angles(int bone, RigEase2D ease, RigAngleKey2D[] keys)
    {
        float[] at = [.. keys.Select(key => key.Time)];
        var times = new List<float>();
        var (angles, slopes) = (new List<float>(), new List<float>());
        for (var key = 0; key < keys.Length; key++)
        {
            var slope = ease == RigEase2D.Smooth ? Slope(at, index => keys[index].Angle, key) : 0;
            if (key > 0 && ease != RigEase2D.Step)
            {
                var (from, to) = (keys[key - 1], keys[key]);
                var before = slopes[^1];
                var span = to.Time - from.Time;
                var parts = (int)Math.Clamp(MathF.Ceiling(MathF.Abs(to.Angle - from.Angle) / MaxTurn), 1, 1000);
                for (var part = 1; part < parts; part++)
                {
                    var t = (float)part / parts;
                    times.Add(from.Time + span * t);
                    if (ease == RigEase2D.Linear)
                    {
                        angles.Add(float.Lerp(from.Angle, to.Angle, t));
                        slopes.Add(0);
                        continue;
                    }
                    var (t2, t3) = (t * t, t * t * t);
                    angles.Add((2 * t3 - 3 * t2 + 1) * from.Angle + (t3 - 2 * t2 + t) * span * before + (3 * t2 - 2 * t3) * to.Angle + (t3 - t2) * span * slope);
                    slopes.Add((6 * t2 - 6 * t) * (from.Angle - to.Angle) / span + (3 * t2 - 4 * t + 1) * before + (3 * t2 - 2 * t) * slope);
                }
            }
            times.Add(keys[key].Time);
            angles.Add(keys[key].Angle);
            slopes.Add(slope);
        }
        // Half angles that go on past a turn keep neighbouring keys on the same side, so nothing turns back.
        Quaternion[] values = [.. angles.Select(Half)];
        if (ease != RigEase2D.Smooth) return new(bone, Interpolation(ease), [.. times], values);
        var smooth = new Quaternion[values.Length * 3];
        for (var key = 0; key < values.Length; key++)
        {
            // The derivative of (sin a/2, cos a/2) by time.
            var rate = slopes[key] * (MathF.PI / 360);
            var tangent = new Quaternion(0, 0, rate * values[key].W, -rate * values[key].Z);
            (smooth[key * 3], smooth[key * 3 + 1], smooth[key * 3 + 2]) = (tangent, values[key], tangent);
        }
        return new(bone, AnimationInterpolation.CubicSpline, [.. times], smooth);

        static Quaternion Half(float degrees)
        {
            var (sine, cosine) = MathF.SinCos(degrees * (MathF.PI / 360));
            return new(0, 0, sine, cosine);
        }
    }

    /// <summary>The slope of a smooth track at a key: level at a peak, a valley and the ends, so that it never passes its keys.</summary>
    private static float Slope(float[] times, Func<int, float> value, int key)
    {
        if (key == 0 || key == times.Length - 1) return 0;
        var before = (value(key) - value(key - 1)) / (times[key] - times[key - 1]);
        var after = (value(key + 1) - value(key)) / (times[key + 1] - times[key]);
        if (before * after <= 0) return 0;
        // The harmonic mean of Fritsch and Carlson.
        return 2 * before * after / (before + after);
    }
}
