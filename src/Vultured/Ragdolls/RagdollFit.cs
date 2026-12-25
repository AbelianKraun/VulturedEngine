using System.Numerics;
using Vultured.Physics;

namespace Vultured;

/// <summary>What <see cref="RagdollFit.Create"/> is told beside the model.</summary>
public sealed record RagdollFitOptions
{
    /// <summary>
    /// The bones to use for the parts of the body, in place of what <see cref="RagdollFit.FindBones"/> says. A part left out
    /// gets no body. Null finds them.
    /// </summary>
    public IReadOnlyDictionary<RagdollPart, string>? Bones { get; init; }
    /// <summary>Kilograms of the whole character. Null weighs the shapes.</summary>
    public float? Mass { get; init; }
    /// <summary>Kilograms per cubic metre while <see cref="Mass"/> is null. A person has about 985.</summary>
    public float Density { get; init; } = 985;
}

/// <summary>
/// Makes ragdolls from models: finds the main bones, sizes a body to the skin each one moves, weighs it by its volume and
/// limits every joint the way that part of a person bends.
/// </summary>
public static class RagdollFit
{
    /// <summary>The lightest bone, as a share of the whole. A joint between very unequal bodies shakes.</summary>
    private const float LeastMass = 0.012f;
    /// <summary>Bones that end up closer than this share of the model's height at rest pass through each other.</summary>
    private const float Touching = 0.01f;
    /// <summary>How much of the shapes around it a body fills.</summary>
    private const float Filled = 0.7f;

    /// <summary>
    /// The bones of <paramref name="model"/> that are parts of a body, from their names and the hierarchy. It reads the names
    /// that Mixamo, Unreal, Blender, 3ds Max Biped and VRM give, and others that say the part in English. Empty where it finds none.
    /// </summary>
    public static Dictionary<RagdollPart, string> FindBones(ImportedModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var rig = new AnimationRig(model);
        return RagdollBones.Find(rig).ToDictionary(entry => entry.Key, entry => rig.Names[entry.Value]);
    }

    /// <summary>
    /// The ragdoll of <paramref name="model"/> in its rest pose. A model without the parts of a body, such as a snake, gets a
    /// body for each larger bone and joints that bend the same way to every side.
    /// </summary>
    /// <exception cref="ArgumentException">A bone does not exist or carries two parts, the bones hang from no common one, or fewer than two are left.</exception>
    public static RagdollProfile Create(ImportedModel model, RagdollFitOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        options ??= new();
        if (!(options.Density > 0) || options.Mass is <= 0) throw new ArgumentException("A ragdoll needs a positive mass and density.", nameof(options));
        var rig = new AnimationRig(model);
        var parts = options.Bones is { } given ? Named(rig, given) : RagdollBones.Find(rig);
        var skin = Skin(model, rig);
        var whole = skin.Values.SelectMany(static points => points).Aggregate(Aabb.Empty, static (box, point) => box.Encapsulate(point));
        if (whole.IsEmpty) throw new ArgumentException("The model has no mesh to size the bodies by.");
        var height = MathF.Max(whole.Size.X, MathF.Max(whole.Size.Y, whole.Size.Z));
        var chosen = parts.Count >= 2 ? parts.ToDictionary(entry => entry.Value, entry => entry.Key) : Larger(rig, skin, height);
        if (chosen.Count < 2) throw new ArgumentException("A ragdoll needs at least two bones that move a mesh.");
        if (chosen.Count > RagdollProfile.MaxBones) throw new ArgumentException($"A ragdoll has at most {RagdollProfile.MaxBones} bones. Name the ones to use.");

        var tops = chosen.Keys.Where(bone => Carrier(rig, chosen, bone) < 0).ToArray();
        if (tops.Length != 1)
            throw new ArgumentException($"The bones {string.Join(", ", tops.Select(bone => $"'{rig.Names[bone]}'"))} hang from no common one. Give the ragdoll a pelvis above them.");
        var repeated = chosen.Keys.FirstOrDefault(bone => rig.Names.Count(name => name == rig.Names[bone]) > 1, -1);
        if (repeated >= 0) throw new ArgumentException($"The model has more than one bone called '{rig.Names[repeated]}'.");

        var held = Hand(rig, chosen, skin, tops[0]);
        var body = new Body(rig, chosen, held, height);
        var bones = chosen.Keys.OrderBy(bone => Depth(rig, bone)).ThenBy(static bone => bone).Select(bone => body.Make(bone)).ToArray();
        var weights = bones.Select(bone => Volume(bone) * options.Density * Filled).ToArray();
        var total = weights.Sum();
        var most = options.Mass ?? total;
        for (var index = 0; index < bones.Length; index++)
            bones[index] = bones[index] with { Mass = MathF.Round(MathF.Max(weights[index] / total, LeastMass) * most, 3) is > 0 and var mass ? mass : 0.001f };
        var profile = new RagdollProfile { Forward = body.Forward, Bones = bones, Ignored = Overlaps(rig, chosen, bones, height * Touching) };
        profile.Validate();
        return profile;
    }

