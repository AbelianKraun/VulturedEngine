using System.Numerics;

namespace Vultured.Physics;

/// <summary>A procedural training mannequin and its matching ragdoll description.</summary>
public static class RagdollHumanoid
{
    private static readonly Quaternion Across = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
    private static readonly RagdollJointDescription Back = new(RagdollJointKind.D6, Vector3.UnitY, 0.35f, 0.35f, -0.28f, 0.28f);
    private static readonly RagdollJointDescription Shoulder = new(RagdollJointKind.D6, -Vector3.UnitY, 0.9f, 0.9f, -0.75f, 0.75f);
    private static readonly RagdollJointDescription Hip = new(RagdollJointKind.D6, -Vector3.UnitY, 1.05f, 0.65f, -0.55f, 0.55f);
    private static readonly RagdollJointDescription Elbow = new(RagdollJointKind.D6, Vector3.UnitX, 0.1f, 0.1f, -0.12f, 1.75f, Hinge: true);
    private static readonly RagdollJointDescription Knee = new(RagdollJointKind.D6, Vector3.UnitX, 0.1f, 0.1f, -1.65f, 0.10f, Hinge: true);

    private sealed record Bone(int Parent, Vector3 Origin, RagdollBoneDescription Body);

    private static readonly Bone[] Bones =
    [
        new(-1, new(0, 1.04f, 0), new("Pelvis", .135f, .43f, 11, new(0, .04f, 0), Across, KinematicWhenPowered: true)),
        new(0, new(0, 1.20f, 0), new("Spine", .125f, .29f, 7, new(0, .08f, 0), Quaternion.Identity, Back)),
        new(1, new(0, 1.46f, 0), new("Chest", .168f, .52f, 16, new(0, .07f, 0), Across, Back)),
        new(2, new(0, 1.71f, 0), new("Head", .125f, .30f, 4, new(0, .12f, 0), Quaternion.Identity,
            new(RagdollJointKind.Spherical, Vector3.UnitY, .5f, .55f))),
        new(2, new(-.335f, 1.56f, 0), new("UpperArm.L", .078f, .35f, 2.4f, new(-.026f, -.15f, 0), Quaternion.Identity, Shoulder)),
        new(4, new(-.39f, 1.25f, 0), new("LowerArm.L", .06f, .35f, 1.7f, new(0, -.14f, 0), Quaternion.Identity, Elbow)),
        new(2, new(.335f, 1.56f, 0), new("UpperArm.R", .078f, .35f, 2.4f, new(.026f, -.15f, 0), Quaternion.Identity, Shoulder)),
        new(6, new(.39f, 1.25f, 0), new("LowerArm.R", .06f, .35f, 1.7f, new(0, -.14f, 0), Quaternion.Identity, Elbow)),
        new(0, new(-.158f, .99f, 0), new("UpperLeg.L", .104f, .53f, 6, new(0, -.235f, 0), Quaternion.Identity, Hip)),
        new(8, new(-.158f, .51f, 0), new("LowerLeg.L", .083f, .55f, 3.5f, new(0, -.226f, 0), Quaternion.Identity, Knee)),
        new(0, new(.158f, .99f, 0), new("UpperLeg.R", .104f, .53f, 6, new(0, -.235f, 0), Quaternion.Identity, Hip)),
        new(10, new(.158f, .51f, 0), new("LowerLeg.R", .083f, .55f, 3.5f, new(0, -.226f, 0), Quaternion.Identity, Knee)),
    ];

    public static IReadOnlyList<RagdollBoneDescription> Description { get; } =
        Array.AsReadOnly(Bones.Select(bone => bone.Body).ToArray());

