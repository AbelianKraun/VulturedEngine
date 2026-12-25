using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>A part of a rig as the frame shows it.</summary>
internal readonly record struct RigPartItem(RigPartMesh Mesh, Vector4 Tint, int Part);

/// <summary>
/// The runtime half of the Sprite rig component: its bones, what each part shows, and the settings for scripts. The clips come
/// from an Animator on the same node (<c>App.GetAnimator</c>), and a bone is a node like any other: move it, hang a light or a
/// sprite from it, or let a constraint reach with it.
/// </summary>
public sealed class SpriteRig
{
    private readonly Node _node;
    private readonly Dictionary<(int Part, string Sprite), RigPartMesh?> _meshes = [];
    private List<RigPartItem> _shown = [], _before = [];
    private Sprite? _images;
    private SpriteRigSettings? _settings;
    private SpriteSettings _look = new();
    private Func<string, SpriteRigAsset?>? _resolver;
    private string? _key, _warned;
    private SpriteRigAsset? _asset, _rig;
    private Texture? _texture;
    private SpriteSheet? _sheet;
    private Matrix3x2[] _rest = [], _unrest = [];
    private int[] _order = [], _parents = [], _sorted = [];
    private Node?[] _bones = [];
    private long _bonesAt = -1;
    private Matrix4x4[] _world = [], _matrices = [];
    private PartPose[] _clip = [];
    private AnimationPose? _preview;
    private (string? Sprite, int Order, Vector4 Tint)[] _parts = [];

    internal SpriteRig(Node node) => _node = node;