    private static Dictionary<RagdollPart, int> Named(AnimationRig rig, IReadOnlyDictionary<RagdollPart, string> given)
    {
        var parts = new Dictionary<RagdollPart, int>();
        foreach (var (part, name) in given)
        {
            if (string.IsNullOrEmpty(name)) continue;
            if (part == RagdollPart.Other || !Enum.IsDefined(part)) throw new ArgumentException("Give the bone of a known part.");
            var bone = rig.Find(name);
            if (bone < 0) throw new ArgumentException($"The model has no bone '{name}' for {part}.");
            if (parts.ContainsValue(bone)) throw new ArgumentException($"The bone '{name}' cannot be two parts.");
            parts[part] = bone;
        }
        return parts;
    }

    /// <summary>The way a character looks: across its hips and shoulders, and towards the toes of its feet.</summary>
    internal static Vector3 Forward(ImportedModel model, AnimationRig rig, Dictionary<RagdollPart, int> parts)
    {
        if (parts.Count == 0) return Vector3.UnitZ;
        var chosen = parts.ToDictionary(entry => entry.Value, entry => entry.Key);
        var skin = Skin(model, rig);
        var whole = skin.Values.SelectMany(static points => points).Concat(chosen.Keys.Select(rig.RestPosition)).Aggregate(Aabb.Empty, static (box, point) => box.Encapsulate(point));
        var top = chosen.Keys.First(bone => Carrier(rig, chosen, bone) < 0);
        return new Body(rig, chosen, Hand(rig, chosen, skin, top), MathF.Max(whole.Size.X, MathF.Max(whole.Size.Y, whole.Size.Z))).Forward;
    }

    /// <summary>The vertices each bone moves most, in the space of the model at rest.</summary>
    internal static Dictionary<int, List<Vector3>> Skin(ImportedModel model, AnimationRig rig)
    {
        var skin = new Dictionary<int, List<Vector3>>();
        for (var id = 0; id < model.Nodes.Count; id++)
        {
            var node = model.Nodes[id];
            if (node.Mesh < 0) continue;
            foreach (var part in model.Meshes[node.Mesh].Primitives)
            {
                if (node.Skin < 0)
                {
                    Points(id).AddRange(part.Data.Vertices.Select(vertex => Vector3.Transform(vertex.Position, Rest(rig, id))));
                    continue;
                }
                var joints = model.Skins[node.Skin];
                var places = joints.Joints.Select((joint, index) => joints.InverseBindMatrices[index] * Rest(rig, joint)).ToArray();
                for (var index = 0; index < Math.Min(part.Data.Vertices.Count, part.Data.SkinWeights.Count); index++)
                {
                    var weights = part.Data.SkinWeights[index];
                    var slot = 0;
                    for (var other = 1; other < 4; other++)
                        if (weights.Weights[other] > weights.Weights[slot]) slot = other;
                    var joint = weights.Joint(slot);
                    if (joint < places.Length) Points(joints.Joints[joint]).Add(Vector3.Transform(part.Data.Vertices[index].Position, places[joint]));
                }
            }
        }
        foreach (var bone in skin.Keys.ToArray())
            if (HitboxFit.Loose.Any(word => rig.Names[bone].Contains(word, StringComparison.OrdinalIgnoreCase))) skin.Remove(bone);
        return skin;

        List<Vector3> Points(int bone) => skin.TryGetValue(bone, out var points) ? points : skin[bone] = [];
    }

