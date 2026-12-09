using System.Numerics;

namespace Vultured;

/// <summary>
/// Plays an Animator's clips on the web: samples glTF transforms on the CPU, moves the scene nodes the clip animates and
/// produces row-vector joint matrices for vertex skinning, measured in <see cref="Root"/>'s space.
/// </summary>
public sealed class WebModelPose
{
    private sealed record RestPose(Vector3 Position, Quaternion Rotation, Vector3 Scale);

    private readonly ImportedModel _model;
    private readonly Node?[] _nodes;
    private readonly RestPose?[] _rest;
    private readonly Transform[] _local;
    private readonly Matrix4x4[] _world;
    private readonly bool[] _computed;
    private AnimatorSettings? _settings;
    private AnimationClip? _clip;

    /// <summary>Binds <paramref name="model"/>'s clips and skins to the hierarchy instantiating it placed under <paramref name="root"/>.</summary>
    public WebModelPose(ImportedModel model, Node root)
    {
        _model = model;
        Root = root;
        _nodes = ModelHierarchy.Match(model, root);
        _rest = [.. _nodes.Select(node => node is null ? null
            : new RestPose(node.Transform.Position, node.Transform.Rotation, node.Transform.Scale))];
        _local = [.. model.Nodes.Select(_ => new Transform())];
        _world = new Matrix4x4[model.Nodes.Count];
        _computed = new bool[model.Nodes.Count];
        var skinned = new List<(Node, int)>();
        for (var id = 0; id < _nodes.Length; id++)
            if (_nodes[id] is { } node && model.Nodes[id].Skin >= 0)
                skinned.AddRange(ModelHierarchy.Parts(model, id, node).Select(part => (part, model.Nodes[id].Skin)));
        Skinned = skinned;
    }

    public Node Root { get; }
    public IReadOnlyList<AnimationClip> Clips => _model.Animations;
    public float Position { get; private set; }

    /// <summary>The Mesh Renderer nodes that draw a glTF skin, with the skin's index.</summary>
    internal IReadOnlyList<(Node Renderer, int Skin)> Skinned { get; }

    internal void Update(AnimatorSettings settings, float delta)
    {
        if (_settings?.ClipIndex != settings.ClipIndex || _settings?.StartTime != settings.StartTime)
            Position = settings.StartTime;
        else if (settings.Play) Position += delta * settings.Speed;
        _settings = settings;

        for (var i = 0; i < _local.Length; i++)
        {
            var node = _model.Nodes[i];
            _local[i].Position = node.Translation;
            _local[i].Rotation = node.Rotation;
            _local[i].Scale = node.Scale;
        }
        Array.Clear(_computed);
        var clip = (uint)settings.ClipIndex < (uint)Clips.Count ? Clips[settings.ClipIndex] : null;
        if (clip != _clip && _clip is not null)
            foreach (var channel in _clip.Channels)
                if (_nodes[channel.TargetNode] is { } node && _rest[channel.TargetNode] is { } rest)
                    switch (channel.Path)
                    {
                        case AnimationPath.Translation: node.Transform.Position = rest.Position; break;
                        case AnimationPath.Rotation: node.Transform.Rotation = rest.Rotation; break;
                        case AnimationPath.Scale: node.Transform.Scale = rest.Scale; break;
                    }
        _clip = clip;
        if (clip is null) return;
        Position = clip.Wrap(Position, settings.Loop);
        foreach (var channel in clip.Channels)
        {
            if (channel.Times.Length == 0) continue;
            var local = _local[channel.TargetNode];
            var target = _nodes[channel.TargetNode]?.Transform;
            switch (channel)
            {
                case RotationChannel rotation:
                    local.Rotation = rotation.Sample(Position);
                    if (target is not null) target.Rotation = local.Rotation;
                    break;
                case VectorChannel { Path: AnimationPath.Translation } translation:
                    local.Position = translation.Sample(Position);
                    if (target is not null) target.Position = local.Position;
                    break;
                case VectorChannel scale:
                    local.Scale = scale.Sample(Position);
                    if (target is not null) target.Scale = local.Scale;
                    break;
            }
        }
    }

    private Matrix4x4 World(int index)
    {
        if (_computed[index]) return _world[index];
        var parent = _model.Nodes[index].Parent;
        _world[index] = parent < 0 ? _local[index].Matrix : _local[index].Matrix * World(parent);
        _computed[index] = true;
        return _world[index];
    }

    /// <summary>Inverse bind times joint transform for each joint of <paramref name="skinIndex"/>, in <see cref="Root"/>'s space.</summary>
    internal Matrix4x4[] Palette(int skinIndex)
    {
        var skin = _model.Skins[skinIndex];
        var palette = new Matrix4x4[skin.Joints.Count];
        for (var joint = 0; joint < palette.Length; joint++)
            palette[joint] = skin.InverseBindMatrices[joint] * World(skin.Joints[joint]);
        return palette;
    }
}
