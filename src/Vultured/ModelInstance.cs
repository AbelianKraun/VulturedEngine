using System.Numerics;

namespace Vultured;

/// <summary>
/// The pose of one glTF hierarchy in a scene, as <see cref="ModelHierarchy"/> lays it out under <see cref="Root"/>:
/// the nodes the clips move and a skin pose per glTF skin, shared by the skinned Mesh Renderers that draw it.
/// </summary>
public sealed class ModelInstance
{
    private sealed record RestPose(Node Node, Vector3 Position, Quaternion Rotation, Vector3 Scale);

    private readonly Dictionary<int, RestPose> _poses;
    private readonly SkinPose[] _skins;
    private readonly List<Node> _skinned = [];
    private AnimationClip? _previous;

    internal ModelInstance(Node root, IReadOnlyList<AnimationClip> clips, Dictionary<int, Node> animated, SkinPose[] skins)
    {
        Root = root;
        Clips = clips;
        _skins = skins;
        _poses = animated.ToDictionary(entry => entry.Key, entry => new RestPose(entry.Value, entry.Value.Transform.Position,
            entry.Value.Transform.Rotation, entry.Value.Transform.Scale));
    }

    /// <summary>
    /// Binds the clips and skins of <paramref name="data"/> to the hierarchy under <paramref name="root"/>. Its skinned Mesh
    /// Renderers take this instance's skin poses, measured in <paramref name="root"/>'s space. With
    /// <paramref name="animateNodes"/> false the clips pose only the skins and leave node transforms as authored.
    /// </summary>
    public static ModelInstance Bind(ImportedModel data, Node root, bool animateNodes = true)
    {
        var nodes = ModelHierarchy.Match(data, root);
        var skins = new SkinPose?[data.Skins.Count];
        var animated = new Dictionary<int, Node>();
        var skinned = new List<Node>();
        for (var id = 0; id < nodes.Length; id++)
        {
            if (nodes[id] is not { } node) continue;
            if (animateNodes) animated[id] = node;
            var skin = data.Nodes[id].Skin;
            if (skin < 0) continue;
            foreach (var part in ModelHierarchy.Parts(data, id, node))
                if (part.Components?.MeshRenderer is not null)
                {
                    SetSkin(part, skins[skin] ??= new SkinPose(new Skeleton(data, skin)), root);
                    skinned.Add(part);
                }
        }
        var instance = new ModelInstance(root, data.Animations, animated, [.. skins.OfType<SkinPose>()]);
        instance._skinned.AddRange(skinned);
        return instance;
    }

    public Node Root { get; }
    public IReadOnlyList<AnimationClip> Clips { get; }

    /// <summary>Returns the Mesh Renderers this instance skinned to their mesh's bind pose.</summary>
    public void Unbind()
    {
        foreach (var part in _skinned)
            if (Skin(part) is { } skin && _skins.Contains(skin)) SetSkin(part, null, null);
        _skinned.Clear();
    }

    // The browser has no MeshRenderer objects yet, so its node runtime holds the skin the renderer draws.
#if VULTURED_BROWSER
    private static SkinPose? Skin(Node part) => part.Runtime.Skin;

    private static void SetSkin(Node part, SkinPose? skin, Node? space) => (part.Runtime.Skin, part.Runtime.SkinSpace) = (skin, space);
#else
    private static SkinPose? Skin(Node part) => part.MeshRenderer?.Skin;

    private static void SetSkin(Node part, SkinPose? skin, Node? space)
    {
        if (part.MeshRenderer is not { } renderer) return;
        renderer.Skin = skin;
        renderer.SkinSpace = space;
    }
#endif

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
