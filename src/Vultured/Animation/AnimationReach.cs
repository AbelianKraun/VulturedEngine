using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// Where the bones and the skin of a model can be: a ball on each joint around the vertices it moves, and from those the
/// ball that holds a whole clip. One is shared by every instance of a model.
/// </summary>
internal sealed class AnimationReach
{
    /// <summary>Poses taken of each clip. The bones move little between two of them, which <see cref="Margin"/> covers.</summary>
    private const int MaxSamples = 60;
    private const float SamplesPerSecond = 15;
    /// <summary>For what blends, additive layers and the time between two samples add to the poses of the clips.</summary>
    public const float Margin = 1.15f;

    private static readonly ConditionalWeakTable<ImportedModel, AnimationReach> Known = new();

    private readonly AnimationRig _rig;
    private readonly AnimationPose _pose;
    private readonly int[] _order;
    private readonly Matrix4x4[] _world;
    // In the space of the node: its own origin, and the skin of a joint.
    private readonly (int Node, BoundingSphere Sphere)[] _spheres;
    private readonly Dictionary<(AnimationClip Clip, int Root, bool Vertical), BoundingSphere> _clips = [];
    private BoundingSphere? _rest;
    private readonly HashSet<int> _origins = [];

    private AnimationReach(ImportedModel model)
    {
        _rig = new(model);
        _pose = new(_rig);
        _world = new Matrix4x4[_rig.Count];
        _order = [.. Enumerable.Range(0, _rig.Count).OrderBy(Depth)];
        var spheres = new List<(int, BoundingSphere)>();
        for (var id = 0; id < model.Nodes.Count; id++)
        {
            var node = model.Nodes[id];
            if (node.Skin >= 0 && node.Mesh >= 0)
                foreach (var part in model.Meshes[node.Mesh].Primitives) AddSkin(model.Skins[node.Skin], part.Data, spheres);
            else if (node.Mesh >= 0 || _rig.IsJoint(id))
            {
                spheres.Add((id, default));
                _origins.Add(id);
            }
        }
        _spheres = [.. spheres];

        int Depth(int node)
        {
            var depth = 0;
            for (; _rig.Parents[node] >= 0; node = _rig.Parents[node]) depth++;
            return depth;
        }
    }

    public static AnimationReach For(ImportedModel model) => Known.GetValue(model, static data => new(data));

    /// <summary>Whether the model draws anything the clips move.</summary>
    public bool IsEmpty => _spheres.Length == 0;

    /// <summary>Whether the balls hold the origin of a node: a joint or a mesh without a skin.</summary>
    public bool Holds(int node) => _origins.Contains(node);

    private static void AddSkin(ImportedSkin skin, MeshData mesh, List<(int, BoundingSphere)> spheres)
    {
        var boxes = new Aabb[skin.Joints.Count];
        Array.Fill(boxes, Aabb.Empty);
        var vertices = CollectionsMarshal.AsSpan(mesh.Vertices);
        var weights = CollectionsMarshal.AsSpan(mesh.SkinWeights);
        for (var index = 0; index < Math.Min(vertices.Length, weights.Length); index++)
            for (var slot = 0; slot < 4; slot++)
                if (weights[index].Weights[slot] > 0 && weights[index].Joint(slot) is var joint && joint < boxes.Length)
                    boxes[joint] = boxes[joint].Encapsulate(vertices[index].Position);
        var reach = MorphGeometry.Create(mesh.Vertices.Count, mesh.MorphTargets)?.TotalReach ?? 0;
        for (var joint = 0; joint < boxes.Length; joint++)
            if (!boxes[joint].IsEmpty)
                spheres.Add((skin.Joints[joint], new BoundingSphere(boxes[joint].Center, boxes[joint].Extents.Length() + reach).Transform(skin.InverseBindMatrices[joint])));
    }

    /// <summary>The ball around the model in its own space all through <paramref name="clip"/>, or at rest without one.</summary>
    public BoundingSphere Of(AnimationClip? clip, RootTrack? root)
    {
        if (clip is null) return _rest ??= Sweep(null, null);
        var key = (clip, root?.Bone ?? -1, root?.Vertical == true);
        if (!_clips.TryGetValue(key, out var sphere)) _clips[key] = sphere = Sweep(clip, root);
        return sphere;
    }

    private BoundingSphere Sweep(AnimationClip? clip, RootTrack? root)
    {
        var box = Aabb.Empty;
        var steps = clip is null ? 0 : Math.Clamp((int)MathF.Ceiling(clip.Duration * SamplesPerSecond), 1, MaxSamples);
        for (var step = 0; step <= steps; step++)
        {
            _pose.Reset();
            if (clip is not null)
            {
                var time = clip.Duration * step / steps;
                _pose.Sample(clip, time);
                if (root is not null && root.Animates(clip)) (_pose.Translation[root.Bone], _pose.Rotation[root.Bone]) = root.InPlace(clip, time);
            }
            box = box.Encapsulate(Box(_pose, Matrix4x4.Identity));
        }
        return box.IsEmpty ? default : new(box.Center, box.Extents.Length());
    }

    /// <summary>The box around the skin in <paramref name="pose"/>, with the model placed by <paramref name="model"/>.</summary>
    public Aabb Box(AnimationPose pose, in Matrix4x4 model)
    {
        foreach (var node in _order)
        {
            var local = Matrix4x4.CreateScale(pose.Scale[node]) * Matrix4x4.CreateFromQuaternion(pose.Rotation[node])
                * Matrix4x4.CreateTranslation(pose.Translation[node]);
            _world[node] = local * (_rig.Parents[node] is >= 0 and var parent ? _world[parent] : model);
        }
        var box = Aabb.Empty;
        foreach (var (node, sphere) in _spheres)
        {
            ref readonly var matrix = ref _world[node];
            var center = Vector3.Transform(sphere.Center, matrix);
            var extent = sphere.Radius * new Vector3(
                new Vector3(matrix.M11, matrix.M21, matrix.M31).Length(),
                new Vector3(matrix.M12, matrix.M22, matrix.M32).Length(),
                new Vector3(matrix.M13, matrix.M23, matrix.M33).Length());
            box = box.Encapsulate(new Aabb(center - extent, center + extent));
        }
        return box;
    }

    /// <summary>The smallest ball around two.</summary>
    public static BoundingSphere Union(in BoundingSphere a, in BoundingSphere b)
    {
        var apart = Vector3.Distance(a.Center, b.Center);
        if (apart + b.Radius <= a.Radius) return a;
        if (apart + a.Radius <= b.Radius) return b;
        var radius = (apart + a.Radius + b.Radius) / 2;
        return new(a.Center + (b.Center - a.Center) * ((radius - a.Radius) / apart), radius);
    }
}