    /// <summary>The bones of a model that is no person: each that moves a fair share of the mesh.</summary>
    private static Dictionary<int, RagdollPart> Larger(AnimationRig rig, Dictionary<int, List<Vector3>> skin, float height)
    {
        var bones = skin.Where(entry => HitboxFit.Trimmed(entry.Value).Size is var size && MathF.Max(size.X, MathF.Max(size.Y, size.Z)) >= height * 0.06f)
            .OrderByDescending(entry => HitboxFit.Trimmed(entry.Value).Size.Length()).Take(RagdollProfile.MaxBones - 1).ToDictionary(entry => entry.Key, _ => RagdollPart.Other);
        // Two limbs of a body that has no skin of its own still hang from it.
        while (bones.Keys.Where(bone => Carrier(rig, bones, bone) < 0).ToArray() is { Length: > 1 } tops)
        {
            var shared = Above(rig, tops[0]).Where(above => tops.All(top => Above(rig, top).Contains(above))).DefaultIfEmpty(-1).First();
            if (shared < 0 || !bones.TryAdd(shared, RagdollPart.Other)) break;
        }
        return bones;
    }

    /// <summary>Gives the skin of every bone to the nearest one above it that has a body.</summary>
    private static Dictionary<int, List<Vector3>> Hand(AnimationRig rig, Dictionary<int, RagdollPart> chosen, Dictionary<int, List<Vector3>> skin, int top)
    {
        var held = chosen.Keys.ToDictionary(bone => bone, _ => new List<Vector3>());
        foreach (var (bone, points) in skin)
            held[chosen.ContainsKey(bone) ? bone : Carrier(rig, chosen, bone) is >= 0 and var carrier ? carrier : top].AddRange(points);
        return held;
    }

    private static RagdollPair[] Overlaps(AnimationRig rig, Dictionary<int, RagdollPart> chosen, RagdollBone[] bones, float margin)
    {
        var placed = bones.Select(bone =>
        {
            var node = rig.Find(bone.Bone);
            var (own, turn) = (bone.Rounded, rig.RestRotation(node));
            return (Node: node, Shape: new RoundedBox(rig.RestPosition(node) + Vector3.Transform(own.Center, turn), Quaternion.Normalize(turn * own.Rotation), own.Half, own.Radius + margin / 2));
        }).ToArray();
        var pairs = new List<RagdollPair>();
        for (var a = 0; a < bones.Length; a++)
            for (var b = a + 1; b < bones.Length; b++)
            {
                // A joint already keeps the two apart.
                if (Carrier(rig, chosen, placed[a].Node) == placed[b].Node || Carrier(rig, chosen, placed[b].Node) == placed[a].Node) continue;
                if (placed[a].Shape.Overlaps(placed[b].Shape)) pairs.Add(new(bones[a].Bone, bones[b].Bone));
            }
        return [.. pairs];
    }

    private static float Volume(RagdollBone bone) => bone.Shape == RagdollShape.Box ? bone.BoxSize.X * bone.BoxSize.Y * bone.BoxSize.Z
        : MathF.PI * bone.Radius * bone.Radius * (bone.Height - 2f / 3 * bone.Radius);

    private static IEnumerable<int> Above(AnimationRig rig, int bone)
    {
        for (var above = rig.Parents[bone]; above >= 0; above = rig.Parents[above]) yield return above;
    }

    private static int Depth(AnimationRig rig, int bone) => Above(rig, bone).Count();

    /// <summary>The nearest bone above that has a body, or -1.</summary>
    private static int Carrier(AnimationRig rig, Dictionary<int, RagdollPart> chosen, int bone) => Above(rig, bone).Where(chosen.ContainsKey).DefaultIfEmpty(-1).First();

    private static Matrix4x4 Rest(AnimationRig rig, int bone) => Matrix4x4.CreateScale(rig.Scale[bone]) * Matrix4x4.CreateFromQuaternion(rig.Rotation[bone])
        * Matrix4x4.CreateTranslation(rig.Translation[bone]) * rig.ParentRest(bone);

