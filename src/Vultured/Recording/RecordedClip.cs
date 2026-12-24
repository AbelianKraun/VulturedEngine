#if !VULTURED_BROWSER
using System.Numerics;
using Vultured.Physics;

namespace Vultured;

/// <summary>Turns a <see cref="Recording"/> into a model with one clip.</summary>
internal sealed class RecordedClip
{
    private readonly AppServices _app;
    private readonly Recording _recording;
    private readonly StateStage _stage;
    private readonly Dictionary<Guid, Node> _nodes = [];
    private readonly List<Node> _roots = [];

    public RecordedClip(AppServices app, Scene scene, Recording recording)
    {
        (_app, _recording) = (app, recording);
        var known = new Dictionary<Guid, Node>();
        Index(scene.Root);
        foreach (var node in recording.First.Nodes)
        {
            if (!known.TryGetValue(node.Id, out var live)) continue;
            _nodes[node.Id] = live;
            if (node.Parent < 0) _roots.Add(live);
        }
        if (_roots.Count == 0) throw new ArgumentException("None of the recorded nodes is in the scene any more.", nameof(recording));
        _stage = new(app, scene, app.Recorders) { Roots = [.. _roots] };

        void Index(Node node)
        {
            known.TryAdd(node.Id, node);
            foreach (var child in node.Children) Index(child);
        }
    }

    public GltfExport Export(string name, GltfExportSettings settings)
    {
        settings = settings with { Container = GltfContainer.Glb, EmbedTextures = true, Animations = false };
        settings.Validate();
        if (_recording.First.Slots.FirstOrDefault(static slot => slot.Kind == StateKind.Ragdoll) is { Length: > 0 } limbs)
        {
            if (_roots.Count > 1) throw new ArgumentException("A ragdoll becomes a model of its own: capture it alone, or save a replay.");
            return GltfWriter.Write(Ragdoll(name, _nodes[_recording.First.Nodes[limbs.Node].Id]), settings);
        }
        return _app.ExportGltf(_roots, settings, (ids, origin) => Clip(name, ids, origin));
    }

    private AnimationClip Clip(string name, IReadOnlyDictionary<Node, int> ids, Vector3 origin)
    {
        var channels = new List<AnimationChannel>();
        foreach (var (id, poses) in _recording.Poses(_nodes.Keys.Where(id => ids.ContainsKey(_nodes[id]))))
        {
            var (node, target) = (_nodes[id], ids[_nodes[id]]);
            // The topmost nodes carry what the nodes above them do.
            if (_roots.Contains(node))
            {
                var above = node.Parent?.WorldMatrix ?? Matrix4x4.Identity;
                for (var frame = 0; frame < poses.Length; frame++)
                {
                    var pose = poses[frame];
                    if (!above.IsIdentity && Matrix4x4.Decompose(Matrix(pose) * above, out var scale, out var rotation, out var position))
                        pose = pose with { Position = position, Rotation = rotation, Scale = scale };
                    poses[frame] = pose with { Position = pose.Position - origin };
                }
            }
            Add(channels, target, poses);
        }
        foreach (var (node, poses) in Bones())
            if (ids.TryGetValue(node, out var target)) Add(channels, target, poses);
        return new(name, channels);
    }

    private static Matrix4x4 Matrix(RecordedPose pose) =>
        Matrix4x4.CreateScale(pose.Scale) * Matrix4x4.CreateFromQuaternion(pose.Rotation) * Matrix4x4.CreateTranslation(pose.Position);

