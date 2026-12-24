#if !VULTURED_BROWSER
using System.Numerics;
using Vultured.Physics;

namespace Vultured;

/// <summary>Pieces as PhysX bodies: one compound body for all that hang together, with a hull for each piece.</summary>
/// <param name="world">The physics of the scene, made when it is first needed.</param>
/// <param name="follow">Moves a node with its body.</param>
/// <param name="release">Destroys the body of a node.</param>
internal sealed class RigidFragments(SceneBreakables breakables, Func<PhysicsWorld> world, Func<Node, PhysicsBody?> bodyOf,
    Action<Node, PhysicsBody> follow, Action<Node> release) : IFragmentWorld
{
    private readonly Dictionary<PhysicsBody, Fragment> _fragments = [];
    private bool _listening;

    public IFragmentBody? BodyOf(Fragment whole)
    {
        if (bodyOf(whole.Node) is not { IsDestroyed: false } body) return null;
        Listen(whole, body);
        return new RigidFragment(body);
    }

    public IFragmentBody Create(Fragment debris, float density)
    {
        var settings = debris.Owner.Node.Components?.Body ?? new();
        var (position, rotation) = debris.Pose;
        var physics = world();
        var body = physics.CreateCompound(position, rotation, dynamic: true);
        var material = body.OwnedMaterial = physics.CreateMaterial(settings.StaticFriction, settings.DynamicFriction, settings.Restitution);
        if ((debris.Settings.Surface ?? settings.Surface) is { Length: > 0 } surface) material.Surface = surface;
        var hulls = new ColliderShape.ConvexPieces([.. debris.Pieces.Select(debris.HullOf)]);
        body.AddCollider(hulls, material: material).Name = debris.Node.Name;
        body.Density = density;
        body.Layer = settings.Layer;
        // Splinters that roll or spin on for long look wrong.
        body.AngularDamping = MathF.Max(0.5f, settings.AngularDamping);
        body.LinearDamping = settings.LinearDamping;
        body.GravityScale = settings.GravityScale;
        body.BuoyancyDensity = settings.BuoyancyDensity;
        body.Tag = debris.Node;
        Listen(debris, body);
        follow(debris.Node, body);
        return new RigidFragment(body);
    }

    public void Remove(Fragment debris)
    {
        if (debris.Body is RigidFragment { Body: var body }) _fragments.Remove(body);
        release(debris.Node);
    }

    private void Listen(Fragment fragment, PhysicsBody body)
    {
        if (!_listening)
        {
            _listening = true;
            body.World.KeepsMotion = true;
            body.World.ContactImpulse += OnContact;
            body.World.Blasting += OnBlast;
        }
        if (_fragments.Count > 256)
            foreach (var gone in _fragments.Keys.Where(static known => known.IsDestroyed).ToArray()) _fragments.Remove(gone);
        _fragments[body] = fragment;
        body.ReportContactImpulses = true;
    }

    private void OnContact(ContactImpulseEvent contact)
    {
        Hit(contact.A, contact.B, contact.ImpulseOnA);
        Hit(contact.B, contact.A, -contact.ImpulseOnA);

        void Hit(PhysicsBody struck, PhysicsBody by, Vector3 impulse)
        {
            if (struck.IsDestroyed || !_fragments.TryGetValue(struck, out var fragment)) return;
            // Parts of one object that fall on each other would grind it down to its last piece.
            if (_fragments.TryGetValue(by, out var other) && other.Owner == fragment.Owner) return;
            // Only the pieces that are left decide; the ones a hit before this one broke off have bodies of their own.
            var target = fragment.IsDebris ? fragment : fragment.Owner.Whole();
            if (target is null) return;
            impulse = Limit(contact, impulse);
            var (released, absorbed) = breakables.Strike(target, contact.Point, impulse, target.Settings.Radius, by.Owner, throws: false);
            if (released == 0 || !struck.IsStatic && !struck.IsKinematic || by is not { IsDynamic: true, IsDestroyed: false, IsKinematic: false }) return;
            // The solver stopped it at a wall that has given way: it goes on with what breaking did not take.
            var share = absorbed / impulse.Length();
            var (linear, angular) = by.MotionBefore;
            by.LinearVelocity = Vector3.Lerp(linear, by.LinearVelocity, share);
            by.AngularVelocity = Vector3.Lerp(angular, by.AngularVelocity, share);
        }
    }

    /// <summary>
    /// The part of an impulse that stops what came at the other body. The rest carries weight: what lies on an object presses
    /// in every step and would wear it down.
    /// </summary>
    private static Vector3 Limit(ContactImpulseEvent contact, Vector3 impulse)
    {
        var size = impulse.Length();
        if (!(size > 0)) return impulse;
        var (a, b) = (contact.A, contact.B);
        var closing = MathF.Abs(Vector3.Dot(a.VelocityBefore(contact.Point) - b.VelocityBefore(contact.Point), impulse / size));
        var inverse = Inverse(a) + Inverse(b);
        // Twice what stops it: enough to throw it back as fast as it came.
        return inverse > 0 ? impulse * MathF.Min(1, 2 * closing / inverse / size) : impulse;

        static float Inverse(PhysicsBody body) => body is { IsDynamic: true, IsKinematic: false } ? 1 / body.Mass : 0;
    }

    private void OnBlast(Vector3 position, float radius, float impulse, uint layerMask, bool lineOfSight)
    {
        foreach (var target in breakables.Targets())
        {
            if (target.Body is not RigidFragment { IsGone: false, Body: var body } || (layerMask & PhysicsLayers.Bit(body.Layer)) == 0) continue;
            if (body.World.IsReached(body, position, radius, lineOfSight)) breakables.Blast(target, position, radius, impulse);
        }
    }
}