    /// <summary>One character on the way to a profile. Directions and places are in the space of the model at rest.</summary>
    private sealed class Body
    {
        private readonly AnimationRig _rig;
        private readonly Dictionary<int, RagdollPart> _chosen;
        private readonly Dictionary<RagdollPart, int> _bones;
        private readonly Dictionary<int, List<Vector3>> _skin;
        private readonly float _height;
        /// <summary>From the right of the character to its left.</summary>
        private readonly Vector3 _across;

        public Vector3 Forward { get; }

        public Body(AnimationRig rig, Dictionary<int, RagdollPart> chosen, Dictionary<int, List<Vector3>> skin, float height)
        {
            (_rig, _chosen, _skin, _height) = (rig, chosen, skin, height);
            _bones = chosen.Where(entry => entry.Value != RagdollPart.Other).ToDictionary(entry => entry.Value, entry => entry.Key);
            var across = Apart(RagdollPart.LeftUpperLeg, RagdollPart.RightUpperLeg) + Apart(RagdollPart.LeftUpperArm, RagdollPart.RightUpperArm);
            across.Y = 0;
            across = across.LengthSquared() > 1e-8f * height * height ? Vector3.Normalize(across) : Vector3.UnitX;
            var forward = Vector3.Cross(across, Vector3.UnitY);
            // Rigs exist with their sides swapped, and feet do not lie.
            if (Feet(forward) < 0) forward = -forward;
            (Forward, _across) = (Tidy(forward), Vector3.Cross(Vector3.UnitY, forward));
        }

        public RagdollBone Make(int bone)
        {
            var part = _chosen[bone];
            var shape = Shape(bone, part);
            return shape with { Bone = _rig.Names[bone], Part = part, Joint = Carrier(_rig, _chosen, bone) < 0 ? null : Joint(bone, part) };
        }

        private Vector3 Place(int bone) => _rig.RestPosition(bone);

        private Vector3 Apart(RagdollPart left, RagdollPart right) =>
            _bones.TryGetValue(left, out var a) && _bones.TryGetValue(right, out var b) ? Place(a) - Place(b) : default;

        /// <summary>How far the feet stick out along a direction from the ankles.</summary>
        private float Feet(Vector3 forward)
        {
            var (reach, least) = (0f, 0.01f * _height);
            foreach (var (foot, shin) in new[] { (RagdollPart.LeftFoot, RagdollPart.LeftLowerLeg), (RagdollPart.RightFoot, RagdollPart.RightLowerLeg) })
            {
                if (!_bones.TryGetValue(foot, out var bone) && !_bones.TryGetValue(shin, out bone)) continue;
                var points = _skin[bone];
                if (points.Count == 0) continue;
                var ground = points.Min(static point => point.Y);
                var sole = points.Where(point => point.Y < ground + 0.05f * _height).Select(point => Vector3.Dot(point - Place(bone), forward)).ToArray();
                reach += sole.Max() + sole.Min();
            }
            return MathF.Abs(reach) < least ? 0 : reach;
        }

        /// <summary>Where the bone goes: to the next one with a body, or through the skin it holds.</summary>
        private (Vector3 Way, float? Length) Along(int bone, RagdollPart part)
        {
            RagdollPart? next = part switch
            {
                RagdollPart.LeftUpperArm => RagdollPart.LeftLowerArm, RagdollPart.LeftLowerArm => RagdollPart.LeftHand,
                RagdollPart.RightUpperArm => RagdollPart.RightLowerArm, RagdollPart.RightLowerArm => RagdollPart.RightHand,
                RagdollPart.LeftUpperLeg => RagdollPart.LeftLowerLeg, RagdollPart.LeftLowerLeg => RagdollPart.LeftFoot,
                RagdollPart.RightUpperLeg => RagdollPart.RightLowerLeg, RagdollPart.RightLowerLeg => RagdollPart.RightFoot,
                RagdollPart.Neck => RagdollPart.Head, _ => null,
            };
            var children = _chosen.Keys.Where(other => Carrier(_rig, _chosen, other) == bone).ToArray();
            var child = next is { } known && _bones.TryGetValue(known, out var found) ? found : part == RagdollPart.Other && children.Length == 1 ? children[0] : -1;
            if (child >= 0 && Place(child) - Place(bone) is var way && way.Length() > 0.01f * _height) return (Vector3.Normalize(way), way.Length());
            var points = _skin[bone];
            if (points.Count == 0) return (part is RagdollPart.Other or RagdollPart.Head or RagdollPart.Neck ? Vector3.UnitY : -Vector3.UnitY, null);
            var middle = points.Aggregate(Vector3.Zero, static (sum, point) => sum + point) / points.Count - Place(bone);
            // The far end of a limb is on the side its skin is on.
            return (middle.Length() > 0.01f * _height ? Vector3.Normalize(middle) : Vector3.UnitY, null);
        }