    /// <summary>The component's settings. Assigning them is the same as replacing <see cref="NodeComponents.SpriteRig"/>.</summary>
    public SpriteRigSettings Settings
    {
        get => _node.Components?.SpriteRig ?? throw new InvalidOperationException($"Node '{_node.Name}' has no Sprite rig component.");
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var other = Assigned is null && _node.Components?.SpriteRig?.Rig != value.Rig;
            _node.Components = (_node.Components ?? new()) with { SpriteRig = value };
            if (!other) return;
            _clip = [];
            Swapped?.Invoke();
        }
    }

    /// <summary>
    /// The bones, parts and clips. A script may assign a rig of its own, which wins over the settings' asset while set. In a
    /// running scene the bones go to the rest of the new rig, missing ones are added, and the Animator component starts over with
    /// its clips: get it again with <c>App.GetAnimator</c>.
    /// </summary>
    public SpriteRigAsset? Rig
    {
        get => Assigned ?? _asset;
        set
        {
            value?.Validate();
            if (ReferenceEquals(value, Assigned)) return;
            Assigned = value;
            _clip = [];
            Swapped?.Invoke();
        }
    }

    internal SpriteRigAsset? Assigned { get; private set; }

    /// <summary>The running scene gives the new rig its bones and its animator.</summary>
    internal Action? Swapped { get; set; }

    /// <summary>A texture the script owns, with the regions the rig names. It overrides the assets while set.</summary>
    public Texture? Texture { get; set; }
    /// <summary>A normal map the script owns.</summary>
    public Texture? NormalMap { get; set; }
    /// <summary>An emission map the script owns.</summary>
    public Texture? EmissionMap { get; set; }

    /// <summary>The names of the parts, in the order of the rig.</summary>
    public IReadOnlyList<string> Parts => Rig is { } rig ? [.. rig.Parts.Select(part => part.Name)] : [];

    /// <summary>The node of a bone, or null when the rig has no such bone or its node left the scene.</summary>
    public Node? FindBone(string name)
    {
        if (Rig is not { } rig) return null;
        var bone = Array.FindIndex(rig.Bones, each => each.Name == name);
        return bone < 0 ? null : ModelHierarchy.Match(SpriteRigModel.Of(rig), _node)[bone];
    }

    /// <summary>What a part shows now: one of its sprites, a region, or null for nothing.</summary>
    public string? GetSprite(string part) => State(Require(part)).Sprite;

    /// <summary>
    /// Shows one of the part's sprites, or any region of the texture, until <see cref="ResetPart"/>: a face, a sword, a hat.
    /// Null hides the part. It wins over the clips, and is stored in <see cref="SpriteRigSettings.Parts"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The rig has no such part.</exception>
    public void SetSprite(string part, string? sprite) => Change(part, own => own with { Sprite = sprite ?? "" });

    /// <summary>The place of a part in the drawing order now. A higher one is in front.</summary>
    public int GetOrder(string part) => State(Require(part)).Order;

    /// <summary>Puts a part elsewhere in the drawing order, on the scale of <see cref="RigPart2D.Order"/>, until <see cref="ResetPart"/>.</summary>
    public void SetOrder(string part, int order) => Change(part, own => own with { Order = order });

    /// <summary>Multiplies the colour and alpha of one part.</summary>
    public void SetTint(string part, Vector4 tint) => Change(part, own => own with { Tint = tint });

    /// <summary>Gives a part back to the rig and its clips.</summary>
    public void ResetPart(string part)
    {
        Require(part);
        if (Settings.Parts.Any(own => own.Part == part)) Settings = Settings with { Parts = [.. Settings.Parts.Where(own => own.Part != part)] };
    }

    /// <summary>
    /// Adds the nodes of the bones this node does not have yet, at rest. A running scene does it for a rig that joins it, so a
    /// script needs this only after it assigned another <see cref="Rig"/>. Returns how many it added.
    /// </summary>
    public int CreateBones()
    {
        if (Rig is not { } rig) return 0;
        var model = SpriteRigModel.Of(rig);
        var nodes = ModelHierarchy.Match(model, _node);
        var added = 0;
        Visit(model.Roots, _node);
        return added;

        void Visit(IReadOnlyList<int> bones, Node parent)
        {
            for (var place = 0; place < bones.Count; place++)
            {
                var source = model.Nodes[bones[place]];
                if (nodes[bones[place]] is not { } bone)
                {
                    bone = new Node(source.Name);
                    (bone.Transform.Position, bone.Transform.Rotation, bone.Transform.Scale) = (source.Translation, source.Rotation, source.Scale);
                    parent.Insert(Math.Min(place, parent.Children.Count), bone);
                    added++;
                }
                Visit(source.Children, bone);
            }
        }
    }

    /// <summary>
    /// Puts every bone where the rig has it at rest. The nodes keep their places when the rest pose of the asset changes, because a
    /// scene may have moved them on purpose. Returns how many moved.
    /// </summary>
    public int ResetBones() => ResetBones(move: true);

    /// <summary>How many bones are elsewhere than at rest.</summary>
    internal int MovedBones => ResetBones(move: false);

    private int ResetBones(bool move)
    {
        if (Rig is not { } rig) return 0;
        var model = SpriteRigModel.Of(rig);
        var nodes = ModelHierarchy.Match(model, _node);
        var moved = 0;
        for (var bone = 0; bone < nodes.Length; bone++)
        {
            if (nodes[bone]?.Transform is not { } place) continue;
            var rest = model.Nodes[bone];
            if ((place.Position, place.Rotation, place.Scale) == (rest.Translation, rest.Rotation, rest.Scale)) continue;
            if (move) (place.Position, place.Rotation, place.Scale) = (rest.Translation, rest.Rotation, rest.Scale);
            moved++;
        }
        return moved;
    }

    private void Change(string part, Func<SpriteRigPartSettings, SpriteRigPartSettings> change)
    {
        Require(part);
        var parts = Settings.Parts;
        var index = Array.FindIndex(parts, own => own.Part == part);
        var before = index < 0 ? new() { Part = part } : parts[index];
        var after = change(before);
        if (after == before) return;
        SpriteRigPartSettings[] changed = after.IsDefault ? [.. parts.Where(own => own.Part != part)] : index < 0 ? [.. parts, after] : [.. parts];
        if (!after.IsDefault && index >= 0) changed[index] = after;
        var settings = Settings with { Parts = changed };
        settings.Validate();
        Settings = settings;
    }

    private int Require(string part)
    {
        var index = Rig is { } rig ? Array.FindIndex(rig.Parts, each => each.Name == part) : -1;
        return index >= 0 ? index : throw new ArgumentException($"The sprite rig of '{_node.Name}' has no part '{part}'.", nameof(part));
    }

    /// <summary>What the settings, then the clips, then the rig say about a part.</summary>
    private (string? Sprite, int Order, Vector4 Tint) State(int part)
    {
        var source = Rig!.Parts[part];
        SpriteRigPartSettings? own = null;
        foreach (var each in _node.Components?.SpriteRig?.Parts ?? [])
            if (each.Part == source.Name) own = each;
        var clip = part < _clip.Length ? _clip[part] : default;
        var sprite = own?.Sprite ?? (clip.Swapped ? clip.Sprite : source.Sprite);
        return (sprite is { Length: > 0 } ? sprite : null, own?.Order ?? (clip.Ordered ? clip.Order : source.Order ?? part), own?.Tint ?? Vector4.One);
    }

    /// <summary>What the Animator's clips say, until the next pose.</summary>
    internal void SetClip(ReadOnlySpan<PartPose> parts)
    {
        if (_clip.Length != parts.Length) _clip = new PartPose[parts.Length];
        parts.CopyTo(_clip);
    }

    /// <summary>Shows a pose without moving the nodes of the bones, for the editor. What the pose does not animate stays where they are.</summary>
    internal void Preview(AnimationPose? pose)
    {
        _preview = pose;
        SetClip(pose is null ? [] : pose.Parts);
    }

    /// <summary>Finds the asset of the settings, once for each key. False for a component without a rig.</summary>
    internal bool Load(Func<string, SpriteRigAsset?>? resolve)
    {
        var key = _node.Components?.SpriteRig?.Rig;
        if (key != _key || !ReferenceEquals(resolve, _resolver))
        {
            (_key, _resolver, _asset) = (key, resolve, null);
            if (key is { Length: > 0 } && resolve is not null)
                try { _asset = resolve(key); }
                catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or KeyNotFoundException or UnauthorizedAccessException)
                {
                    Warn($"The sprite rig of '{_node.Name}' cannot load '{key}': {error.Message}");
                }
        }
        return Rig is not null;
    }

    // What the last Refresh found, for the batcher, the shadow casters and the editor.

    /// <summary>The rig as a sprite, for sorting, light and blending.</summary>
    internal SpriteSettings Look => _look;
    internal Texture? DrawnTexture => _images?.DrawnTexture;
    internal Texture? DrawnNormal => _images?.DrawnNormal;
    internal Texture? DrawnEmission => _images?.DrawnEmission;
    /// <summary>The visible parts from back to front.</summary>
    internal List<RigPartItem> Shown => _shown;
    /// <summary>For each bone, what takes a point of the rig at rest to the world.</summary>
    internal ReadOnlySpan<Matrix4x4> Matrices => _matrices;
    /// <summary>Changes when a bone moves or a part shows something else.</summary>
    internal int Version { get; private set; }
    /// <summary>The box of the visible parts in the world.</summary>
    internal Aabb Bounds { get; private set; } = Aabb.Empty;

    internal int LayerIndex(SortingLayers layers) => _images!.LayerIndex(layers);

    /// <summary>Brings the images, the parts and the bones up to date. False when there is nothing to draw.</summary>
    internal bool Refresh(Scene scene)
    {
        (_shown, _before) = (_before, _shown);
        _shown.Clear();
        Bounds = Aabb.Empty;
        if (_node.Components?.SpriteRig is not { Enabled: true } settings || !Load(scene.ResolveSpriteRig)) return false;
        var rig = Rig!;
        var changed = !ReferenceEquals(rig, _rig);
        if (changed) Bind(rig);
        if (changed || !ReferenceEquals(settings, _settings))
        {
            (_settings, _look) = (settings, settings.Look(rig));
            // The images load and fail as those of a Sprite do.
            _images ??= new(new Node(_node.Name) { Components = new() { Sprite = _look } });
            _images.Settings = _look;
        }
        (_images!.Texture, _images.NormalMap, _images.EmissionMap) = (Texture, NormalMap, EmissionMap);
        if (!_images.Refresh(scene.ResolveSceneTexture)) return false;
        if (changed || !ReferenceEquals(_images.DrawnTexture, _texture) || !ReferenceEquals(_images.DrawnTexture?.Sprites, _sheet))
        {
            (_texture, _sheet) = (_images.DrawnTexture, _images.DrawnTexture?.Sprites);
            _meshes.Clear();
        }

        var moved = Pose();
        for (var part = 0; part < _parts.Length; part++) (_parts[part], _sorted[part]) = (State(part), part);
        // Few parts, and almost in order from one frame to the next: an insertion sort, which keeps equal ones in the order of the list.
        for (var index = 1; index < _sorted.Length; index++)
            for (var at = index; at > 0 && _parts[_sorted[at - 1]].Order > _parts[_sorted[at]].Order; at--)
                (_sorted[at - 1], _sorted[at]) = (_sorted[at], _sorted[at - 1]);
        foreach (var part in _sorted)
        {
            var (sprite, _, tint) = _parts[part];
            if (sprite is null || tint.W <= 0 || Mesh(part, sprite) is not { } mesh) continue;
            _shown.Add(new(mesh, tint, part));
            foreach (var (bone, min, max) in mesh.Boxes)
                Bounds = Bounds.Encapsulate(new Aabb(new(min, 0), new(max, 0)).Transform(_matrices[bone]));
        }
        if (moved || !CollectionsMarshal.AsSpan(_shown).SequenceEqual(CollectionsMarshal.AsSpan(_before))) Version++;
        return _shown.Count > 0;
    }

    private void Bind(SpriteRigAsset rig)
    {
        _rig = rig;
        _rest = rig.RestPose();
        _unrest = Array.ConvertAll(_rest, rest => Matrix3x2.Invert(rest, out var inverse) ? inverse : Matrix3x2.Identity);
        _order = rig.BoneOrder();
        _parents = [.. SpriteRigModel.Of(rig).Nodes.Select(node => node.Parent)];
        (_bones, _world, _matrices) = (new Node?[rig.Bones.Length], new Matrix4x4[rig.Bones.Length], new Matrix4x4[rig.Bones.Length]);
        (_parts, _sorted) = (new (string?, int, Vector4)[rig.Parts.Length], new int[rig.Parts.Length]);
        _bonesAt = -1;
        _meshes.Clear();
    }

    /// <summary>Reads where the bones are. One without a node keeps its place at rest below the one above it.</summary>
    private bool Pose()
    {
        var moved = false;
        // A node that changed anywhere asks for this, so it takes no new array.
        if (_bonesAt != Node.Edits)
        {
            _bonesAt = Node.Edits;
            ModelHierarchy.Match(SpriteRigModel.Of(_rig!), _node, _bones);
        }
        foreach (var bone in _order)
        {
            var shown = _preview is { } pose && bone < pose.Animated.Length ? pose.Animated[bone] : PoseParts.None;
            _world[bone] = _preview is null && _bones[bone] is { } node ? node.WorldMatrix
                : Local(bone, shown) * (_parents[bone] < 0 ? _node.WorldMatrix : _world[_parents[bone]]);
            var matrix = Lift(_unrest[bone]) * _world[bone];
            moved |= matrix != _matrices[bone];
            _matrices[bone] = matrix;
        }
        return moved;

        Matrix4x4 Local(int bone, PoseParts shown)
        {
            var rest = _rig!.Bones[bone];
            if (shown == PoseParts.None && _bones[bone] is null) return Lift(SpriteRigAsset.Place(rest.Position, rest.Rotation, rest.Scale));
            var (position, rotation, scale) = _bones[bone] is { Transform: var own } ? (own.Position, own.Rotation, own.Scale)
                : (new(rest.Position, 0), SpriteRigModel.Turn(rest.Rotation), new(rest.Scale, 1));
            if ((shown & PoseParts.Translation) != 0) position = _preview!.Translation[bone];
            if ((shown & PoseParts.Rotation) != 0) rotation = _preview!.Rotation[bone];
            if ((shown & PoseParts.Scale) != 0) scale = _preview!.Scale[bone];
            return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position);
        }
    }

    private static Matrix4x4 Lift(in Matrix3x2 flat) => new(flat.M11, flat.M12, 0, 0, flat.M21, flat.M22, 0, 0, 0, 0, 1, 0, flat.M31, flat.M32, 0, 1);

    private RigPartMesh? Mesh(int part, string sprite) => _meshes.TryGetValue((part, sprite), out var mesh) ? mesh : CreateMesh(part, sprite);

    private RigPartMesh? CreateMesh(int part, string sprite)
    {
        var source = _rig!.Parts[part].Sprites.FirstOrDefault(each => each.Key == sprite) ?? new RigSprite2D { Region = sprite };
        var found = true;
        var mesh = RigPartMesh.Create(_rig, part, source, _rest, _sheet, (_texture?.Width ?? 1, _texture?.Height ?? 1), region =>
        {
            // A solid square stands for the image while there is none at all; a wrong name in an image shows nothing.
            found = _texture is null;
            if (!found) Warn($"The sprite rig of '{_node.Name}' has no region '{region}' for part '{_rig.Parts[part].Name}'.");
        });
        return _meshes[(part, sprite)] = found ? mesh : null;
    }

    /// <summary>Where a vertex of the rig at rest is in the world.</summary>
    internal Vector3 Skin(Vector2 position, in SkinWeights skin)
    {
        var at = new Vector3(position, 0);
        var sum = Vector3.Zero;
        for (var slot = 0; slot < 4; slot++)
            if (skin.Weights[slot] is > 0 and var weight) sum += Vector3.Transform(at, _matrices[skin.Joint(slot)]) * weight;
        return sum;
    }

    /// <summary>The outlines of the visible parts in the node's space, bent with the bones and counterclockwise around what is solid.</summary>
    internal Vector2[][] Outline(float threshold, float tolerance)
    {
        if (!Matrix4x4.Invert(_node.WorldMatrix, out var toNode)) return [];
        var loops = new List<Vector2[]>();
        foreach (var (mesh, _, _) in _shown)
        {
            // A bone or a placement that mirrors turns the edges round.
            var turned = (mesh.Bends ? 1 : mesh.ToRig.GetDeterminant()) * Determinant(_matrices[mesh.Bone] * toNode) < 0;
            foreach (var loop in mesh.Outline(DrawnTexture, threshold, tolerance))
            {
                var placed = Array.ConvertAll(loop, vertex => Vector3.Transform(Skin(vertex.Position, vertex.Skin), toNode) is var at ? new Vector2(at.X, at.Y) : default);
                if (turned) Array.Reverse(placed);
                loops.Add(placed);
            }
        }
        return [.. loops];

        static float Determinant(in Matrix4x4 matrix) => matrix.M11 * matrix.M22 - matrix.M12 * matrix.M21;
    }

    /// <summary>The number of the front part at a point of the world as seen along <paramref name="ray"/>, or -1. By its triangles, transparent pixels included.</summary>
    internal int Pick(Ray ray, float limit)
    {
        for (var index = _shown.Count - 1; index >= 0; index--)
        {
            var mesh = _shown[index].Mesh;
            for (var corner = 0; corner < mesh.Triangles.Length; corner += 3)
            {
                var (a, b, c) = (At(mesh, corner), At(mesh, corner + 1), At(mesh, corner + 2));
                var (first, second) = (b - a, c - a);
                var across = Vector3.Cross(ray.Direction, second);
                var determinant = Vector3.Dot(first, across);
                if (MathF.Abs(determinant) < 1e-12f) continue;
                var from = ray.Origin - a;
                var u = Vector3.Dot(from, across) / determinant;
                var up = Vector3.Cross(from, first);
                var v = Vector3.Dot(ray.Direction, up) / determinant;
                var distance = Vector3.Dot(second, up) / determinant;
                if (u >= 0 && v >= 0 && u + v <= 1 && distance >= 0 && distance <= limit) return _shown[index].Part;
            }
        }
        return -1;

        Vector3 At(RigPartMesh mesh, int corner) => Skin(mesh.Positions[mesh.Triangles[corner]], mesh.Weights[mesh.Triangles[corner]]);
    }

    private void Warn(string message)
    {
        if (_warned == message) return;
        _warned = message;
        Log.Write(LogLevel.Warning, message, new(LogTopic.Game, _node));
    }
}

