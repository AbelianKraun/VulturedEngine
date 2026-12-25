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
    private readonly List<(int Id, Node Part)> _morphed = [];
    private readonly PoseParts[] _applied;

    internal ModelInstance(Node root, IReadOnlyList<AnimationClip> clips, Dictionary<int, Node> animated, SkinPose[] skins,
        ImportedModel? data = null)
    {
        Rig = data is not null ? new AnimationRig(data)
            : new AnimationRig(animated, animated.Keys.Concat(clips.SelectMany(clip => clip.Channels).Select(channel => channel.TargetNode)).DefaultIfEmpty(-1).Max() + 1);
        Pose = new AnimationPose(Rig);
        _applied = new PoseParts[Rig.Count];
        Data = data;
        Root = root;
        _clips = [.. clips];
        _skins = skins;
        _poses = animated.ToDictionary(entry => entry.Key, entry => new RestPose(entry.Value, entry.Value.Transform.Position,
            entry.Value.Transform.Rotation, entry.Value.Transform.Scale));
        NodePose = Pose;
        foreach (var (id, rest) in _poses)
        {
            if (rest.Position == Rig.Translation[id] && rest.Rotation == Rig.Rotation[id] && rest.Scale == Rig.Scale[id]) continue;
            if (NodePose == Pose) NodePose = new AnimationPose(Rig);
            NodePose.SetRest(id, rest.Position, rest.Rotation, rest.Scale);
        }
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
        var morphed = new List<(int, Node)>();
        for (var id = 0; id < nodes.Length; id++)
        {
            if (nodes[id] is not { } node) continue;
            if (animateNodes) animated[id] = node;
            if (data.Nodes[id].Mesh is >= 0 and var mesh && data.Meshes[mesh].Primitives.Any(part => part.MorphTargets.Count > 0))
                foreach (var part in ModelHierarchy.Parts(data, id, node)) morphed.Add((id, part));
            var skin = data.Nodes[id].Skin;
            if (skin < 0) continue;
            foreach (var part in ModelHierarchy.Parts(data, id, node))
                if (part.Components?.MeshRenderer is not null)
                {
                    SetSkin(part, skins[skin] ??= new SkinPose(new Skeleton(data, skin)), root);
                    skinned.Add(part);
                }
        }
        var instance = new ModelInstance(root, data.Animations, animated, [.. skins.OfType<SkinPose>()], data);
        instance._skinned.AddRange(skinned);
        instance._morphed.AddRange(morphed);
        return instance;
    }

    public Node Root { get; }
    /// <summary>The clips of the model, and after them those of other characters that an Animator made for it.</summary>
    public IReadOnlyList<AnimationClip> Clips => _clips;
    private readonly List<AnimationClip> _clips;

    /// <summary>What stands where a shared clip was, so that the others keep their index.</summary>
    internal static readonly AnimationClip Removed = new("", []);
    private readonly SortedDictionary<int, HumanoidClip> _shared = [];
    // Blend spaces, controllers and recordings hold on to an index, so only a clip of the same name takes it again.
    private readonly Dictionary<string, int> _vacant = new(StringComparer.Ordinal);
    private HumanoidAvatar? _avatar;

    /// <summary>The avatar that shared clips are made by. Null here leaves it to the names of the bones.</summary>
    internal HumanoidAvatar? Avatar
    {
        get => _avatar ?? Data?.Avatar;
        set
        {
            if (value is not null) _ = HumanoidRig.Of(Skeleton, value);
            var before = _avatar;
            _avatar = value;
            try
            {
                var made = _shared.Select(entry => (entry.Key, Clip: entry.Value.For(Skeleton, Avatar, _clips[entry.Key].Name))).ToArray();
                foreach (var (index, clip) in made) _clips[index] = clip;
            }
            catch (ArgumentException)
            {
                _avatar = before;
                throw;
            }
        }
    }

    private ImportedModel Skeleton => Data ?? throw new ArgumentException("Clips of other characters need a model that was imported.");

    internal bool IsShared(int clip) => _shared.ContainsKey(clip);

    internal int AddClip(string name, HumanoidClip clip)
    {
        var made = clip.For(Skeleton, Avatar, name);
        if (_vacant.Remove(name, out var index)) _clips[index] = made;
        else
        {
            index = _clips.Count;
            _clips.Add(made);
        }
        _shared[index] = clip;
        return index;
    }

    internal bool RemoveClip(int index)
    {
        if (!_shared.Remove(index)) return false;
        _vacant[_clips[index].Name] = index;
        _clips[index] = Removed;
        return true;
    }

    /// <summary>What was imported, or null for an instance over plain nodes.</summary>
    internal ImportedModel? Data { get; }
    /// <summary>Null for a sprite rig, which is cheap to pose and so is never left behind.</summary>
    internal AnimationReach? Reach => field ??= Data is null or { SpriteRig: not null } ? null : AnimationReach.For(Data);
    /// <summary>Whether the nodes stand where the model has them, so that what is known of the model holds for them too.</summary>
    internal bool FollowsRig => NodePose == Pose || HasSkins;
    /// <summary>The scene nodes the clips move.</summary>
    internal bool IsBone(Node node) => (_bones ??= [.. _poses.Values.Select(rest => rest.Node)]).Contains(node);
    private HashSet<Node>? _bones;
    /// <summary>Whether the pose it holds now moves <paramref name="node"/>.</summary>
    internal bool Animates(Node node)
    {
        _ids ??= _poses.ToDictionary(static entry => entry.Value.Node, static entry => entry.Key);
        return _ids.TryGetValue(node, out var id) && NodePose.Animated[id] != PoseParts.None;
    }
    private Dictionary<Node, int>? _ids;
    /// <summary>The bone at or above <paramref name="node"/> whose place <see cref="Reach"/> knows in every pose, or null.</summary>
    internal Node? KnownBone(Node node)
    {
        _known ??= Reach is { } reach ? [.. _poses.Where(entry => reach.Holds(entry.Key)).Select(entry => entry.Value.Node)] : [];
        for (var above = node; above is not null; above = above.Parent)
            if (_known.Contains(above)) return above;
        return null;
    }
    private HashSet<Node>? _known;
    /// <summary>How the model at rest scales what a node holds, or null for a node that is not its own.</summary>
    internal Vector3? RestScale(Node node)
    {
        foreach (var (id, rest) in _poses)
            if (rest.Node == node)
                return HitboxFit.AxisLengths(Matrix4x4.CreateScale(Rig.Scale[id]) * Matrix4x4.CreateFromQuaternion(Rig.Rotation[id]) * Rig.ParentRest(id));
        return null;
    }
    internal AnimationRig Rig { get; }
    /// <summary>The pose of the skins, over the model's own rest.</summary>
    internal AnimationPose Pose { get; }
    /// <summary>The pose of the nodes, over where the scene put them. The same object as <see cref="Pose"/> while the scene moved none.</summary>
    internal AnimationPose NodePose { get; }

    internal void ResetPose()
    {
        Pose.Reset();
        if (NodePose != Pose) NodePose.Reset();
    }

    /// <summary>The names of the model's nodes, which bone masks and the root bone refer to.</summary>
    public IReadOnlyList<string> Bones => Rig.Names;

    /// <summary>Returns the Mesh Renderers this instance skinned to their mesh's bind pose, and the nodes it moved to rest.</summary>
    public void Unbind()
    {
        Sample(null, 0);
        foreach (var part in _skinned)
            if (Skin(part) is { } skin && _skins.Contains(skin)) SetSkin(part, null, null);
        _skinned.Clear();
        _morphed.Clear();
        if (Data?.SpriteRig is not null) Root.Runtime.SpriteRig?.Preview(null);
    }

    private static SkinPose? Skin(Node part) => part.MeshRenderer?.Skin;

    private static void SetSkin(Node part, SkinPose? skin, Node? space)
    {
        if (part.MeshRenderer is not { } renderer) return;
        renderer.Skin = skin;
        renderer.SkinSpace = space;
    }

    /// <summary>Poses the model with one clip, or with its rest pose when <paramref name="clip"/> is null.</summary>
    public void Sample(AnimationClip? clip, float seconds, bool loop = true)
    {
        ResetPose();
        if (clip is not null)
        {
            Pose.Sample(clip, clip.Wrap(seconds, loop));
            if (NodePose != Pose) NodePose.Sample(clip, clip.Wrap(seconds, loop));
        }
        ApplyPose();
    }

    /// <summary>A mask over <paramref name="bones"/> and everything below them.</summary>
    /// <exception cref="ArgumentException">The model has no such bone.</exception>
    public BoneMask CreateMask(params ReadOnlySpan<string> bones)
    {
        var mask = new BoneMask(Rig);
        foreach (var bone in bones) mask.Set(bone);
        return mask;
    }

    /// <summary>
    /// Moves the nodes to <see cref="NodePose"/> and the skins to <see cref="Pose"/>. A node part the pose does not animate goes back to rest once and
    /// is then left to scripts.
    /// </summary>
    internal void ApplyPose()
    {
        ApplyNodes(NodePose);
        ApplySkins(Pose);
    }

    internal bool HasSkins => _skins.Length > 0;
    internal ReadOnlySpan<SkinPose> Skins => _skins;

    internal void ApplySkins(AnimationPose pose)
    {
        foreach (var skin in _skins) skin.Sample(pose);
        if (Data?.SpriteRig is not null && Root.Runtime.SpriteRig is { } sprites)
        {
            if (_poses.Count > 0) sprites.SetClip(pose.Parts);
            else sprites.Preview(pose);
        }
        foreach (var (id, part) in _morphed) part.MeshRenderer?.MorphState?.SetClip(pose.Morphs[id], pose.MorphUnder[id]);
    }

    /// <summary>Turns the scene node of a bone, until the next <see cref="ApplyNodes"/>.</summary>
    internal void WriteRotation(int bone, Quaternion rotation)
    {
        if (!_poses.TryGetValue(bone, out var rest)) return;
        rest.Node.Transform.Rotation = rotation;
        _applied[bone] |= PoseParts.Rotation;
    }

    /// <summary>Moves the scene node of a bone, until the next <see cref="ApplyNodes"/>.</summary>
    internal void WritePosition(int bone, Vector3 position)
    {
        if (!_poses.TryGetValue(bone, out var rest)) return;
        rest.Node.Transform.Position = position;
        _applied[bone] |= PoseParts.Translation;
    }

    internal void ApplyNodes(AnimationPose pose)
    {
        foreach (var (id, rest) in _poses)
        {
            var (now, before) = (pose.Animated[id], _applied[id]);
            if ((now | before) == PoseParts.None) continue;
            var transform = rest.Node.Transform;
            if ((now & PoseParts.Translation) != 0) transform.Position = pose.Translation[id];
            else if ((before & PoseParts.Translation) != 0) transform.Position = rest.Position;
            if ((now & PoseParts.Rotation) != 0) transform.Rotation = pose.Rotation[id];
            else if ((before & PoseParts.Rotation) != 0) transform.Rotation = rest.Rotation;
            if ((now & PoseParts.Scale) != 0) transform.Scale = pose.Scale[id];
            else if ((before & PoseParts.Scale) != 0) transform.Scale = rest.Scale;
            _applied[id] = now;
        }
    }
}