        private RagdollBone Shape(int bone, RagdollPart part)
        {
            var points = _skin[bone];
            var turn = Quaternion.Inverse(_rig.RestRotation(bone));
            var (way, length) = Along(bone, part);
            if (points.Count == 0)
            {
                // A bone without skin still needs something to weigh and to hit.
                var thick = 0.03f * _height;
                var tall = MathF.Max(2 * thick, length ?? 0);
                return Tidy(new RagdollBone { Radius = thick, Height = tall, Offset = Vector3.Transform(way * (tall / 2 - (length is null ? thick : 0)), turn), OffsetRotation = turn * HitboxFit.Turn(way) });
            }
            var own = points.Select(point => Vector3.Transform(point - Place(bone), turn)).ToList();
            if (part is RagdollPart.Pelvis or RagdollPart.Spine or RagdollPart.Chest or RagdollPart.LeftFoot or RagdollPart.RightFoot)
            {
                var box = ColliderFit.ToMesh(new() { Shape = BodyShape.Box, OffsetRotation = turn }, HitboxFit.Mesh(own, turn));
                return Tidy(new RagdollBone().With(box with { BoxSize = Vector3.Max(box.BoxSize, new(0.01f * _height)) }));
            }
            // Turned in the space of the model, so that the axes of the skeleton do not matter to the size.
            var along = turn * HitboxFit.Turn(part == RagdollPart.Head ? Vector3.UnitY : way);
            var bar = ColliderFit.ToMesh(new() { Shape = BodyShape.Capsule, OffsetRotation = along }, HitboxFit.Mesh(own, along, limb: true));
            bar = bar with { Radius = MathF.Max(bar.Radius, 0.005f * _height) };
            if (part is not (RagdollPart.Head or RagdollPart.Other) || length is not null)
            {
                // The skin of a shoulder runs into the chest. The body of the arm ends at its joints.
                var place = Vector3.Transform(bar.Offset, Quaternion.Conjugate(along));
                var top = place.Y + bar.Height / 2;
                var reach = length ?? top;
                var (low, high) = (MathF.Max(place.Y - bar.Height / 2, -0.25f * bar.Radius), MathF.Min(top, reach + 0.25f * bar.Radius));
                if (high - low < 2 * bar.Radius) bar = bar with { Radius = MathF.Max(0.005f * _height, MathF.Max(high - low, 0.5f * reach) / 2) };
                bar = bar with { Height = MathF.Max(2 * bar.Radius, high - low), Offset = Vector3.Transform(place with { Y = (low + high) / 2 }, along) };
            }
            return Tidy(new RagdollBone().With(bar with { Height = MathF.Max(bar.Height, 2 * bar.Radius) }));
        }

