using System.Numerics;
using Vultured;

/// <summary>
/// A person built in code from its measures: bones named and turned the way the modelling programs do it, a mesh on them and
/// no clip at all. What it plays was made for somebody else.
/// </summary>
internal sealed record HumanoidFigure
{
    /// <summary>Broad, on short legs, modelled with the arms straight out and with the names of Mixamo.</summary>
    public static HumanoidFigure Stout { get; } = new()
    {
        Name = "Stout", Thigh = 0.25f, Shin = 0.23f, Trunk = 0.56f, Arm = 0.25f, Forearm = 0.22f, HalfHips = 0.13f, HalfShoulders = 0.27f, Girth = 1.35f, Head = 0.19f,
        Color = new(0.85f, 0.42f, 0.16f, 1),
    };

    /// <summary>Tall and thin, modelled with the arms halfway down, with the names of Unreal and a bone for root motion.</summary>
    public static HumanoidFigure Lanky { get; } = new()
    {
        Name = "Lanky", Thigh = 0.60f, Shin = 0.58f, Trunk = 0.62f, Arm = 0.36f, Forearm = 0.34f, HalfHips = 0.10f, HalfShoulders = 0.19f, Girth = 0.8f, Head = 0.13f, Droop = 0.85f, Rooted = true,
        Color = new(0.22f, 0.55f, 0.82f, 1),
    };

    public string Name { get; init; } = "";
    public float Thigh { get; init; }
    public float Shin { get; init; }
    public float Trunk { get; init; }
    public float Arm { get; init; }
    public float Forearm { get; init; }
    public float HalfHips { get; init; }
    public float HalfShoulders { get; init; }
    public float Girth { get; init; } = 1;
    public float Head { get; init; }
    /// <summary>How far the arms hang from straight out at rest, in radians.</summary>
    public float Droop { get; init; }
    public bool Rooted { get; init; }
    public Vector4 Color { get; init; } = Vector4.One;

    private sealed record Bone(string Name, int Parent, Vector3 From, Vector3 To, float Radius, int Paint);

