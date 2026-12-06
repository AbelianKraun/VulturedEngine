using System.Numerics;

namespace Vultured;

/// <summary>Samples glTF transforms on the CPU and produces row-vector joint matrices for vertex skinning.</summary>
public sealed class WebModelPose(ImportedModel model)
{
    private readonly Transform[] _local = Enumerable.Range(0, model.Nodes.Count).Select(_ => new Transform()).ToArray();
    private readonly Matrix4x4[] _world = new Matrix4x4[model.Nodes.Count];
    private readonly bool[] _computed = new bool[model.Nodes.Count];
    private AnimatorSettings? _settings;

    public IReadOnlyList<AnimationClip> Clips => model.Animations;
    public float Position { get; private set; }

    internal void Update(AnimatorSettings settings, float delta)
    {
        if (_settings?.ClipIndex != settings.ClipIndex || _settings?.StartTime != settings.StartTime)
            Position = settings.StartTime;
        else if (settings.Play) Position += delta * settings.Speed;
        _settings = settings;

        for (var i = 0; i < _local.Length; i++)
        {
            var node = model.Nodes[i];
            _local[i].Position = node.Translation;
            _local[i].Rotation = node.Rotation;
            _local[i].Scale = node.Scale;
        }
        Array.Clear(_computed);
        if ((uint)settings.ClipIndex >= (uint)Clips.Count) return;
        var clip = Clips[settings.ClipIndex];
        Position = clip.Wrap(Position, settings.Loop);
        foreach (var channel in clip.Channels)
        {
            if (channel.Times.Length == 0) continue;
            var local = _local[channel.TargetNode];
            switch (channel)
            {
                case RotationChannel rotation: local.Rotation = rotation.Sample(Position); break;
                case VectorChannel { Path: AnimationPath.Translation } translation: local.Position = translation.Sample(Position); break;
                case VectorChannel scale: local.Scale = scale.Sample(Position); break;
            }
        }
    }

    internal Matrix4x4 World(int index)
    {
        if (_computed[index]) return _world[index];
        var parent = model.Nodes[index].Parent;
        _world[index] = parent < 0 ? _local[index].Matrix : _local[index].Matrix * World(parent);
        _computed[index] = true;
        return _world[index];
    }

    internal Matrix4x4[] Palette(int index)
    {
        var skinIndex = model.Nodes[index].Skin;
        if (skinIndex < 0 || !Matrix4x4.Invert(World(index), out var inverse)) return [];
        var skin = model.Skins[skinIndex];
        var palette = new Matrix4x4[skin.Joints.Count];
        for (var joint = 0; joint < palette.Length; joint++)
            palette[joint] = skin.InverseBindMatrices[joint] * World(skin.Joints[joint]) * inverse;
        return palette;
    }
}