        private RagdollJoint Joint(int bone, RagdollPart part)
        {
            var way = Along(bone, part).Way;
            switch (part)
            {
                case RagdollPart.LeftLowerArm or RagdollPart.RightLowerArm:
                    return Hinge(bone, way, Forward, 145);
                case RagdollPart.LeftLowerLeg or RagdollPart.RightLowerLeg:
                    return Hinge(bone, way, -Forward, 140);
                case RagdollPart.LeftUpperArm or RagdollPart.RightUpperArm:
                {
                    // An arm reaches its side, ahead and down, and only half as far behind or over the head.
                    var side = Outwards(bone);
                    return Ball(bone, way, Vector3.Normalize(0.65f * side + 0.6f * Forward - 0.45f * Vector3.UnitY), Forward, 80, 80, 50);
                }
                case RagdollPart.LeftUpperLeg or RagdollPart.RightUpperLeg:
                    return Ball(bone, way, Vector3.Normalize(-0.8f * Vector3.UnitY + 0.58f * Forward + 0.12f * Outwards(bone)), _across, 62, 28, 25);
                case RagdollPart.LeftHand or RagdollPart.RightHand: return Ball(bone, way, way, Vector3.Cross(way, Forward), 45, 25, 20);
                case RagdollPart.LeftFoot or RagdollPart.RightFoot: return Ball(bone, -Vector3.UnitY, -Vector3.UnitY, _across, 28, 12, 12);
                case RagdollPart.Spine or RagdollPart.Chest: return Ball(bone, Vector3.UnitY, Vector3.UnitY, _across, 22, 16, 16);
                case RagdollPart.Neck: return Ball(bone, Vector3.UnitY, Vector3.UnitY, _across, 22, 18, 25);
                case RagdollPart.Head: return Ball(bone, Vector3.UnitY, Vector3.UnitY, _across, 32, 25, 40);
                default: return Ball(bone, way, way, MathF.Abs(way.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, 35, 35, 25);
            }
        }

        private Vector3 Outwards(int bone) => Vector3.Dot(Place(bone) - Place(Carrier(_rig, _chosen, bone)), _across) < 0 ? -_across : _across;

        /// <summary>A joint about one axis that takes the bone from straight on towards <paramref name="bends"/>.</summary>
        private RagdollJoint Hinge(int bone, Vector3 way, Vector3 bends, float most)
        {
            var above = Vector3.Normalize(Place(bone) - Place(Carrier(_rig, _chosen, bone)));
            var axis = Vector3.Cross(way, bends);
            axis = axis.LengthSquared() > 0.01f ? Vector3.Normalize(axis) : _across;
            // A limb that is bent at rest shows the axis it bends about.
            var shown = Vector3.Cross(above, way);
            if (shown.Length() > 0.17f && Vector3.Dot(shown, axis) > 0.5f * shown.Length()) axis = Vector3.Normalize(shown);
            var bent = float.RadiansToDegrees(MathF.Atan2(Vector3.Dot(Vector3.Cross(above, way), axis), Vector3.Dot(above, way)));
            bent = Math.Clamp(bent, -30, most - 30);
            var back = Quaternion.Inverse(_rig.RestRotation(bone));
            return new() { Axis = Tidy(Vector3.Transform(axis, back)), SwingAxis = Tidy(Vector3.Transform(way, back)), TwistMin = MathF.Round(-4 - bent), TwistMax = MathF.Round(most - bent), SwingY = 6, SwingZ = 6 };
        }

        /// <summary>A joint that swings the bone around <paramref name="middle"/>.</summary>
        private RagdollJoint Ball(int bone, Vector3 way, Vector3 middle, Vector3 swing, float swingY, float swingZ, float twist)
        {
            var rest = _rig.RestRotation(bone);
            var back = Quaternion.Inverse(rest);
            return new()
            {
                Axis = Tidy(Vector3.Transform(way, back)), SwingAxis = Tidy(Vector3.Transform(swing, back)),
                Center = Tidy(Quaternion.Normalize(back * ConstrainedPose.Between(way, middle) * rest)),
                TwistMin = -twist, TwistMax = twist, SwingY = swingY, SwingZ = swingZ,
            };
        }

        // Files that people read and compare need no seventh digit.
        private static Vector3 Tidy(Vector3 value) => new(Tidy(value.X), Tidy(value.Y), Tidy(value.Z));
        private static float Tidy(float value) => MathF.Round(value, 4) + 0f;
        private static Quaternion Tidy(Quaternion value) => new(MathF.Round(value.X, 5) + 0f, MathF.Round(value.Y, 5) + 0f, MathF.Round(value.Z, 5) + 0f, MathF.Round(value.W, 5) + 0f);
        private static RagdollBone Tidy(RagdollBone bone) => bone with
        {
            Radius = MathF.Max(0.001f, Tidy(bone.Radius)), Height = MathF.Max(2 * MathF.Max(0.001f, Tidy(bone.Radius)), Tidy(bone.Height)), BoxSize = Vector3.Max(new(0.001f), Tidy(bone.BoxSize)),
            Offset = Tidy(bone.Offset), OffsetRotation = Tidy(bone.OffsetRotation),
        };
    }
}
