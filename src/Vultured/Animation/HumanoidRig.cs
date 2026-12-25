using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vultured;

/// <summary>
/// The skeleton of a model with its avatar: which node is which part, and the reference pose. It turns a clip of another
/// humanoid into one for these nodes, once, so that playing it costs what any clip of the model costs.
/// </summary>
internal sealed class HumanoidRig
{
    private const float SamplesPerSecond = 60;
    private static readonly HumanoidBone[] Trunk = [HumanoidBone.Spine, HumanoidBone.Chest, HumanoidBone.UpperChest];
    private static readonly HumanoidBone[] Sides = [HumanoidBone.LeftUpperLeg, HumanoidBone.RightUpperLeg];

    /// <summary>The rigs of one model, by avatar.</summary>
    private sealed class Made
    {
        public readonly ConditionalWeakTable<HumanoidAvatar, HumanoidRig> Rigs = new();
        public HumanoidAvatar? Automatic;
    }

    private static readonly ConditionalWeakTable<ImportedModel, Made> Known = new();

    private readonly ImportedModel _model;
    private readonly AnimationRig _rig;
    private readonly int[] _order;
    private readonly Dictionary<HumanoidBone, int> _bones = [];
    /// <summary>The reference pose: relative to the bone above, and in the space of the model.</summary>
    private readonly Quaternion[] _local, _turn;
    private readonly Vector3[] _place;
    /// <summary>From a space where the character looks along +Z to that of the model.</summary>
    private readonly Quaternion _facing;
    private readonly Vector3 _hips;
    private readonly bool _plantFeet;
    private readonly ConditionalWeakTable<AnimationClip, List<(HumanoidRig Source, AnimationClip Clip)>> _clips = new();