internal sealed class RigidFragment(PhysicsBody body) : IFragmentBody
{
    private readonly Dictionary<int, PhysicsCollider> _pieces = [];
    private List<PhysicsCollider>? _authored;
    private float _mass;
    private bool _held;

    public PhysicsBody Body => body;
    public bool IsGone => body.IsDestroyed;
    public bool IsFree => !body.IsDestroyed && body.IsDynamic && !body.IsKinematic;
    public float Mass => body.Mass;
    public (Vector3, Quaternion) Pose => (body.Position, body.Rotation);
    public Vector3 Linear => IsFree ? body.LinearVelocity : default;
    public Vector3 Angular => IsFree ? body.AngularVelocity : default;
    public Vector3 VelocityAt(Vector3 point) => IsFree ? body.LinearVelocity + Vector3.Cross(body.AngularVelocity, point - body.CenterOfMass) : default;

    public void SetMotion(Vector3 linear, Vector3 angular)
    {
        if (IsFree) (body.LinearVelocity, body.AngularVelocity) = (linear, angular);
    }

    public void Push(Vector3 impulse, Vector3 point)
    {
        if (IsFree) body.ApplyImpulseAt(impulse, point);
    }

    public void Take(Fragment fragment, float density)
    {
        if (body.IsDestroyed) return;
        var free = IsFree;
        var (center, linear, angular) = (body.CenterOfMass, Linear, Angular);
        if (_authored is null)
        {
            _authored = [.. body.Colliders.Where(static collider => collider.Enabled)];
            if (body.IsDynamic) _mass = body.Mass;
        }
        var surface = _authored.Count > 0 ? _authored[0].Material : body.OwnedMaterial;
        foreach (var piece in fragment.Pieces)
        {
            if (_pieces.ContainsKey(piece)) continue;
            var collider = body.AddCollider(new ColliderShape.Convex(fragment.HullOf(piece)), material: surface);
            collider.Name = $"Piece {piece}";
            _pieces.Add(piece, collider);
        }
        var kept = fragment.Pieces.ToHashSet();
        foreach (var (piece, collider) in _pieces)
        {
            if (kept.Contains(piece)) continue;
            collider.Destroy();
            _pieces.Remove(piece);
        }
        // Last, so that the body never stands without a shape.
        foreach (var collider in _authored)
            if (!collider.IsDestroyed) collider.Enabled = false;
        if (!free) return;
        if (fragment.Pieces.Count > 0)
        {
            body.Density = density;
            // The middle of what is left goes on as it did while it was a point of the whole.
            SetMotion(linear + Vector3.Cross(angular, body.CenterOfMass - center), angular);
        }
        else (body.IsKinematic, _held) = (true, true);
    }

    public void Restore()
    {
        if (body.IsDestroyed || _authored is null) return;
        foreach (var collider in _authored)
            if (!collider.IsDestroyed) collider.Enabled = true;
        foreach (var collider in _pieces.Values) collider.Destroy();
        _pieces.Clear();
        _authored = null;
        if (_held) (body.IsKinematic, _held) = (false, false);
        if (body.IsDynamic) body.Mass = _mass;
    }
}
#endif