public sealed partial class Scene
{
    /// <summary>Loads a sprite rig by its asset key; the same key gives the same rig.</summary>
    internal Func<string, SpriteRigAsset?>? ResolveSpriteRig { get; set; }

    /// <summary>
    /// Adds a node with a Sprite rig under <see cref="Root"/>, with its bones below it and an Animator that plays the rig's first clip.
    /// In a scene that is already running build the node with <see cref="NewSpriteRig"/> and give it to <c>App.Spawn</c>, which starts the Animator.
    /// Remove the node to remove the character.
    /// </summary>
    /// <param name="rig">A rig made in code, in place of the settings' asset.</param>
    /// <param name="texture">A texture the script owns, with the regions the rig names.</param>
    public Node CreateSpriteRig(string name, Vector3 position, SpriteRigSettings settings, SpriteRigAsset? rig = null, Texture? texture = null)
    {
        var node = NewSpriteRig(name, settings, rig, texture);
        node.Transform.Position = position;
        return Root.Add(node);
    }

    /// <summary>As <see cref="CreateSpriteRig"/>, without adding the node to the scene.</summary>
    public Node NewSpriteRig(string name, SpriteRigSettings settings, SpriteRigAsset? rig = null, Texture? texture = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        var node = new Node(name) { Components = new() { SpriteRig = settings } };
        var sprites = node.Runtime.SpriteRig!;
        (sprites.Rig, sprites.Texture) = (rig, texture);
        sprites.Load(ResolveSpriteRig);
        node.Components = node.Components with { Animator = new() { ClipIndex = sprites.Rig is { Clips.Length: > 0 } ? 0 : -1 } };
        sprites.CreateBones();
        return node;
    }

