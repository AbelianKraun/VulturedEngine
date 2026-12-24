using System.Numerics;
using Vultured.Physics;

namespace Vultured;

/// <summary>What a query against hitboxes found.</summary>
/// <param name="Node">The character: the node with the Hitboxes component.</param>
/// <param name="Bone">The bone that carries the hitbox, or "" for the component's own node.</param>
/// <param name="Name">The name of the hitbox.</param>
/// <param name="Group">The damage group of the hitbox.</param>
/// <param name="Point">Where the hitbox was touched, in the world. An overlap gives the point of the hitbox nearest to the centre asked about.</param>
/// <param name="Normal">Out of the hitbox at that point.</param>
/// <param name="Distance">How far the ray or shape had travelled.</param>
public readonly record struct HitboxHit(Node Node, string Bone, string Name, string Group, Vector3 Point, Vector3 Normal, float Distance)
{
    /// <summary>The scene node of the bone, to hang an arrow or an effect from.</summary>
    public Node BoneNode { get; init; } = Node;
}

/// <summary>What a hitbox query may find. The default finds every hitbox that is on.</summary>
public sealed record HitboxFilter
{
    public static HitboxFilter Default { get; } = new();

    /// <summary>Bit <c>n</c> accepts components on <see cref="HitboxesSettings.Layer"/> <c>n</c>.</summary>
    public uint LayerMask { get; init; } = PhysicsLayers.All;
    /// <summary>Finds only this damage group. Null finds all.</summary>
    public string? Group { get; init; }
    /// <summary>One node the query passes by with everything below it, such as the one who shoots.</summary>
    public Node? Ignore { get; init; }
    /// <summary>
    /// Brings the pose of a character that nobody sees up to the moment before testing it, so that a shot at someone behind
    /// the camera is right. Only the characters the query comes near are posed.
    /// </summary>
    public bool RefreshCulled { get; init; } = true;
}

/// <summary>
/// Rays, moving shapes and overlaps against the Hitboxes components of the loaded scenes, in the pose the bones have now.
/// Nothing else stops a query: ask <c>App.Physics</c> too and compare the distances to know whether a wall was in the way.
/// In <c>LateUpdate</c> the bones are where the frame draws them; earlier, constraints and springs have not moved them yet.
/// </summary>
public sealed class SceneHitboxes
{
    private sealed class Body
    {
        public required HitboxesSettings Settings;
        public required bool Valid;
        public required Group[] Groups;
        /// <summary>The node's <see cref="Node.BranchEdits"/> it was resolved at.</summary>
        public required long Edits;
    }

    /// <summary>The hitboxes that one animator moves, or none.</summary>
    /// <param name="Shapes">Those that are on. Unscale takes the scale the bone has at rest out of its matrix.</param>
    private sealed record Group(Animator? Animator, (HitboxSettings Hitbox, Node Bone, Vector3 Unscale)[] Shapes)
    {
        /// <summary>How far a hitbox reaches from its bone, in metres of the model.</summary>
        public float Reach { get; init; }
        /// <summary>Those that hang from a bone on a node of the scene, such as the tip of a spear, with their own reach.</summary>
        public (Node Node, Node Bone, float Reach)[] Hanging { get; init; } = [];
        /// <summary>The ball around the clips says nothing of one of them.</summary>
        public bool Unbounded { get; init; }
    }

    private readonly Scene _scene;
    private readonly Func<Node, Matrix4x4> _place;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Node, Body> _bodies = new();
    private readonly List<Node> _nodes = [];
    private readonly List<HitboxHit> _hits = [];
    private long _nodesAt = -1;

    /// <param name="place">Where a bone is, for an editor that poses only the skins. The bone's node says it otherwise.</param>
    internal SceneHitboxes(Scene scene, Func<Node, Matrix4x4>? place = null)
    {
        _scene = scene;
        _place = place ?? (static bone => bone.WorldMatrix);
    }

