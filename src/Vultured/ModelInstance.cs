using System.Numerics;

namespace Vultured;

/// <summary>Pose and transforms for one instance of a glTF model.</summary>
public sealed class ModelInstance
{
    private sealed record RestPose(Node Node, Vector3 Position, Quaternion Rotation, Vector3 Scale);

    private readonly Dictionary<int, RestPose> _poses;
    private readonly SkinPose[] _skins;
    private AnimationClip? _previous;

    internal ModelInstance(Node root, IReadOnlyList<AnimationClip> clips, Dictionary<int, Node> animated, SkinPose[] skins)
    {
        Root = root;
        Clips = clips;
        _skins = skins;
        _poses = animated.ToDictionary(entry => entry.Key, entry => new RestPose(entry.Value, entry.Value.Transform.Position,
            entry.Value.Transform.Rotation, entry.Value.Transform.Scale));
    }

    public Node Root { get; }
    public IReadOnlyList<AnimationClip> Clips { get; }

    public void Sample(AnimationClip? clip, float seconds, bool loop = true)
    {
        if (clip != _previous && _previous is not null)
            foreach (var channel in _previous.Channels)
                if (_poses.TryGetValue(channel.TargetNode, out var rest))
                    switch (channel.Path)
                    {
                        case AnimationPath.Translation: rest.Node.Transform.Position = rest.Position; break;
                        case AnimationPath.Rotation: rest.Node.Transform.Rotation = rest.Rotation; break;
                        case AnimationPath.Scale: rest.Node.Transform.Scale = rest.Scale; break;
                    }
        _previous = clip;
        if (clip is not null)
        {
            var time = clip.Wrap(seconds, loop);
            foreach (var channel in clip.Channels)
            {
                if (channel.Times.Length == 0 || !_poses.TryGetValue(channel.TargetNode, out var target)) continue;
                switch (channel)
                {
                    case RotationChannel rotation: target.Node.Transform.Rotation = rotation.Sample(time); break;
                    case VectorChannel { Path: AnimationPath.Translation } translation: target.Node.Transform.Position = translation.Sample(time); break;
                    case VectorChannel scale: target.Node.Transform.Scale = scale.Sample(time); break;
                }
            }
        }
        foreach (var skin in _skins) skin.Sample(clip, seconds, loop);
    }
}