    /// <summary>Adds the bones that a rig joining the running scene lacks, so that scripts and constraints find them.</summary>
    internal void PrepareSpriteRig(Node node)
    {
        if (node.Runtime.SpriteRig is { } rig && rig.Load(ResolveSpriteRig)) rig.CreateBones();
    }

    /// <summary><see cref="PrepareSpriteRig"/> in a running scene, where a script can give the node another rig.</summary>
    /// <param name="animate">Starts the Animator component of the node over.</param>
    internal void RunSpriteRig(Node node, Action<Node, AnimatorSettings> animate)
    {
        PrepareSpriteRig(node);
        if (node.Runtime.SpriteRig is not { } rig) return;
        rig.Swapped = () =>
        {
            PrepareSpriteRig(node);
            rig.ResetBones();
            if (node.Components?.Animator is { Asset: null } settings) animate(node, settings);
        };
    }

    /// <summary>The bones and clips that an Animator on <paramref name="node"/> plays from its Sprite rig, or null without one.</summary>
    internal ModelInstance? BindSpriteRig(Node node, bool animateNodes = true) =>
        node.Runtime.SpriteRig is { } rig && rig.Load(ResolveSpriteRig) ? ModelInstance.Bind(SpriteRigModel.Of(rig.Rig!), node, animateNodes) : null;
}

public sealed partial class AppServices
{
    /// <summary>
    /// The sprite rig of <paramref name="node"/>, or null when it has no Sprite rig component: its bones, what its parts show
    /// and their order. Add one with <see cref="Scene.CreateSpriteRig"/>. Its clips play on <see cref="GetAnimator"/>.
    /// </summary>
    public SpriteRig? GetSpriteRig(Node node)
    {
        if (node.Runtime.SpriteRig is not { } rig) return null;
        rig.Load(_scene.ResolveSpriteRig);
        return rig;
    }

    /// <summary>A sprite rig of the project (<c>.rig2d</c>), to change with <c>with</c> and give to <see cref="SpriteRig.Rig"/>. The same key gives the same one.</summary>
    /// <exception cref="InvalidDataException">The file is not a sprite rig.</exception>
    public SpriteRigAsset LoadSpriteRig(string key) => _scene.ResolveSpriteRig?.Invoke(key)
        ?? throw new FileNotFoundException($"There is no sprite rig '{key}'.", key);
}
