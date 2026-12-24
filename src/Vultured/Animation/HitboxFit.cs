using System.Numerics;
using Vultured.Physics;

namespace Vultured;

/// <summary>Makes hitboxes from a model: one for each larger bone, sized to the skin the bone moves.</summary>
public static class HitboxFit
{
    /// <summary>Bones whose skin measures less than this share of the model go with the bone above them.</summary>
    private const float SmallestShare = 0.05f;
    /// <summary>Share of the vertices at each end that a shape leaves out, since the skin of a joint reaches into its neighbours.</summary>
    private const float Trim = 0.02f;

    /// <summary>Share of the skin of a limb that its capsule is as thick as.</summary>
    private const float LimbShare = 0.9f;

    internal static readonly string[] Details = ["finger", "thumb", "index", "middle", "ring", "pinky", "little", "toe", "eye", "jaw", "brow", "lip", "tongue", "teeth", "twist", "roll"];
    internal static readonly string[] Loose = ["hair", "cape", "cloth", "skirt", "ponytail", "strap", "ribbon", "scarf"];

    /// <summary>
    /// The hitboxes of <paramref name="model"/> at rest: a sphere for the head, boxes for the trunk and capsules for the
    /// limbs, each named after its bone and in a group of <see cref="HitboxGroups"/> guessed from the names. Fingers, toes
    /// and other small bones count with the bone above them; hair and cloth are left out. A model without a skin gets one
    /// box for each node with a mesh.
    /// </summary>
    public static HitboxSettings[] ToModel(ImportedModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var rig = new AnimationRig(model);
        var bones = new Dictionary<int, List<Vector3>>();
        for (var id = 0; id < model.Nodes.Count; id++)
        {
            var node = model.Nodes[id];
            if (node.Mesh < 0) continue;
            foreach (var part in model.Meshes[node.Mesh].Primitives)
                if (node.Skin >= 0) Gather(model.Skins[node.Skin], part.Data);
                else Points(id).AddRange(part.Data.Vertices.Select(vertex => vertex.Position));
        }

        // To the metres and the axes the settings use: the bone's own, without its scale.
        foreach (var (bone, points) in bones)
        {
            var scale = Scale(bone);
            for (var index = 0; index < points.Count; index++) points[index] *= scale;
        }
        var whole = bones.SelectMany(entry => entry.Value.Select(point => ToModelSpace(entry.Key, point))).Aggregate(Aabb.Empty, static (box, point) => box.Encapsulate(point));
        var smallest = whole.IsEmpty ? 0 : MathF.Max(whole.Size.X, MathF.Max(whole.Size.Y, whole.Size.Z)) * SmallestShare;

        // From the tips up, so that a hand has its fingers before anyone looks at its size.
        foreach (var bone in bones.Keys.OrderByDescending(Depth).ToArray())
        {
            if (Says(bone, Loose))
            {
                bones.Remove(bone);
                continue;
            }
            var size = Trimmed(bones[bone]).Size;
            if (!Says(bone, Details) && MathF.Max(size.X, MathF.Max(size.Y, size.Z)) >= smallest) continue;
            var above = rig.Parents[bone];
            while (above >= 0 && !bones.ContainsKey(above)) above = rig.Parents[above];
            if (above < 0) continue;
            if (Matrix4x4.Invert(Frame(above), out var back))
                bones[above].AddRange(bones[bone].Select(point => Vector3.Transform(ToModelSpace(bone, point), back)));
            bones.Remove(bone);
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        return [.. bones.Where(entry => entry.Value.Count > 0).OrderBy(entry => entry.Key).Select(entry => Fit(entry.Key, entry.Value))];

        void Gather(ImportedSkin skin, MeshData mesh)
        {
            for (var index = 0; index < Math.Min(mesh.Vertices.Count, mesh.SkinWeights.Count); index++)
            {
                var weights = mesh.SkinWeights[index];
                var slot = 0;
                for (var other = 1; other < 4; other++)
                    if (weights.Weights[other] > weights.Weights[slot]) slot = other;
                var joint = weights.Joint(slot);
                if (joint < skin.Joints.Count) Points(skin.Joints[joint]).Add(Vector3.Transform(mesh.Vertices[index].Position, skin.InverseBindMatrices[joint]));
            }
        }

        List<Vector3> Points(int bone) => bones.TryGetValue(bone, out var points) ? points : bones[bone] = [];

        Vector3 Scale(int bone) => AxisLengths(Rest(bone));

        Matrix4x4 Rest(int bone) => Matrix4x4.CreateScale(rig.Scale[bone]) * Matrix4x4.CreateFromQuaternion(rig.Rotation[bone])
            * Matrix4x4.CreateTranslation(rig.Translation[bone]) * rig.ParentRest(bone);

        // The bone at rest, turned and placed but not scaled.
        Matrix4x4 Frame(int bone) => Matrix4x4.CreateFromQuaternion(rig.RestRotation(bone)) * Matrix4x4.CreateTranslation(rig.RestPosition(bone));

        Vector3 ToModelSpace(int bone, Vector3 point) => Vector3.Transform(point, Frame(bone));

        int Depth(int bone)
        {
            var depth = 0;
            for (; rig.Parents[bone] >= 0; bone = rig.Parents[bone]) depth++;
            return depth;
        }

        bool Says(int bone, params ReadOnlySpan<string> words)
        {
            foreach (var word in words)
                if (rig.Names[bone].Contains(word, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        HitboxSettings Fit(int bone, List<Vector3> points)
        {
            var group = Group(bone);
            var name = rig.Names[bone].Length > 0 ? rig.Names[bone] : "Bone";
            for (var number = 2; !names.Add(name); number++) name = $"{rig.Names[bone]} {number}";
            var settings = new HitboxSettings { Name = name, Bone = rig.Names[bone], Group = group };
            var skinned = rig.IsJoint(bone);
            // Upright with the model, whatever way the exporter turned the bone.
            var upright = Quaternion.Inverse(rig.RestRotation(bone));
            if (group == HitboxGroups.Head && Says(bone, "head")) return settings.With(ColliderFit.ToMesh(new() { Shape = BodyShape.Sphere }, Mesh(points, Quaternion.Identity)));
            if (!skinned || group == HitboxGroups.Body)
                return settings.With(ColliderFit.ToMesh(new() { Shape = BodyShape.Box, OffsetRotation = skinned ? upright : Quaternion.Identity }, Mesh(points, skinned ? upright : Quaternion.Identity)));
            var along = Turn(Along(bone, points));
            return settings.With(ColliderFit.ToMesh(new() { Shape = BodyShape.Capsule, OffsetRotation = along }, Mesh(points, along, limb: true)));
        }

        // The way to the next bone, or the longest way through the skin where there is none.
        Vector3 Along(int bone, List<Vector3> points)
        {
            var next = Enumerable.Range(0, rig.Count).Where(child => rig.Parents[child] == bone && rig.IsJoint(child) && !Says(child, "twist", "roll"))
                .Select(child => rig.Translation[child] * Scale(bone)).ToArray();
            if (next.Length == 1 && next[0].Length() > smallest) return Vector3.Normalize(next[0]);
            var center = points.Aggregate(Vector3.Zero, static (sum, point) => sum + point) / points.Count;
            var axis = Vector3.Normalize(new Vector3(0.5f, 1, 0.3f));
            for (var pass = 0; pass < 24; pass++)
            {
                var pulled = points.Aggregate(Vector3.Zero, (sum, point) => sum + (point - center) * Vector3.Dot(point - center, axis));
                if (pulled.LengthSquared() < 1e-20f) return Vector3.UnitY;
                axis = Vector3.Normalize(pulled);
            }
            return axis;
        }

        string Group(int bone)
        {
            for (var node = bone; node >= 0; node = rig.Parents[node])
            {
                if (Says(node, "head", "neck", "skull")) return HitboxGroups.Head;
                if (Says(node, "arm", "hand", "shoulder", "clavicle", "elbow", "wrist") && !Says(node, "armature")) return HitboxGroups.Arms;
                if (Says(node, "leg", "thigh", "calf", "shin", "knee", "foot", "ankle")) return HitboxGroups.Legs;
            }
            return HitboxGroups.Body;
        }
    }

    /// <summary>How long the axes of a transform are.</summary>
    internal static Vector3 AxisLengths(in Matrix4x4 matrix) => new(new Vector3(matrix.M11, matrix.M12, matrix.M13).Length(),
        new Vector3(matrix.M21, matrix.M22, matrix.M23).Length(), new Vector3(matrix.M31, matrix.M32, matrix.M33).Length());

    /// <summary>The turn that takes Y to <paramref name="axis"/>.</summary>
    internal static Quaternion Turn(Vector3 axis)
    {
        var dot = Vector3.Dot(Vector3.UnitY, axis);
        if (dot < -0.9999f) return Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI);
        var cross = Vector3.Cross(Vector3.UnitY, axis);
        return Quaternion.Normalize(new Quaternion(cross, 1 + dot));
    }

    internal static Aabb Trimmed(IReadOnlyCollection<Vector3> points)
    {
        var (min, max) = (Vector3.Zero, Vector3.Zero);
        for (var axis = 0; axis < 3; axis++)
        {
            var sorted = points.Select(point => point[axis]).Order().ToArray();
            var skip = (int)(sorted.Length * Trim);
            (min[axis], max[axis]) = (sorted[skip], sorted[^(skip + 1)]);
        }
        return new(min, max);
    }

    /// <summary>
    /// The points without the outliers along the axes of <paramref name="turn"/>. Those of a <paramref name="limb"/> that
    /// stand out from it, such as a boot or a spike, come in to where most of the skin is.
    /// </summary>
    internal static MeshData Mesh(List<Vector3> points, Quaternion turn, bool limb = false)
    {
        var back = Quaternion.Conjugate(turn);
        var turned = points.Select(point => Vector3.Transform(point, back)).ToArray();
        var box = Trimmed(turned);
        if (limb)
        {
            var middle = new Vector2(box.Center.X, box.Center.Z);
            var reach = turned.Select(point => Vector2.Distance(new(point.X, point.Z), middle)).Order().ElementAt((int)(turned.Length * LimbShare));
            for (var index = 0; index < turned.Length; index++)
            {
                var way = new Vector2(turned[index].X, turned[index].Z) - middle;
                if (way.Length() > reach) turned[index] = new(middle.X + way.X * reach / way.Length(), turned[index].Y, middle.Y + way.Y * reach / way.Length());
            }
        }
        var mesh = new MeshData();
        foreach (var point in turned)
            mesh.Vertices.Add(new(Vector3.Transform(Vector3.Clamp(point, box.Min, box.Max), turn), Vector3.UnitY, default, default));
        return mesh;
    }
}