    /// <summary>The bones that animators moved: they play the recording once more, and then go back to what they do now.</summary>
    private Dictionary<Node, RecordedPose[]> Bones()
    {
        var bones = new Dictionary<Node, RecordedPose[]>();
        foreach (var slot in _recording.First.Slots)
        {
            if (slot.Kind != StateKind.Animator || !_nodes.TryGetValue(_recording.First.Nodes[slot.Node].Id, out var root) || _stage.Find(root) is not { } subject
                || _app.GetAnimator(root) is not { } animator) continue;
            var names = new RecordNames();
            var now = new RecordWriter(names);
            animator.Write(now);
            var ragdoll = root.Components?.CharacterRagdoll is null ? null : root.Runtime.CharacterRagdoll;
            var lies = new RecordWriter(names);
            ragdoll?.Write(lies);
            var moved = _stage.Subjects.Select(static item => item.Node).Where(animator.Model.IsBone).ToArray();
            foreach (var bone in moved) bones[bone] = new RecordedPose[_recording.Frames];
            for (var frame = 0; frame < _recording.Frames; frame++)
            {
                var moment = new StateMoment(_recording.Log, frame);
                foreach (var same in moment.Layout.Slots)
                    if (same.Kind is StateKind.Animator or StateKind.CharacterRagdoll && moment.Layout.Nodes[same.Node].Id == root.Id)
                        subject.Show(same, moment.Words, null, 0, _recording.Names, same.Kind == StateKind.Animator ? StateParts.Look : StateParts.Bodies);
                if (ragdoll is not null) animator.Settle(0);
                foreach (var bone in moved) bones[bone][frame] = new(bone.Transform.Position, bone.Transform.Rotation, bone.Transform.Scale, true);
            }
            animator.Read(new(now.Words.ToArray(), 0, now.Count, names), null, 0, runs: true);
            if (ragdoll is null) continue;
            ragdoll.Show(new(lies.Words.ToArray(), 0, lies.Count, names), null, 0);
            ragdoll.Continue(new(lies.Words.ToArray(), 0, lies.Count, names));
        }
        return bones;
    }

    private void Add(List<AnimationChannel> channels, int target, RecordedPose[] poses)
    {
        var positions = poses.Select(static pose => pose.Position).ToArray();
        var rotations = poses.Select(static pose => Quaternion.Normalize(pose.Rotation)).ToArray();
        var scales = poses.Select(static pose => pose.Scale).ToArray();
        // glTF viewers blend towards the value as it is written, which must be the near one.
        for (var frame = 1; frame < rotations.Length; frame++)
            if (Quaternion.Dot(rotations[frame - 1], rotations[frame]) < 0) rotations[frame] = -rotations[frame];
        var keys = KeyReduction.Positions(positions);
        channels.Add(new VectorChannel(target, AnimationPath.Translation, AnimationInterpolation.Linear, Times(keys), Pick(positions, keys)));
        keys = KeyReduction.Rotations(rotations);
        channels.Add(new RotationChannel(target, AnimationInterpolation.Linear, Times(keys), Pick(rotations, keys)));
        keys = KeyReduction.Positions(scales);
        if (keys.Length > 1) channels.Add(new VectorChannel(target, AnimationPath.Scale, AnimationInterpolation.Linear, Times(keys), Pick(scales, keys)));

        float[] Times(int[] frames) => [.. frames.Select(frame => (float)(frame * _recording.FrameSeconds))];
        static T[] Pick<T>(T[] values, int[] frames) => [.. frames.Select(frame => values[frame])];
    }

    /// <summary>The mannequin with the way its limbs went, in the world.</summary>
    private ImportedModel Ragdoll(string name, Node node)
    {
        var rig = _app.GetRagdoll(node) ?? throw new ArgumentException($"'{node.Name}' has no ragdoll any more.");
        var model = RagdollHumanoid.Create(node.Components?.Ragdoll?.ArmorColor ?? Vector4.One);
        var bones = RagdollHumanoid.Description.Count;
        var poses = new RecordedPose[bones][];
        for (var bone = 0; bone < bones; bone++) poses[bone] = new RecordedPose[_recording.Frames];
        for (var frame = 0; frame < _recording.Frames; frame++)
        {
            var moment = new StateMoment(_recording.Log, frame);
            var slot = moment.Layout.Slots.FirstOrDefault(slot => slot.Kind == StateKind.Ragdoll && moment.Layout.Nodes[slot.Node].Id == node.Id);
            if (slot.Length == 0)
            {
                foreach (var pose in poses) pose[frame] = frame > 0 ? pose[frame - 1] : new(default, Quaternion.Identity, Vector3.One, true);
                continue;
            }
            var world = rig.Bones(new(moment.Words, slot.Offset, slot.Length, _recording.Names));
            for (var bone = 0; bone < bones; bone++)
            {
                var local = model.Nodes[bone].Parent is >= 0 and var parent ? world[bone] * RagdollMath.Inverse(world[parent]) : world[bone];
                var (position, rotation) = RagdollMath.Pose(local);
                poses[bone][frame] = new(position, rotation, Vector3.One, true);
            }
        }
        var channels = new List<AnimationChannel>();
        for (var bone = 0; bone < bones; bone++) Add(channels, bone, poses[bone]);
        return model with { Name = name, Animations = [new(name, channels)] };
    }
}
#endif