    public ImportedModel Create()
    {
        const float ankle = 0.08f;
        var bones = new List<Bone>();
        var hips = new Vector3(0, ankle + Shin + Thigh, 0);
        var root = Rooted ? Add("root", -1, default, new(0, 0, 0.1f), 0, 0) : -1;
        var pelvis = Add(Rooted ? "pelvis" : "mixamorig:Hips", root, hips, hips + new Vector3(0, 0.25f * Trunk, 0), 0.13f, 1);
        var spine = Add(Rooted ? "spine_01" : "mixamorig:Spine", pelvis, bones[pelvis].To, hips + new Vector3(0, 0.55f * Trunk, 0), 0.115f, 0);
        var chest = Add(Rooted ? "spine_02" : "mixamorig:Spine1", spine, bones[spine].To, hips + new Vector3(0, Trunk, 0), 0.14f, 0);
        var neck = Add(Rooted ? "neck_01" : "mixamorig:Neck", chest, bones[chest].To, bones[chest].To + new Vector3(0, 0.07f, 0), 0.05f, 1);
        Add(Rooted ? "head" : "mixamorig:Head", neck, bones[neck].To, bones[neck].To + new Vector3(0, 1.9f * Head, 0), Head / Girth, 0);
        foreach (var side in new[] { 1, -1 })
        {
            var shoulder = bones[chest].To - new Vector3(0, 0.05f, 0);
            var clavicle = Add(Limb("clavicle", "Shoulder"), chest, shoulder with { X = 0.05f * side }, shoulder with { X = HalfShoulders * side }, 0.055f, 1);
            var way = new Vector3(side * MathF.Cos(Droop), -MathF.Sin(Droop), 0);
            var upper = Add(Limb("upperarm", "Arm"), clavicle, bones[clavicle].To, bones[clavicle].To + way * Arm, 0.06f, 0);
            var lower = Add(Limb("lowerarm", "ForeArm"), upper, bones[upper].To, bones[upper].To + way * Forearm, 0.048f, 0);
            Add(Limb("hand", "Hand"), lower, bones[lower].To, bones[lower].To + way * 0.14f, 0.05f, 1);
            var thigh = Add(Limb("thigh", "UpLeg"), pelvis, hips with { X = HalfHips * side }, new Vector3(HalfHips * side, ankle + Shin, 0), 0.085f, 0);
            var calf = Add(Limb("calf", "Leg"), thigh, bones[thigh].To, new Vector3(HalfHips * side, ankle, 0), 0.066f, 0);
            var foot = Add(Limb("foot", "Foot"), calf, bones[calf].To, new Vector3(HalfHips * side, 0.05f * Girth, 0.13f), 0.05f, 1);
            Add(Limb("ball", "ToeBase"), foot, bones[foot].To, bones[foot].To + new Vector3(0, 0, 0.07f), 0.035f, 1);

            string Limb(string unreal, string mixamo) => Rooted ? $"{unreal}_{(side > 0 ? 'l' : 'r')}" : $"mixamorig:{(side > 0 ? "Left" : "Right")}{mixamo}";
        }

        // Each bone points along its own Y axis, as in Blender.
        var turns = bones.Select(static bone => Along(Vector3.Normalize(bone.To - bone.From))).ToArray();
        var rests = bones.Select((bone, index) => Matrix4x4.CreateFromQuaternion(turns[index]) * Matrix4x4.CreateTranslation(bone.From)).ToArray();
        var inverses = rests.Select(static rest => Matrix4x4.Invert(rest, out var inverse) ? inverse : throw new InvalidOperationException()).ToArray();
        var nodes = bones.Select((bone, index) => new ImportedNode(bone.Name, bone.Parent < 0 ? bone.From : Vector3.Transform(bone.From, inverses[bone.Parent]),
            bone.Parent < 0 ? turns[index] : Quaternion.Normalize(Quaternion.Inverse(turns[bone.Parent]) * turns[index]), Vector3.One, bone.Parent,
            [.. Enumerable.Range(0, bones.Count).Where(child => bones[child].Parent == index)], -1, -1)).ToList();
        nodes.Add(new(Name, default, Quaternion.Identity, Vector3.One, -1, [], 0, 0));

        MeshData[] meshes = [new(), new(), new()];
        for (var index = 0; index < bones.Count; index++)
        {
            var bone = bones[index];
            if (bone.Radius == 0) continue;
            var (radius, length) = (bone.Radius * Girth, Vector3.Distance(bone.From, bone.To));
            Put(MeshData.Capsule(radius, MathF.Max(length + radius, 2.01f * radius), 20, 6), meshes[bone.Paint], (ushort)index, turns[index], (bone.From + bone.To) / 2, Vector3.One);
        }
        var face = bones.FindIndex(static bone => bone.Name is "head" or "mixamorig:Head");
        Put(MeshData.Cube(), meshes[2], (ushort)face, Quaternion.Identity, (bones[face].From + bones[face].To) / 2 + new Vector3(0, 0.1f * Head, 0.85f * Head), new(1.1f * Head, 0.35f * Head, 0.4f * Head));

        return new(Name, nodes, [0, bones.Count], [new(Name, [.. meshes.Select((mesh, index) => new ImportedPrimitive(mesh, index))])],
            [Paint("Suit", Color), Paint("Trim", new(0.09f, 0.1f, 0.13f, 1)), Paint("Visor", new(0.95f, 0.85f, 0.4f, 1))], [],
            [new("Body", [.. Enumerable.Range(0, bones.Count)], inverses)], []);

        int Add(string name, int parent, Vector3 from, Vector3 to, float radius, int paint)
        {
            bones.Add(new(name, parent, from, to, radius, paint));
            return bones.Count - 1;
        }

        static ImportedMaterial Paint(string name, Vector4 color) => new(name, color, -1, -1, -1, -1, -1, 0.1f, 0.5f, null, null, AlphaMode.Opaque, 0.5f);

        static Quaternion Along(Vector3 way) => way.Y < -0.999f ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI)
            : Quaternion.Normalize(new Quaternion(Vector3.Cross(Vector3.UnitY, way), 1 + way.Y));

        static void Put(MeshData shape, MeshData mesh, ushort bone, Quaternion turn, Vector3 center, Vector3 scale)
        {
            var first = (uint)mesh.Vertices.Count;
            foreach (var vertex in shape.Vertices)
            {
                var tangent = Vector3.Transform(new Vector3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z), turn);
                mesh.Vertices.Add(vertex with { Position = center + Vector3.Transform(vertex.Position * scale, turn), Normal = Vector3.Normalize(Vector3.Transform(vertex.Normal / scale, turn)), Tangent = new(tangent, vertex.Tangent.W) });
                mesh.SkinWeights.Add(new(bone, 0, 0, 0, Vector4.UnitX));
            }
            foreach (var index in shape.Indices) mesh.Indices.Add(first + index);
        }
    }
}