    public HumanoidRig(ImportedModel model, HumanoidAvatar avatar)
    {
        avatar.Validate();
        (_model, _rig, _plantFeet) = (model, new(model), avatar.PlantFeet);
        _order = [.. Enumerable.Range(0, _rig.Count).OrderBy(node => Above(node).Count())];
        _local = [.. _rig.Rotation.Select(Quaternion.Normalize)];
        foreach (var bone in avatar.Bones)
        {
            var count = _rig.Names.Count(name => name == bone.Bone);
            if (count != 1) throw new ArgumentException(count == 0 ? $"The model has no bone '{bone.Bone}'." : $"The model has more than one bone called '{bone.Bone}'.");
            var node = _bones[bone.Part] = _rig.Find(bone.Bone);
            if (bone.Rotation is { } turn) _local[node] = Quaternion.Normalize(turn);
        }
        _facing = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(avatar.Forward.X, avatar.Forward.Z));
        (_turn, _place) = (new Quaternion[_rig.Count], new Vector3[_rig.Count]);
        Measure();
        if (!_bones.TryGetValue(HumanoidBone.Hips, out var hips)) return;
        // Legs that stand straight hold the hips higher than legs apart.
        var lifts = Sides.Select(side => _bones.TryGetValue(side + 2, out var foot) || _bones.TryGetValue(side + 1, out foot) ? _rig.RestPosition(foot).Y - _place[foot].Y : (float?)null).OfType<float>().ToArray();
        _hips = _place[hips] + new Vector3(0, lifts.Length > 0 ? lifts.Average() : 0, 0);
    }

    /// <summary>The rig of a model by its own avatar, or the one that its bones tell when it has none.</summary>
    /// <exception cref="ArgumentException">The model is no humanoid, or the avatar is of another one.</exception>
    public static HumanoidRig Of(ImportedModel model, HumanoidAvatar? avatar = null)
    {
        var made = Known.GetValue(model, static _ => new());
        avatar ??= model.Avatar ?? made.Automatic;
        if (avatar is null)
        {
            avatar = HumanoidAvatar.Create(model);
            if (avatar.Missing is { Count: > 0 } missing)
                throw new ArgumentException($"'{model.Name}' is no humanoid that can be told by its bones: there is none for {string.Join(", ", missing.Select(HumanoidAvatar.Label))}. Give it an avatar.");
            made.Automatic = avatar;
        }
        if (avatar.Find(HumanoidBone.Hips) is null) throw new ArgumentException($"The avatar of '{model.Name}' has no bone for the hips.");
        return made.Rigs.GetValue(avatar, key => new(model, key));
    }

    /// <summary>Whether the names of the sides disagree with the way the character looks.</summary>
    public bool Crossed => Vector3.Dot(Apart(HumanoidBone.LeftUpperLeg, HumanoidBone.RightUpperLeg) + Apart(HumanoidBone.LeftUpperArm, HumanoidBone.RightUpperArm), Vector3.Transform(Vector3.UnitX, _facing)) < 0;

    private Vector3 Apart(HumanoidBone left, HumanoidBone right) => _bones.TryGetValue(left, out var a) && _bones.TryGetValue(right, out var b) ? _place[a] - _place[b] : default;

    // -- The reference pose --

    /// <summary>The limbs with where they point in a T-pose, each before the one it carries.</summary>
    private IEnumerable<(HumanoidBone Part, HumanoidBone[] Ends, Vector3 Way)> Limbs()
    {
        for (var side = 0; side < 2; side++)
        {
            var (arm, leg) = (HumanoidBone.LeftUpperArm + side * (HumanoidBone.RightUpperArm - HumanoidBone.LeftUpperArm), Sides[side]);
            var outwards = Vector3.Transform(side == 0 ? Vector3.UnitX : -Vector3.UnitX, _facing);
            var finger = side == 0 ? HumanoidBone.LeftThumb1 : HumanoidBone.RightThumb1;
            yield return (arm, [arm + 1], outwards);
            yield return (arm + 1, [arm + 2], outwards);
            yield return (arm + 2, [finger + 6, finger + 3], outwards);
            yield return (leg, [leg + 1], -Vector3.UnitY);
            yield return (leg + 1, [leg + 2], -Vector3.UnitY);
        }
    }

    /// <summary>Where a limb points in the reference pose, or null for one without an end.</summary>
    private Vector3? Way(HumanoidBone part, HumanoidBone[] ends, Dictionary<int, List<Vector3>>? skin)
    {
        if (!_bones.TryGetValue(part, out var bone)) return null;
        var way = default(Vector3);
        if (ends.Where(_bones.ContainsKey).Select(end => _bones[end]).FirstOrDefault(-1) is >= 0 and var end) way = _place[end] - _place[bone];
        else if (part is HumanoidBone.LeftLowerArm or HumanoidBone.RightLowerArm && skin?.GetValueOrDefault(bone) is { Count: > 0 } points)
            // An arm without a hand ends where its skin does.
            way = Vector3.Transform(Vector3.Transform(points.Aggregate(Vector3.Zero, static (sum, point) => sum + point) / points.Count - _rig.RestPosition(bone), Quaternion.Inverse(_rig.RestRotation(bone))), _turn[bone]);
        return way.LengthSquared() > 1e-10f ? Vector3.Normalize(way) : null;
    }

    public static HumanoidAvatar TPose(ImportedModel model, HumanoidAvatar avatar)
    {
        var rig = new HumanoidRig(model, avatar);
        var skin = RagdollFit.Skin(model, rig._rig);
        foreach (var (part, ends, wanted) in rig.Limbs())
        {
            if (rig.Way(part, ends, skin) is not { } way) continue;
            var bone = rig._bones[part];
            rig.Turn(bone, ConstrainedPose.Between(way, wanted) * rig._turn[bone]);
        }
        foreach (var side in Sides)
            // Feet stay flat on the ground, and so does a shin that has its foot in it.
            if (rig._bones.TryGetValue(side + 2, out var foot) || rig._bones.TryGetValue(side + 1, out foot)) rig.Turn(foot, rig._rig.RestRotation(foot));
        return avatar with
        {
            Bones = [.. avatar.Bones.Select(bone => rig._bones[bone.Part] is var node && MathF.Abs(Quaternion.Dot(rig._local[node], Quaternion.Normalize(rig._rig.Rotation[node]))) > 0.9999995f
                ? bone with { Rotation = null } : bone with { Rotation = Tidy(rig._local[node]) })],
        };
    }

    public Dictionary<HumanoidBone, float> OffTPose() => Limbs().Where(static limb => limb.Part is not (HumanoidBone.LeftHand or HumanoidBone.RightHand))
        .Select(limb => (limb.Part, limb.Way, Now: Way(limb.Part, limb.Ends, null))).Where(static limb => limb.Now is not null)
        .ToDictionary(static limb => limb.Part, static limb => float.RadiansToDegrees(MathF.Acos(Math.Clamp(Vector3.Dot(limb.Now!.Value, limb.Way), -1, 1))));

    /// <summary>Turns a bone of the reference pose, with everything below it.</summary>
    private void Turn(int bone, Quaternion turn)
    {
        _local[bone] = Quaternion.Normalize(_rig.Parents[bone] is >= 0 and var parent ? Quaternion.Inverse(_turn[parent]) * turn : turn);
        Measure();
    }

    private void Measure()
    {
        var world = new Matrix4x4[_rig.Count];
        foreach (var node in _order)
        {
            var parent = _rig.Parents[node];
            _turn[node] = Quaternion.Normalize(parent < 0 ? _local[node] : _turn[parent] * _local[node]);
            world[node] = Place(_rig.Scale[node], _local[node], _rig.Translation[node]) * (parent < 0 ? Matrix4x4.Identity : world[parent]);
            _place[node] = world[node].Translation;
        }
    }

    private static Quaternion Tidy(Quaternion value) => Quaternion.Normalize(new(MathF.Round(value.X, 5) + 0f, MathF.Round(value.Y, 5) + 0f, MathF.Round(value.Z, 5) + 0f, MathF.Round(value.W, 5) + 0f));

    private static Matrix4x4 Place(Vector3 scale, Quaternion rotation, Vector3 translation) =>
        Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);

    private IEnumerable<int> Above(int node)
    {
        for (var above = _rig.Parents[node]; above >= 0; above = _rig.Parents[above]) yield return above;
    }

    // -- Clips --

    /// <summary>A clip of another humanoid for the nodes of this one. The same clip and name give the same object.</summary>
    public AnimationClip Take(HumanoidRig source, AnimationClip clip, string name)
    {
        var known = _clips.GetValue(clip, static _ => []);
        foreach (var made in known)
            if (made.Source == source && made.Clip.Name == name) return made.Clip;
        var same = known.Find(made => made.Source == source).Clip;
        // A clip that stood still has no channel left to say how long.
        var taken = new AnimationClip(name, same?.Channels ?? Convert(source, clip)) { Loop = clip.Loop, Events = clip.Events };
        known.Add((source, taken));
        return taken;
    }

    private IReadOnlyList<AnimationChannel> Convert(HumanoidRig source, AnimationClip clip) => Copy(source, clip) ?? new Retarget(source, this, clip).Run();

    /// <summary>The channels as they are when both models have one skeleton, whatever else they hold, or null.</summary>
    private List<AnimationChannel>? Copy(HumanoidRig source, AnimationClip clip)
    {
        if (_bones.Count != source._bones.Count) return null;
        var checkedNodes = new HashSet<int>();
        foreach (var (part, bone) in source._bones)
        {
            if (!_bones.TryGetValue(part, out var own) || _rig.Names[own] != source._rig.Names[bone]) return null;
            for (var (theirs, ours) = (bone, own); checkedNodes.Add(theirs); (theirs, ours) = (source._rig.Parents[theirs], _rig.Parents[ours]))
            {
                if (_rig.Names[ours] != source._rig.Names[theirs] || Vector3.Distance(_rig.Translation[ours], source._rig.Translation[theirs]) > 1e-4f * (1 + _rig.Translation[ours].Length())
                    || MathF.Abs(Quaternion.Dot(_rig.Rotation[ours], source._rig.Rotation[theirs])) < 0.99999f || Vector3.Distance(_rig.Scale[ours], source._rig.Scale[theirs]) > 1e-4f
                    || _rig.Parents[ours] < 0 != source._rig.Parents[theirs] < 0) return null;
                if (_rig.Parents[ours] < 0) break;
            }
        }
        var channels = new List<AnimationChannel>();
        foreach (var channel in clip.Channels)
        {
            if ((uint)channel.TargetNode >= (uint)source._rig.Count || _rig.Find(source._rig.Names[channel.TargetNode]) is not (>= 0 and var node)) continue;
            if (channel is MorphWeightChannel && _rig.Morphs[node] != source._rig.Morphs[channel.TargetNode]) continue;
            channels.Add(channel with { TargetNode = node });
        }
        return channels.Count > 0 && channels.Max(static channel => channel.Duration) == clip.Duration ? channels : null;
    }

    /// <summary>One clip on its way from one skeleton to another.</summary>
    private sealed class Retarget
    {
        private readonly HumanoidRig _from, _to;
        private readonly AnimationClip _clip;
        /// <summary>The bone of the source that each node of the target follows, or -1.</summary>
        private readonly int[] _follows;
        private readonly bool[] _animated;
        private readonly bool _whole;
        private readonly float _ratio;
        private readonly int _root, _sourceRoot;
        private readonly bool _feet;
        private readonly Quaternion _across, _back;

        private readonly AnimationPose _pose;
        private readonly Quaternion[] _sourceTurn, _turn, _local;
        private readonly Matrix4x4[] _sourceWorld, _world;
        private readonly Vector3[] _translation;

        public Retarget(HumanoidRig from, HumanoidRig to, AnimationClip clip)
        {
            (_from, _to, _clip) = (from, to, clip);
            _follows = new int[to._rig.Count];
            Array.Fill(_follows, -1);
            foreach (var (part, bone) in to._bones)
                if (Array.IndexOf(Trunk, part) < 0 && from._bones.TryGetValue(part, out var source)) _follows[bone] = source;
            // The chest that carries the arms matters most, whatever number of bones the spine has.
            var (own, theirs) = (Trunk.Where(to._bones.ContainsKey).Select(part => to._bones[part]).ToArray(), Trunk.Where(from._bones.ContainsKey).Select(part => from._bones[part]).ToArray());
            if (own.Length > 0 && theirs.Length > 0)
            {
                if (theirs.Length > 1) _follows[own[0]] = theirs[0];
                if (own.Length == 3 && theirs.Length == 3) _follows[own[1]] = theirs[1];
                _follows[own[^1]] = theirs[^1];
            }
            _animated = new bool[from._rig.Count];
            foreach (var channel in clip.Channels)
                if ((uint)channel.TargetNode < (uint)_animated.Length && channel.Times.Length > 0 && channel.Path is AnimationPath.Translation or AnimationPath.Rotation) _animated[channel.TargetNode] = true;
            var hips = from._bones[HumanoidBone.Hips];
            _whole = from.Above(hips).Prepend(hips).Any(node => _animated[node]);
            _feet = Sides.All(side => from._bones.ContainsKey(side + 2) && to._bones.ContainsKey(side + 2));
            _ratio = from.Legs(_feet) is > 0 and var length && to.Legs(_feet) is > 0 and var ownLength ? ownLength / length : 1;
            (_root, _sourceRoot) = (to.Root, from.Root);
            _across = Quaternion.Normalize(to._facing * Quaternion.Inverse(from._facing));
            _back = Quaternion.Inverse(_across);

            _pose = new(from._rig);
            (_sourceTurn, _sourceWorld) = (new Quaternion[from._rig.Count], new Matrix4x4[from._rig.Count]);
            (_turn, _world, _local, _translation) = (new Quaternion[to._rig.Count], new Matrix4x4[to._rig.Count], new Quaternion[to._rig.Count], new Vector3[to._rig.Count]);
        }

        public IReadOnlyList<AnimationChannel> Run()
        {
            var (hips, frames) = (_to._bones[HumanoidBone.Hips], Math.Max(1, (int)MathF.Ceiling(_clip.Duration * SamplesPerSecond)));
            // A clip of an arm leaves the legs to what plays below it; one that moves the hips is for the whole body.
            var turned = _to._bones.Values.Where(bone => _whole ? _follows[bone] >= 0 || Differs(bone) : _follows[bone] >= 0 && Driven(bone)).ToList();
            var moved = new List<int>();
            if (_whole)
            {
                moved.Add(hips);
                if (_root >= 0)
                {
                    turned.Add(_root);
                    moved.Add(_root);
                }
            }
            var rotations = turned.ToDictionary(static bone => bone, _ => new Quaternion[frames + 1]);
            var positions = moved.ToDictionary(static bone => bone, _ => new Vector3[frames + 1]);
            for (var frame = 0; frame <= frames; frame++)
            {
                Pose(Time(frame));
                foreach (var (bone, values) in rotations) values[frame] = frame > 0 && Quaternion.Dot(values[frame - 1], _local[bone]) < 0 ? -_local[bone] : _local[bone];
                foreach (var (bone, values) in positions) values[frame] = _translation[bone];
            }

            var channels = new List<AnimationChannel>();
            foreach (var bone in moved)
            {
                var keys = KeyReduction.Positions(positions[bone]);
                channels.Add(new VectorChannel(bone, AnimationPath.Translation, AnimationInterpolation.Linear, [.. keys.Select(Time)], [.. keys.Select(key => positions[bone][key])]));
            }
            foreach (var bone in turned)
            {
                var keys = KeyReduction.Rotations(rotations[bone]);
                channels.Add(new RotationChannel(bone, AnimationInterpolation.Linear, [.. keys.Select(Time)], [.. keys.Select(key => rotations[bone][key])]));
            }
            // The length of a clip is that of its longest channel, and what stands still keeps only its first key.
            if (channels.Count > 0 && channels.Max(static channel => channel.Duration) < _clip.Duration)
                channels[^1] = channels[^1] switch
                {
                    RotationChannel still => still with { Times = [0, _clip.Duration], Values = [still.Values[0], still.Values[0]] },
                    VectorChannel still => still with { Times = [0, _clip.Duration], Values = [still.Values[0], still.Values[0]] },
                    var other => other,
                };
            return channels;

            float Time(int frame) => frame == frames ? _clip.Duration : _clip.Duration * frame / frames;
        }

        /// <summary>Whether the reference pose has the bone another way than the model at rest.</summary>
        private bool Differs(int bone) => MathF.Abs(Quaternion.Dot(_to._local[bone], Quaternion.Normalize(_to._rig.Rotation[bone]))) < 0.9999995f;

        /// <summary>Whether the clip turns the source of a bone, or one above it that the target has no bone for.</summary>
        private bool Driven(int bone)
        {
            var carrier = _to.Above(bone).Where(above => _follows[above] >= 0).Select(above => _follows[above]).DefaultIfEmpty(-1).First();
            return _from.Above(_follows[bone]).Prepend(_follows[bone]).TakeWhile(node => node != carrier).Any(node => _animated[node]);
        }

        private void Pose(float time)
        {
            _pose.Reset();
            _pose.Sample(_clip, time);
            foreach (var node in _from._order)
            {
                var parent = _from._rig.Parents[node];
                var turn = Quaternion.Normalize(_pose.Rotation[node]);
                _sourceTurn[node] = Quaternion.Normalize(parent < 0 ? turn : _sourceTurn[parent] * turn);
                _sourceWorld[node] = Place(_pose.Scale[node], turn, _pose.Translation[node]) * (parent < 0 ? Matrix4x4.Identity : _sourceWorld[parent]);
            }
            for (var node = 0; node < _follows.Length; node++)
                if (_follows[node] is >= 0 and var source) _turn[node] = Carry(_sourceTurn[source] * Quaternion.Inverse(_from._turn[source])) * _to._turn[node];

            var hips = _from._bones[HumanoidBone.Hips];
            var place = _to._hips + Vector3.Transform(_sourceWorld[hips].Translation - _from._hips, _across) * _ratio;
            var ground = default(Vector3);
            var heading = Quaternion.Identity;
            if (_root >= 0)
            {
                // The bone for root motion takes the way over the ground: from the one of the source, or from the hips.
                var carried = _sourceRoot >= 0 && _animated[_sourceRoot];
                var guide = carried ? _sourceRoot : hips;
                var way = Vector3.Transform(_sourceWorld[guide].Translation - (carried ? _from._place[guide] : _from._hips), _across) * _ratio;
                ground = carried ? way : way with { Y = 0 };
                heading = Carry(_sourceTurn[guide] * Quaternion.Inverse(_from._turn[guide]));
                if (!carried)
                {
                    var about = new Quaternion(0, heading.Y, 0, heading.W);
                    heading = about.LengthSquared() > 1e-8f ? Quaternion.Normalize(about) : Quaternion.Identity;
                }
            }
            Solve(place, ground, heading);
            if (!_to._plantFeet || !_whole) return;
            var bent = false;
            foreach (var side in Sides) bent |= Plant(side);
            if (bent) Solve(place, ground, heading);
        }

        /// <summary>A turn in the space of the source as one in the space of the target.</summary>
        private Quaternion Carry(Quaternion turn) => Quaternion.Normalize(_across * turn * _back);

        /// <summary>Works out the target from the turns that its bones take in the space of the model.</summary>
        private void Solve(Vector3 hipsPlace, Vector3 ground, Quaternion heading)
        {
            var hips = _to._bones[HumanoidBone.Hips];
            foreach (var node in _to._order)
            {
                var parent = _to._rig.Parents[node];
                var (above, aboveTurn) = parent < 0 ? (Matrix4x4.Identity, Quaternion.Identity) : (_world[parent], _turn[parent]);
                (_local[node], _translation[node]) = (_to._local[node], _to._rig.Translation[node]);
                if (node == _root) _local[node] = Quaternion.Normalize(Quaternion.Inverse(aboveTurn) * heading * _to._turn[node]);
                else if (_follows[node] >= 0) _local[node] = Quaternion.Normalize(Quaternion.Inverse(aboveTurn) * _turn[node]);
                if ((node == hips || node == _root) && Matrix4x4.Invert(above, out var into))
                    _translation[node] = Vector3.Transform(node == hips ? hipsPlace : _to._place[node] + ground, into);
                if (node == _root || _follows[node] < 0) _turn[node] = Quaternion.Normalize(aboveTurn * _local[node]);
                _world[node] = Place(_to._rig.Scale[node], _local[node], _translation[node]) * above;
            }
        }

        /// <summary>Bends a leg so that the foot is as far from where it stands in the reference pose as the source's, by the length of the legs.</summary>
        private bool Plant(HumanoidBone side)
        {
            if (!_to._bones.TryGetValue(side, out var upper) || !_to._bones.TryGetValue(side + 1, out var lower) || _follows[upper] < 0 || _follows[lower] < 0) return false;
            var (hip, knee, foot) = (_world[upper].Translation, _world[lower].Translation, _to.End(side, _feet, _world, _turn));
            var source = _from.End(side, _feet, _sourceWorld, _sourceTurn) - (_from.End(side, _feet) + _from._hips - _from._place[_from._bones[HumanoidBone.Hips]]);
            var goal = _to.End(side, _feet) + _to._hips - _to._place[_to._bones[HumanoidBone.Hips]] + Vector3.Transform(source, _across) * _ratio;
            var (thigh, shin) = (Vector3.Distance(hip, knee), Vector3.Distance(knee, foot));
            var reach = Vector3.Distance(hip, goal);
            if (thigh < 1e-5f || shin < 1e-5f || reach < 1e-5f || Vector3.Distance(foot, goal) < 1e-5f) return false;

            var axis = Vector3.Normalize(foot - hip);
            var bend = ConstrainedPose.Reject(knee - hip, axis);
            // A straight leg bends to the front.
            if (bend.Length() < 0.02f * thigh) bend = ConstrainedPose.Reject(Vector3.Transform(Vector3.UnitZ, _to._facing), axis);
            var towards = (goal - hip) / reach;
            bend = ConstrainedPose.Reject(Vector3.Transform(bend, ConstrainedPose.Between(axis, towards)), towards);
            if (bend.LengthSquared() < 1e-12f) return false;
            reach = Math.Clamp(reach, MathF.Abs(thigh - shin) + 1e-4f * thigh, 0.9999f * (thigh + shin));
            var along = (thigh * thigh + reach * reach - shin * shin) / (2 * reach);
            var bentKnee = hip + towards * along + Vector3.Normalize(bend) * MathF.Sqrt(MathF.Max(0, thigh * thigh - along * along));
            _turn[upper] = Quaternion.Normalize(ConstrainedPose.Between(Vector3.Normalize(knee - hip), Vector3.Normalize(bentKnee - hip)) * _turn[upper]);
            _turn[lower] = Quaternion.Normalize(ConstrainedPose.Between(Vector3.Normalize(foot - knee), Vector3.Normalize(hip + towards * reach - bentKnee)) * _turn[lower]);
            return true;
        }
    }

    /// <summary>The bone above the hips that carries root motion, or -1.</summary>
    private int Root => _rig.RootBone is >= 0 and var root && Above(_bones[HumanoidBone.Hips]).Contains(root) ? root : -1;

    /// <summary>How long the legs are: to the ankles, or to the ground for characters that have no bones there. 0 without legs.</summary>
    private float Legs(bool feet)
    {
        var lengths = Sides.Where(side => _bones.ContainsKey(side) && _bones.ContainsKey(side + 1)).Select(side =>
            Vector3.Distance(_place[_bones[side]], _place[_bones[side + 1]]) + Vector3.Distance(_place[_bones[side + 1]], End(side, feet))).ToArray();
        return lengths.Length > 0 ? lengths.Average() : 0;
    }

    /// <summary>The end of a leg in the reference pose.</summary>
    private Vector3 End(HumanoidBone side, bool feet) => feet ? _place[_bones[side + 2]] : _place[_bones[side + 1]] - new Vector3(0, Knee(side), 0);

    private Vector3 End(HumanoidBone side, bool feet, Matrix4x4[] world, Quaternion[] turn)
    {
        if (feet) return world[_bones[side + 2]].Translation;
        var lower = _bones[side + 1];
        return world[lower].Translation + Vector3.Transform(new Vector3(0, -Knee(side), 0), turn[lower] * Quaternion.Inverse(_turn[lower]));
    }

    /// <summary>How high a knee is over the ground.</summary>
    private float Knee(HumanoidBone side)
    {
        var (upper, lower) = (_bones[side], _bones[side + 1]);
        var high = _rig.RestPosition(lower).Y - Ground;
        // Without a mesh a shin counts as long as its thigh.
        return high > 0 ? high : Vector3.Distance(_place[upper], _place[lower]);
    }

    /// <summary>The lowest point of the mesh, or infinity without one.</summary>
    private float Ground => _ground ??= RagdollFit.Skin(_model, _rig).Values.SelectMany(static points => points).Select(static point => point.Y).DefaultIfEmpty(float.PositiveInfinity).Min();
    private float? _ground;
}