    public static ImportedModel Create(Vector4 armorColor)
    {
        var indices = Enumerable.Range(0, Bones.Length).ToArray();
        var nodes = Bones.Select((bone, index) => new ImportedNode(
            bone.Body.Bone, bone.Parent < 0 ? bone.Origin : bone.Origin - Bones[bone.Parent].Origin,
            Quaternion.Identity, Vector3.One, bone.Parent, indices.Where(child => Bones[child].Parent == index).ToArray(),
            -1, -1)).ToList();
        nodes.Add(new ImportedNode("Mannequin", Vector3.Zero, Quaternion.Identity, Vector3.One, -1, [], 0, 0));

        MeshData[] parts = [new(), new(), new(), new()];
        for (var i = 0; i < Bones.Length; i++)
        {
            var bone = Bones[i];
            var capsule = bone.Body;
            var shell = MeshData.Capsule(capsule.Radius, capsule.Length, 20, 6);
            Add(shell, i, i == 1 ? 1 : 0, capsule.Center, capsule.Rotation,
                i == 2 ? new(1, 1, .77f) : Vector3.One);
            if (bone.Parent >= 0)
                Add(MeshData.Sphere(capsule.Radius * .82f, 16, 8), i, 1, Vector3.Zero,
                    Quaternion.Identity, Vector3.One, (ushort)bone.Parent);
        }
        // Faceplate and lights face +Z. Boots and gloves are weighted to the lower limbs.
        Box(3, 1, new(0, .14f, .11f), new(.19f, .078f, .045f));
        Box(3, 2, new(-.045f, .146f, .137f), new(.044f, .021f, .009f));
        Box(3, 2, new(.045f, .146f, .137f), new(.044f, .021f, .009f));
        Box(2, 1, new(0, .072f, .136f), new(.175f, .10f, .052f));
        Box(2, 2, new(0, .074f, .166f), new(.11f, .027f, .009f));
        Box(0, 3, new(0, .044f, .128f), new(.11f, .069f, .035f));
        foreach (var arm in new[] { 5, 7 })
            Box(arm, 1, new(0, -.30f, 0), new(.103f, .091f, .108f));
        foreach (var leg in new[] { 9, 11 })
        {
            Box(leg, 1, new(0, -.444f, .045f), new(.164f, .096f, .235f));
            Box(leg, 3, new(0, -.424f, .134f), new(.132f, .046f, .060f));
        }

        return new ImportedModel("Ragdoll mannequin", nodes, [0, Bones.Length],
            [new("Mannequin", parts.Select((mesh, i) => new ImportedPrimitive(mesh, i)).ToArray())],
            [
                Material("Armor", armorColor, .35f, .36f),
                Material("Joints", new(.035f, .049f, .069f, 1), .2f, .42f),
                Material("Indicators", new(.22f, .88f, 1, 1), .1f, .28f, new(.14f, .66f, .85f)),
                Material("Trim", new(.96f, .67f, .29f, 1), .5f, .38f),
            ], [], [new("Humanoid", indices, Bones.Select(bone => Matrix4x4.CreateTranslation(-bone.Origin)).ToArray())],
            [CreateClip(walk: false), CreateClip(walk: true)]);

        void Box(int bone, int material, Vector3 center, Vector3 scale) =>
            Add(MeshData.Cube(), bone, material, center, Quaternion.Identity, scale);

        void Add(MeshData source, int bone, int material, Vector3 center, Quaternion rotation, Vector3 scale, ushort? blendParent = null)
        {
            var target = parts[material];
            var firstVertex = (uint)target.Vertices.Count;
            foreach (var vertex in source.Vertices)
            {
                var normal = Vector3.Normalize(Vector3.Transform(vertex.Normal / scale, rotation));
                var tangent = Vector3.Transform(new Vector3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z) * scale, rotation);
                var position = Bones[bone].Origin + center + Vector3.Transform(vertex.Position * scale, rotation);
                target.Vertices.Add(vertex with { Position = position, Normal = normal, Tangent = new(tangent, vertex.Tangent.W) });
                var parentWeight = blendParent.HasValue ? .5f : 0;
                target.SkinWeights.Add(new((ushort)bone, blendParent.GetValueOrDefault(), 0, 0, new(1 - parentWeight, parentWeight, 0, 0)));
            }
            foreach (var index in source.Indices) target.Indices.Add(firstVertex + index);
        }
    }

    private static ImportedMaterial Material(string name, Vector4 color, float metal, float roughness, Vector3? emission = null) =>
        new(name, color, -1, -1, -1, -1, -1, metal, roughness, null, emission, AlphaMode.Opaque, .5f);

    private static AnimationClip CreateClip(bool walk)
    {
        var duration = walk ? 1.2f : 2.4f;
        const int steps = 16;
        var times = Enumerable.Range(0, steps + 1).Select(i => duration * i / steps).ToArray();
        var phase = Enumerable.Range(0, steps + 1).Select(i => MathF.Tau * (i % steps) / steps).ToArray();
        var channels = new List<AnimationChannel>
        {
            new VectorChannel(0, AnimationPath.Translation, AnimationInterpolation.Linear, times,
                phase.Select(p => Bones[0].Origin + Vector3.UnitY *
                    (walk ? .036f * MathF.Abs(MathF.Sin(p)) : .008f * MathF.Sin(p))).ToArray()),
        };
        Tilt(1, Vector3.UnitZ, p => (walk ? .05f : .024f) * MathF.Sin(p));
        Tilt(2, Vector3.UnitY, p => (walk ? .11f : .05f) * MathF.Sin(p));
        Tilt(3, Vector3.UnitY, p => -.06f * MathF.Sin(p));
        for (var side = 0; side < 2; side++)
        {
            var sign = side == 0 ? 1 : -1;
            Tilt(4 + side * 2, Vector3.UnitX, p => walk ? -.33f * MathF.Sin(p) * sign : .035f * MathF.Sin(p) * sign);
            Tilt(5 + side * 2, Vector3.UnitX, p => .13f + (walk ? .24f * MathF.Max(0, -MathF.Sin(p) * sign) : 0));
            Tilt(8 + side * 2, Vector3.UnitX, p => walk ? .40f * MathF.Sin(p) * sign : 0);
            Tilt(9 + side * 2, Vector3.UnitX, p => walk ? -.58f * MathF.Max(0, MathF.Sin(p) * sign) : 0);
        }
        return new AnimationClip(walk ? "Walk" : "Idle", channels);

        void Tilt(int index, Vector3 axis, Func<float, float> angle) =>
            channels.Add(new RotationChannel(index, AnimationInterpolation.Linear, times,
                phase.Select(p => Quaternion.CreateFromAxisAngle(axis, angle(p))).ToArray()));
    }
}