    /// <summary>The first hitbox along a ray.</summary>
    /// <param name="direction">Any length; distances are in metres.</param>
    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out HitboxHit hit, HitboxFilter? filter = null) =>
        Nearest(RaycastAll(origin, direction, maxDistance, _hits, filter), out hit);

    /// <inheritdoc cref="Raycast(Vector3, Vector3, float, out HitboxHit, HitboxFilter?)"/>
    public bool Raycast(Ray ray, float maxDistance, out HitboxHit hit, HitboxFilter? filter = null) => Raycast(ray.Origin, ray.Direction, maxDistance, out hit, filter);

    /// <summary>Every hitbox along a ray, nearest first, written to <paramref name="results"/>, which is cleared first.</summary>
    public int RaycastAll(Vector3 origin, Vector3 direction, float maxDistance, List<HitboxHit> results, HitboxFilter? filter = null)
    {
        var ray = new Ray(origin, Unit(direction));
        return Find(new(origin, 0), ray.Direction, maxDistance, results, filter, (in RoundedBox shape, out float distance, out Vector3 point, out Vector3 normal) =>
        {
            var met = shape.Hit(ray, maxDistance, out distance, out normal);
            point = ray.GetPoint(distance);
            return met;
        });
    }

    /// <summary>The first hitbox a moving ball touches.</summary>
    public bool SphereCast(Vector3 center, float radius, Vector3 direction, float maxDistance, out HitboxHit hit, HitboxFilter? filter = null) =>
        Nearest(Cast(new(center, Quaternion.Identity, default, Positive(radius)), direction, maxDistance, _hits, filter), out hit);

    /// <summary>The first hitbox a moving capsule touches, from the centre of one round end to that of the other.</summary>
    public bool CapsuleCast(Vector3 point0, Vector3 point1, float radius, Vector3 direction, float maxDistance, out HitboxHit hit, HitboxFilter? filter = null) =>
        Nearest(Cast(RoundedBox.Capsule(point0, point1, Positive(radius)), direction, maxDistance, _hits, filter), out hit);

    /// <summary>The first hitbox a moving box touches.</summary>
    public bool BoxCast(Vector3 center, Vector3 halfExtents, Quaternion orientation, Vector3 direction, float maxDistance, out HitboxHit hit, HitboxFilter? filter = null) =>
        Nearest(Cast(Box(center, halfExtents, orientation), direction, maxDistance, _hits, filter), out hit);

    /// <summary>Every hitbox a moving ball touches, nearest first, written to <paramref name="results"/>, which is cleared first.</summary>
    public int SphereCastAll(Vector3 center, float radius, Vector3 direction, float maxDistance, List<HitboxHit> results, HitboxFilter? filter = null) =>
        Cast(new(center, Quaternion.Identity, default, Positive(radius)), direction, maxDistance, results, filter);

    /// <summary>As <see cref="SphereCastAll"/>, for a capsule such as a blade between two frames.</summary>
    public int CapsuleCastAll(Vector3 point0, Vector3 point1, float radius, Vector3 direction, float maxDistance, List<HitboxHit> results, HitboxFilter? filter = null) =>
        Cast(RoundedBox.Capsule(point0, point1, Positive(radius)), direction, maxDistance, results, filter);

    /// <summary>As <see cref="SphereCastAll"/>, for a box.</summary>
    public int BoxCastAll(Vector3 center, Vector3 halfExtents, Quaternion orientation, Vector3 direction, float maxDistance, List<HitboxHit> results, HitboxFilter? filter = null) =>
        Cast(Box(center, halfExtents, orientation), direction, maxDistance, results, filter);

    /// <summary>Every hitbox a ball touches, the one nearest to its centre first, written to <paramref name="results"/>, which is cleared first.</summary>
    public int OverlapSphere(Vector3 center, float radius, List<HitboxHit> results, HitboxFilter? filter = null) =>
        Overlap(new(center, Quaternion.Identity, default, Positive(radius)), results, filter);

    /// <inheritdoc cref="OverlapSphere"/>
    public int OverlapCapsule(Vector3 point0, Vector3 point1, float radius, List<HitboxHit> results, HitboxFilter? filter = null) =>
        Overlap(RoundedBox.Capsule(point0, point1, Positive(radius)), results, filter);

    /// <inheritdoc cref="OverlapSphere"/>
    public int OverlapBox(Vector3 center, Vector3 halfExtents, Quaternion orientation, List<HitboxHit> results, HitboxFilter? filter = null) =>
        Overlap(Box(center, halfExtents, orientation), results, filter);

    /// <summary>
    /// Brings the bones of <paramref name="node"/>'s model up to this moment when culling left them behind. Queries do it by
    /// themselves; a script that reads the bones calls it.
    /// </summary>
    public void Refresh(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        foreach (var scene in Scenes) scene.Animation.Above(node)?.Refresh(springs: false);
    }

    /// <summary>
    /// Gives <paramref name="node"/> the hitboxes <see cref="HitboxFit.ToModel"/> makes for its Animator's model, in place of
    /// those it has. The layer stays. Returns what it gave.
    /// </summary>
    /// <exception cref="ArgumentException">The node has no Animator with a model.</exception>
    public HitboxesSettings Fit(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var model = Scenes.Select(scene => scene.Animation.Of(node)).FirstOrDefault(static animator => animator is not null)?.Model.Data
            ?? throw new ArgumentException($"'{node.Name}' has no Animator whose model hitboxes could fit.", nameof(node));
        var settings = (node.Components?.Hitboxes ?? new()) with { Shapes = HitboxFit.ToModel(model) };
        node.Components = (node.Components ?? new()) with { Hitboxes = settings };
        return settings;
    }

    /// <summary>The settings of the hitbox called <paramref name="name"/> on <paramref name="node"/>, or null.</summary>
    public HitboxSettings? Get(Node node, string name) => node.Components?.Hitboxes?.Shapes?.FirstOrDefault(shape => shape.Name == name);

    /// <summary>Replaces the hitbox of the same name on <paramref name="node"/>, or adds it, with the component when that is missing.</summary>
    /// <exception cref="ArgumentException">A setting is out of range.</exception>
    public void Set(Node node, HitboxSettings hitbox)
    {
        ArgumentNullException.ThrowIfNull(hitbox);
        var settings = node.Components?.Hitboxes ?? new();
        var shapes = settings.Shapes ?? [];
        var index = Array.FindIndex(shapes, shape => shape.Name == hitbox.Name);
        settings = settings with { Shapes = index < 0 ? [.. shapes, hitbox] : [.. shapes[..index], hitbox, .. shapes[(index + 1)..]] };
        settings.Validate();
        node.Components = (node.Components ?? new()) with { Hitboxes = settings };
    }

    /// <summary>Removes the hitbox called <paramref name="name"/> from <paramref name="node"/>.</summary>
    public bool Remove(Node node, string name)
    {
        if (node.Components?.Hitboxes is not { Shapes: { } shapes } settings || shapes.All(shape => shape.Name != name)) return false;
        node.Components = node.Components with { Hitboxes = settings with { Shapes = [.. shapes.Where(shape => shape.Name != name)] } };
        return true;
    }

    /// <summary>Draws the hitboxes of every character as debug lines in this frame, coloured by group.</summary>
    public void Draw(HitboxFilter? filter = null)
    {
        filter ??= HitboxFilter.Default;
        foreach (var node in Nodes())
            if (Accepts(node, filter)) Draw(node, filter.Group);
    }

    // What the editor and the queries share

    private IReadOnlyList<Scene> Scenes => _scene.LoadedWith ?? [_scene];

    private delegate bool Test(in RoundedBox shape, out float distance, out Vector3 point, out Vector3 normal);

    private int Cast(RoundedBox cast, Vector3 direction, float maxDistance, List<HitboxHit> results, HitboxFilter? filter)
    {
        direction = Unit(direction);
        return Find(cast.Bounds, direction, maxDistance, results, filter, (in RoundedBox shape, out float distance, out Vector3 point, out Vector3 normal) =>
            shape.Meets(cast, direction, maxDistance, out distance, out point, out normal));
    }

    private int Overlap(RoundedBox area, List<HitboxHit> results, HitboxFilter? filter)
    {
        var center = new RoundedBox(area.Center, Quaternion.Identity, default, 0);
        Find(area.Bounds, Vector3.UnitY, 0, results, filter, (in RoundedBox shape, out float distance, out Vector3 point, out Vector3 normal) =>
        {
            distance = 0;
            if (!shape.Overlaps(area))
            {
                (point, normal) = (default, default);
                return false;
            }
            distance = shape.Distance(center, out point, out normal);
            if (distance == 0) (point, normal) = (area.Center, Vector3.UnitY);
            return true;
        });
        for (var index = 0; index < results.Count; index++) results[index] = results[index] with { Distance = 0 };
        return results.Count;
    }

    private int Find(BoundingSphere from, Vector3 direction, float maxDistance, List<HitboxHit> results, HitboxFilter? filter, Test test)
    {
        ArgumentNullException.ThrowIfNull(results);
        if (!(maxDistance >= 0)) throw new ArgumentOutOfRangeException(nameof(maxDistance));
        results.Clear();
        filter ??= HitboxFilter.Default;
        foreach (var node in Nodes())
        {
            if (!Accepts(node, filter) || Resolve(node) is not { } body) continue;
            foreach (var limbs in body.Groups)
            {
                if (limbs.Animator is { } animator)
                {
                    // An animated character is far bigger to miss than to hit, and most are missed.
                    if (!limbs.Unbounded && !Near(Around(animator, limbs), from, direction, maxDistance)) continue;
                    if (filter.RefreshCulled && animator.UpdateState is AnimatorUpdate.Culled or AnimatorUpdate.Stopped) animator.Refresh(springs: false);
                }
                foreach (var (hitbox, bone, unscale) in limbs.Shapes)
                {
                    if (filter.Group is { } group && group != hitbox.Group) continue;
                    var shape = Place(hitbox, bone, unscale);
                    if (!Near(shape.Bounds, from, direction, maxDistance) || !test(shape, out var distance, out var point, out var normal)) continue;
                    results.Add(new(node, hitbox.Bone, hitbox.Name, hitbox.Group, point, normal, distance) { BoneNode = bone });
                }
            }
        }
        results.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        return results.Count;
    }

    private bool Accepts(Node node, HitboxFilter filter)
    {
        if (node.Components?.Hitboxes is not { Enabled: true } settings || settings.Layer is < 0 or > 31 || (filter.LayerMask & 1u << settings.Layer) == 0) return false;
        if (filter.Ignore is null) return true;
        for (var above = node; above is not null; above = above.Parent)
            if (above == filter.Ignore) return false;
        return true;
    }

    private static BoundingSphere Around(Animator animator, Group limbs)
    {
        var sphere = animator.MotionBounds;
        var axes = HitboxFit.AxisLengths(animator.Model.Root.WorldMatrix);
        var scale = MathF.Max(axes.X, MathF.Max(axes.Y, axes.Z));
        var reach = limbs.Reach * scale;
        // Whatever the pose is, what hangs from a bone stays as far from it.
        foreach (var (node, bone, own) in limbs.Hanging)
            reach = MathF.Max(reach, Vector3.Distance(node.WorldMatrix.Translation, bone.WorldMatrix.Translation) + own * scale);
        return sphere with { Radius = sphere.Radius + reach };
    }

    /// <summary>Whether a ball that travels along a line comes near another.</summary>
    private static bool Near(in BoundingSphere target, in BoundingSphere from, Vector3 direction, float maxDistance)
    {
        var way = target.Center - from.Center;
        var along = Math.Clamp(Vector3.Dot(way, direction), 0, maxDistance);
        var reach = target.Radius + from.Radius + 1e-3f;
        return (way - direction * along).LengthSquared() <= reach * reach;
    }

    private Animator? Animator(Node bone)
    {
        foreach (var scene in Scenes)
            if (scene.Animation.Above(bone) is { } animator) return animator;
        return null;
    }

    private IEnumerable<Node> Nodes()
    {
        if (_nodesAt != Node.Edits)
        {
            _nodesAt = Node.Edits;
            _nodes.Clear();
            foreach (var scene in Scenes) Collect(scene.Root);
        }
        return _nodes;

        void Collect(Node node)
        {
            if (node.Components?.Hitboxes is not null) _nodes.Add(node);
            var children = node.Children;
            for (var index = 0; index < children.Count; index++) Collect(children[index]);
        }
    }

    /// <summary>The hitboxes of a node with their bones, or null while the settings are wrong.</summary>
    private Body? Resolve(Node node)
    {
        var settings = node.Components!.Hitboxes!;
        var known = _bodies.TryGetValue(node, out var body);
        if (known && body!.Edits == node.BranchEdits && ReferenceEquals(body.Settings, settings) && Current(body)) return body.Valid ? body : null;
        // Something below the node changed: the bones are looked up again, but a fault is told only once.
        var told = known && ReferenceEquals(body!.Settings, settings);
        var valid = true;
        try { settings.Validate(); }
        catch (ArgumentException error)
        {
            valid = false;
            if (!told) Log.Write(LogLevel.Warning, $"Hitboxes on '{node.Name}': {error.Message}", new(LogTopic.Game, node));
        }
        var shapes = new List<(Animator? Animator, HitboxSettings Hitbox, Node Bone, Vector3 Unscale)>();
        if (valid)
        {
            Matrix4x4.Invert(node.WorldMatrix, out var back);
            foreach (var hitbox in settings.Shapes ?? [])
            {
                if (!hitbox.Enabled) continue;
                var bone = hitbox.Bone.Length == 0 ? node : node.Find(hitbox.Bone);
                if (bone is null)
                {
                    if (!told) Log.Write(LogLevel.Warning, $"Hitboxes on '{node.Name}': there is no bone '{hitbox.Bone}' for '{hitbox.Name}'.", new(LogTopic.Game, node));
                    continue;
                }
                var animator = Animator(bone);
                var rest = bone == node ? Vector3.One : animator?.Model.RestScale(bone) ?? HitboxFit.AxisLengths(bone.WorldMatrix * back);
                shapes.Add((animator, hitbox, bone, Vector3.One / Vector3.Max(rest, new(1e-6f))));
            }
        }
        body = new()
        {
            Settings = settings, Valid = valid, Edits = node.BranchEdits,
            Groups = [.. shapes.GroupBy(shape => shape.Animator, (animator, limbs) => Gather(animator, [.. limbs.Select(limb => (limb.Hitbox, limb.Bone, limb.Unscale))]))],
        };
        _bodies.AddOrUpdate(node, body);
        return valid ? body : null;
    }

    /// <summary>Whether the bones still belong to the animators they were found with: one above the node may have come or gone.</summary>
    private bool Current(Body body)
    {
        foreach (var limbs in body.Groups)
            if (!ReferenceEquals(Animator(limbs.Shapes[0].Bone), limbs.Animator)) return false;
        return true;
    }

    private static Group Gather(Animator? animator, (HitboxSettings Hitbox, Node Bone, Vector3 Unscale)[] shapes)
    {
        if (animator is null) return new(animator, shapes);
        var (reach, unbounded) = (0f, animator.Model.Reach is not { IsEmpty: false });
        var hanging = new List<(Node, Node, float)>();
        foreach (var (hitbox, bone, _) in shapes)
        {
            var own = hitbox.Offset.Length() + Place(hitbox).Bounds.Radius;
            if (animator.Model.KnownBone(bone) is not { } known) unbounded = true;
            else if (known == bone) reach = MathF.Max(reach, own);
            else hanging.Add((bone, known, own));
        }
        return new(animator, shapes) { Reach = reach, Hanging = [.. hanging], Unbounded = unbounded };
    }

    private static RoundedBox Place(HitboxSettings hitbox) => hitbox.Shape switch
    {
        HitboxShape.Box => new(hitbox.Offset, hitbox.OffsetRotation, hitbox.BoxSize / 2, 0),
        HitboxShape.Sphere => new(hitbox.Offset, hitbox.OffsetRotation, default, hitbox.Radius),
        _ => new(hitbox.Offset, hitbox.OffsetRotation, new(0, MathF.Max(0, hitbox.Height / 2 - hitbox.Radius), 0), hitbox.Radius),
    };

    /// <summary>The shape in the world, on its bone.</summary>
    private RoundedBox Place(HitboxSettings hitbox, Node bone, Vector3 unscale)
    {
        var (center, rotation, scale) = Frame(bone, unscale);
        var shape = Place(hitbox);
        var extent = Vector3.Abs(scale);
        var turned = Quaternion.Normalize(rotation * hitbox.OffsetRotation);
        var radius = shape.Radius * ColliderFit.RadiusScale(hitbox.Collider.Shape, extent);
        var half = hitbox.Shape == HitboxShape.Capsule ? new(0, MathF.Max(0, hitbox.Height / 2 * extent.Y - radius), 0) : shape.Half * extent;
        return new(center + Vector3.Transform(hitbox.Offset * scale, rotation), turned, half, radius);
    }

    /// <summary>Where the measures of a hitbox count from: the bone's place, its turn, and its scale over the rest pose.</summary>
    private (Vector3 Center, Quaternion Rotation, Vector3 Scale) Frame(Node bone, Vector3 unscale)
    {
        var world = _place(bone);
        var lengths = HitboxFit.AxisLengths(world);
        var pure = Matrix4x4.CreateScale(Vector3.One / Vector3.Max(lengths, new(1e-9f))) * (world with { Translation = default });
        return (world.Translation, Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(pure)), lengths * unscale);
    }

    /// <summary>The hitboxes of <paramref name="node"/> that are on, with the frame each is measured in.</summary>
    internal IEnumerable<(HitboxSettings Hitbox, Vector3 Center, Quaternion Rotation, Vector3 Scale)> Frames(Node node)
    {
        if (node.Components?.Hitboxes is null || Resolve(node) is not { } body) yield break;
        foreach (var (hitbox, bone, unscale) in body.Groups.SelectMany(static limbs => limbs.Shapes))
        {
            var (center, rotation, scale) = Frame(bone, unscale);
            yield return (hitbox, center, rotation, scale);
        }
    }

    internal void Draw(Node node, string? group = null)
    {
        if (Resolve(node) is not { } body) return;
        foreach (var (hitbox, bone, unscale) in body.Groups.SelectMany(static limbs => limbs.Shapes))
            if (group is null || group == hitbox.Group) Draw(Place(hitbox, bone, unscale), Color(hitbox.Group));
    }

    /// <summary>The colour a damage group is drawn in.</summary>
    internal static Vector4 Color(string group) => group switch
    {
        HitboxGroups.Head => new(1, 0.25f, 0.2f, 1),
        HitboxGroups.Body => new(1, 0.72f, 0.15f, 1),
        HitboxGroups.Arms => new(0.3f, 0.85f, 0.4f, 1),
        HitboxGroups.Legs => new(0.3f, 0.6f, 1, 1),
        _ => new(0.85f, 0.45f, 1, 1),
    };

    internal static void Draw(in RoundedBox shape, Vector4 color)
    {
        if (shape.Radius == 0)
        {
            Span<Vector3> corners = stackalloc Vector3[8];
            for (var index = 0; index < 8; index++)
                corners[index] = At(shape, new((index & 1) * 2 - 1, (index >> 1 & 1) * 2 - 1, (index >> 2) * 2 - 1), 0);
            for (var index = 0; index < 8; index++)
                for (var bit = 1; bit <= 4; bit <<= 1)
                    if ((index & bit) == 0) DebugDraw.Line(corners[index], corners[index | bit], color);
            return;
        }
        const int sides = 16;
        for (var side = 0; side < sides; side++)
        {
            var (sin, cos) = MathF.SinCos(side * MathF.Tau / sides);
            var (nextSin, nextCos) = MathF.SinCos((side + 1) * MathF.Tau / sides);
            foreach (var end in shape.Half.Y > 0 ? (ReadOnlySpan<float>)[-1, 1] : [1])
                DebugDraw.Line(Round(shape, new(cos, 0, sin), end), Round(shape, new(nextCos, 0, nextSin), end), color);
            foreach (var flat in (ReadOnlySpan<Vector3>)[Vector3.UnitX, Vector3.UnitZ])
                DebugDraw.Line(Round(shape, flat * cos + Vector3.UnitY * sin, Side(sin, nextSin)), Round(shape, flat * nextCos + Vector3.UnitY * nextSin, Side(sin, nextSin)), color);
            if (shape.Half.Y > 0 && side % (sides / 4) == 0)
                DebugDraw.Line(Round(shape, new(cos, 0, sin), -1), Round(shape, new(cos, 0, sin), 1), color);
        }

        static float Side(float a, float b) => a + b >= 0 ? 1 : -1;
        static Vector3 Round(in RoundedBox shape, Vector3 way, float end) => At(shape, new(0, end, 0), 0) + Vector3.Transform(way * shape.Radius, shape.Rotation);
        static Vector3 At(in RoundedBox shape, Vector3 corner, float grow) => shape.Center + Vector3.Transform(corner * (shape.Half + new Vector3(grow)), shape.Rotation);
    }

    private static bool Nearest(int count, List<HitboxHit> hits, out HitboxHit hit)
    {
        hit = count > 0 ? hits[0] : default;
        return count > 0;
    }

    private bool Nearest(int count, out HitboxHit hit) => Nearest(count, _hits, out hit);

    private static Vector3 Unit(Vector3 direction) => direction.LengthSquared() is > 1e-12f and < float.PositiveInfinity ? Vector3.Normalize(direction)
        : throw new ArgumentException("Give a direction.", nameof(direction));

    private static float Positive(float radius) => radius > 0 && float.IsFinite(radius) ? radius : throw new ArgumentOutOfRangeException(nameof(radius));

    private static RoundedBox Box(Vector3 center, Vector3 half, Quaternion orientation) => half is { X: > 0, Y: > 0, Z: > 0 } && float.IsFinite(half.LengthSquared())
        ? new(center, Quaternion.Normalize(orientation), half, 0) : throw new ArgumentOutOfRangeException(nameof(half));
}

public sealed partial class AppServices
{
    /// <summary>
    /// Shots, blows and touches against the bones of characters: rays, moving shapes and overlaps that say which bone and
    /// which damage group they hit. Characters need a Hitboxes component, which <see cref="SceneHitboxes.Fit"/> can make.
    /// </summary>
    public SceneHitboxes Hitboxes
    {
        get
        {
            // A script may ask before the first frame has planned the animators.
            _scene.Animation.Follow(Animators);
            return field ??= new(_scene);
        }
    }
}
