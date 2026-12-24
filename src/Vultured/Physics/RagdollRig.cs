using System.Numerics;

namespace Vultured.Physics;

/// <summary>The bodies of ragdolls in a scene's physics.</summary>
internal sealed class RagdollWorld(Func<PhysicsWorld> world) : IRagdollWorld
{
    public IRagdollRig Create(CharacterRagdoll owner, RagdollProfile profile, RagdollLimb[] limbs, ReadOnlySpan<BonePose> pose, float scale, CharacterController? character) =>
        new RagdollRig(world(), owner, profile, limbs, pose, scale, character);
}

/// <summary>
/// One character's bodies, each in the frame of its bone, and a D6 joint from each to the one that carries it. While a limb
/// is held it is kinematic. A limb set free outside the reach of its joint, as clips often have them, is let back in slowly.
/// </summary>
internal sealed class RagdollRig : IRagdollRig
{
    /// <summary>Seconds the joints take to close to their limits.</summary>
    private const float Closing = 0.5f;
    /// <summary>Metres per second at which something has to come at a held limb to count as a blow.</summary>
    private const float Blow = 1;
    private const float Tightest = 0.02f, Widest = 3.05f;

    private sealed class Part
    {
        public required RagdollLimb Limb;
        public required PhysicsBody Body;
        public D6Joint? Joint;
        public BonePose Target;
        public bool Free, Driven, Open;
        public float Since;
        /// <summary>The angles of the joint when the limb was set free.</summary>
        public Vector3 From;
    }

    private readonly PhysicsWorld _world;
    private readonly CharacterRagdoll _owner;
    private readonly CharacterController? _character;
    private readonly Part[] _parts;
    private readonly int _group;
    private bool _disposed;

    public RagdollRig(PhysicsWorld world, CharacterRagdoll owner, RagdollProfile profile, RagdollLimb[] limbs, ReadOnlySpan<BonePose> pose, float scale, CharacterController? character)
    {
        (_world, _owner, _character, _parts) = (world, owner, character, new Part[limbs.Length]);
        _group = SelfCollision.Take(Masks(profile, limbs));
        try
        {
            for (var index = 0; index < limbs.Length; index++)
            {
                var limb = limbs[index];
                var body = world.CreateCompound(pose[index].Position, pose[index].Rotation);
                _parts[index] = new() { Limb = limb, Body = body, Target = pose[index] };
                body.Owner = owner.Node;
                body.Layer = owner.Settings.Layer;
                var bone = limb.Settings;
                var collider = body.AddCollider(bone.Shape == RagdollShape.Box ? new ColliderShape.Box(bone.BoxSize * scale) : new ColliderShape.Capsule(bone.Radius * scale, bone.Height * scale),
                    bone.Offset * scale, bone.OffsetRotation);
                collider.Name = bone.Bone;
                collider.SetSelfCollision(SelfCollision.Word(_group, index));
                collider.SetQueryable(false);
                body.Mass = bone.Mass * scale * scale * scale;
                body.IsKinematic = true;
                body.LinearDamping = 0.05f;
                body.AngularDamping = 0.3f;
                body.MaxAngularVelocity = 30;
                body.SleepThreshold = 0.02f;
                body.ReportContactImpulses = true;
                if (limb.Parent >= 0) _parts[index].Joint = Join(_parts[limb.Parent], limb, body, scale);
            }
            character?.SetSelfCollision(SelfCollision.Word(_group, RagdollProfile.MaxBones));
        }
        catch
        {
            Dispose();
            throw;
        }
        var weight = _parts.Sum(static part => part.Body.Mass);
        foreach (var part in _parts) part.Body.BlastShare = part.Body.Mass / weight;
        // Without it nothing says how fast a ball came.
        world.KeepsMotion = true;
        world.Stepping += BeforeStep;
        world.ContactImpulse += OnContact;
        world.Blasting += OnBlast;
    }

    /// <summary>For each limb and the capsule, a bit for every other one it passes through.</summary>
    private static uint[] Masks(RagdollProfile profile, RagdollLimb[] limbs)
    {
        var masks = new uint[RagdollProfile.MaxBones + 1];
        const uint capsule = 1u << RagdollProfile.MaxBones;
        masks[RagdollProfile.MaxBones] = uint.MaxValue;
        for (var a = 0; a < limbs.Length; a++)
        {
            masks[a] = capsule;
            for (var b = 0; b < limbs.Length; b++)
                if (!profile.Collides(limbs[a].Settings.Bone, limbs[b].Settings.Bone)) masks[a] |= 1u << b;
        }
        return masks;
    }

    private D6Joint Join(Part parent, RagdollLimb limb, PhysicsBody body, float scale)
    {
        var settings = limb.Settings.Joint ?? new();
        var back = Quaternion.Inverse(parent.Limb.Rest.Rotation);
        var frame = settings.Frame;
        var above = new JointFrame(Vector3.Transform(limb.Rest.Position - parent.Limb.Rest.Position, back) * scale,
            Quaternion.Normalize(back * limb.Rest.Rotation * Quaternion.Normalize(settings.Center) * frame));
        var joint = _world.CreateD6Joint(parent.Body, body, new(above, new(Vector3.Zero, frame)));
        joint.SetMotion(D6Axis.Twist, JointMotion.Limited);
        joint.SetMotion(D6Axis.Swing1, JointMotion.Limited);
        joint.SetMotion(D6Axis.Swing2, JointMotion.Limited);
        Limit(joint, settings, default, 0, null);
        return joint;
    }

    public bool IsFree(int limb) => _parts[limb].Free;
    public PhysicsBody Body(int limb) => _parts[limb].Body;

    public BonePose Read(int limb)
    {
        _parts[limb].Body.GetInterpolatedPose(_world.Alpha, out var position, out var rotation);
        return new(position, Quaternion.Normalize(rotation));
    }

    public (Vector3 Linear, Vector3 Angular) Velocity(int limb)
    {
        var body = _parts[limb].Body;
        var spin = body.AngularVelocity;
        return (body.LinearVelocity - Vector3.Cross(spin, body.CenterOfMass - body.Position), spin);
    }

    public void Follow(ReadOnlySpan<BonePose> targets)
    {
        for (var index = 0; index < _parts.Length; index++) _parts[index].Target = targets[index];
    }

    public void Place(int limb, in BonePose pose)
    {
        _parts[limb].Target = pose;
        _parts[limb].Body.SetPose(pose.Position, pose.Rotation);
    }

    public void Free(int limb, Vector3 linear, Vector3 angular)
    {
        var part = _parts[limb];
        if (part.Free) return;
        (part.Free, part.Since) = (true, 0);
        part.Body.IsKinematic = false;
        part.Body.AngularVelocity = angular;
        part.Body.LinearVelocity = linear + Vector3.Cross(angular, part.Body.CenterOfMass - part.Body.Position);
        if (part.Joint is null) return;
        part.From = Angles(part, Pose(_parts[part.Limb.Parent].Body), Pose(part.Body));
        part.Open = true;
        // Before the first step, or the solver would throw the limb back into its reach.
        Limit(part, 0);
    }

    public void Hold(int limb)
    {
        var part = _parts[limb];
        if (!part.Free) return;
        (part.Free, part.Driven) = (false, false);
        // A body that turns kinematic between two steps would show its last one again.
        part.Target = Pose(part.Body);
        part.Body.IsKinematic = true;
        part.Joint?.SetDrive(D6Drive.Slerp, 0, 0);
    }

    public void Drive(int limb, float stiffness, float damping)
    {
        var part = _parts[limb];
        part.Driven = stiffness > 0;
        part.Joint?.SetDrive(D6Drive.Slerp, stiffness, damping, acceleration: true);
    }

    public void Push(int limb, Vector3 impulse, Vector3? point)
    {
        var body = _parts[limb].Body;
        if (_parts[limb].Free) body.ApplyImpulseAt(impulse, point ?? body.CenterOfMass);
    }

    public float Speed
    {
        get
        {
            var most = 0f;
            foreach (var part in _parts)
                if (part.Free) most = MathF.Max(most, part.Body.LinearVelocity.Length());
            return most;
        }
    }

    public bool Asleep => Array.TrueForAll(_parts, static part => part.Free && part.Body.IsSleeping);

    public bool Solid
    {
        set
        {
            foreach (var part in _parts) part.Body.Colliders[0].SetQueryable(value);
        }
    }

    public int Layer
    {
        set
        {
            foreach (var part in _parts) part.Body.Layer = value;
        }
    }

    public bool CapsuleAway
    {
        set
        {
            if (_character is { IsDestroyed: false }) _character.Away = value;
        }
    }

    public float? Ground(Vector3 from, float distance) => _world.Raycast(from, -Vector3.UnitY, distance, out var hit, null) ? hit.Point.Y : null;

    // A handler of one event may dispose the rig while the world still calls the ones it listed for it.
    private void BeforeStep(float seconds)
    {
        if (_disposed) return;
        foreach (var part in _parts)
        {
            if (!part.Free)
            {
                part.Body.SetKinematicTarget(part.Target.Position, part.Target.Rotation);
                continue;
            }
            if (part.Joint is null) continue;
            if (part.Driven)
            {
                var (above, frames) = (_parts[part.Limb.Parent].Target, part.Joint.Frames);
                part.Joint.SetDriveTarget(Vector3.Zero, Quaternion.Inverse(above.Rotation * frames.A.Rotation) * part.Target.Rotation * frames.B.Rotation);
            }
            if (!part.Open) continue;
            part.Since += seconds;
            part.Open = part.Driven || part.Since < Closing;
            Limit(part, part.Since);
        }
    }

    private void Limit(Part part, float since) => Limit(part.Joint!, part.Limb.Settings.Joint ?? new(), part.From, MathF.Max(0, 1 - since / Closing),
        part.Driven ? Angles(part, _parts[part.Limb.Parent].Target, part.Target) : null);

    /// <summary>Gives a joint its limits, as much wider as it takes to hold the pose it came from and the one it goes to.</summary>
    private static void Limit(D6Joint joint, RagdollJoint settings, Vector3 from, float open, Vector3? to)
    {
        var (low, high) = (float.DegreesToRadians(settings.TwistMin), float.DegreesToRadians(settings.TwistMax));
        var (y, z) = (float.DegreesToRadians(settings.SwingY), float.DegreesToRadians(settings.SwingZ));
        var (least, most, wider) = (low, high, 1f);
        if (open > 0) Hold(from, open);
        if (to is { } wanted) Hold(wanted, 1);
        joint.SetTwistLimit(MathF.Max(least, -MathF.PI), MathF.Min(most, MathF.PI));
        joint.SetSwingLimit(MathF.Min(y * wider, Widest), MathF.Min(z * wider, Widest));

        void Hold(Vector3 angles, float share)
        {
            least = MathF.Min(least, float.Lerp(low, angles.X - Tightest, share));
            most = MathF.Max(most, float.Lerp(high, angles.X + Tightest, share));
            var beyond = MathF.Sqrt(angles.Y * angles.Y / (y * y) + angles.Z * angles.Z / (z * z)) * 1.05f;
            if (beyond > 1) wider = MathF.Max(wider, float.Lerp(1, beyond, share));
        }
    }

    /// <summary>The twist and the two swings of a joint between two poses, as PhysX counts them.</summary>
    private static Vector3 Angles(Part part, in BonePose above, in BonePose own)
    {
        var frames = part.Joint!.Frames;
        var turn = Quaternion.Normalize(Quaternion.Inverse(above.Rotation * frames.A.Rotation) * own.Rotation * frames.B.Rotation);
        if (turn.W < 0) turn = -turn;
        var length = MathF.Sqrt(turn.X * turn.X + turn.W * turn.W);
        var twist = length > 1e-6f ? new Quaternion(turn.X / length, 0, 0, turn.W / length) : Quaternion.Identity;
        var swing = turn * Quaternion.Conjugate(twist);
        return new(2 * MathF.Atan2(twist.X, twist.W), 4 * MathF.Atan2(swing.Y, 1 + swing.W), 4 * MathF.Atan2(swing.Z, 1 + swing.W));
    }

    private static BonePose Pose(PhysicsBody body) => new(body.Position, body.Rotation);

    private void OnContact(ContactImpulseEvent contact)
    {
        if (_disposed) return;
        var (a, b) = (Find(contact.A), Find(contact.B));
        if (a < 0 == b < 0) return;
        var limb = a < 0 ? b : a;
        var other = a < 0 ? contact.A : contact.B;
        if (_parts[limb].Free || !other.IsDynamic || other.IsKinematic) return;
        var impulse = a < 0 ? -contact.ImpulseOnA : contact.ImpulseOnA;
        // The limb pushes what stands in its way, and only what comes at it hits it.
        if (impulse.LengthSquared() < 1e-6f || Vector3.Dot(other.VelocityBefore(contact.Point), Vector3.Normalize(impulse)) < Blow) return;
        // It met a limb that nothing can move. The whole character would have given way.
        var weight = 0f;
        foreach (var part in _parts) weight += part.Body.Mass;
        _owner.Feel(limb, impulse * (weight / (weight + other.Mass)), contact.Point, other.Owner);
    }

    /// <summary>An explosion near a standing character, before it pushes the bodies. The limb nearest to it feels it.</summary>
    private void OnBlast(Vector3 position, float radius, float impulse, uint layers, bool lineOfSight)
    {
        if (_disposed) return;
        var (limb, strength) = (-1, 0f);
        for (var index = 0; index < _parts.Length; index++)
        {
            var body = _parts[index].Body;
            if ((layers & PhysicsLayers.Bit(body.Layer)) == 0 || !_world.IsReached(body, position, radius, lineOfSight) || !_world.ClosestPoint(body, position, out _, out var distance)) continue;
            if (MathF.Abs(impulse) * (1 - distance / radius) is var felt && felt > strength) (limb, strength) = (index, felt);
        }
        if (limb >= 0) _owner.FeelBlast(limb, ForceZones.Away(position, _parts[limb].Body.CenterOfMass) * MathF.CopySign(strength, impulse));
    }

    private int Find(PhysicsBody body)
    {
        for (var index = 0; index < _parts.Length; index++)
            if (ReferenceEquals(_parts[index].Body, body)) return index;
        return -1;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _world.Stepping -= BeforeStep;
        _world.ContactImpulse -= OnContact;
        _world.Blasting -= OnBlast;
        CapsuleAway = false;
        if (_character is { IsDestroyed: false }) _character.SetSelfCollision(0);
        if (!_world.IsDisposed)
            foreach (var part in _parts)
                if (part?.Body is { IsDestroyed: false } body) body.Destroy();
        SelfCollision.Return(_group);
    }
}

/// <summary>
/// Which limbs of one ragdoll pass through each other. PhysX asks from its own threads and gives only the two filter words,
/// so a word names the ragdoll and the limb, and a table for each ragdoll holds the pairs.
/// </summary>
internal static class SelfCollision
{
    private const int LimbBits = 5, GroupBits = 21;
    private const uint LimbMask = (1u << LimbBits) - 1;
    /// <summary>The bits of the word that belong to it; the ones above are flags of the shapes.</summary>
    public const uint Bits = (1u << LimbBits + GroupBits) - 1;

    private static readonly Lock Gate = new();
    private static uint[]?[] s_masks = new uint[]?[64];

    /// <summary>Groups in use, for tests of leaks.</summary>
    internal static int Taken { get { lock (Gate) return s_masks.Count(static masks => masks is not null); } }

    public static int Take(uint[] masks)
    {
        lock (Gate)
        {
            // Group 0 is every shape that belongs to no ragdoll.
            var group = Array.IndexOf(s_masks, null, 1);
            if (group < 0)
            {
                group = s_masks.Length;
                if (group >= 1 << GroupBits) throw new InvalidOperationException("There are too many ragdolls.");
                var grown = new uint[]?[group * 2];
                s_masks.CopyTo(grown, 0);
                grown[group] = masks;
                Volatile.Write(ref s_masks, grown);
            }
            else s_masks[group] = masks;
            return group;
        }
    }

    public static void Return(int group)
    {
        lock (Gate) s_masks[group] = null;
    }

    public static uint Word(int group, int limb) => (uint)group << LimbBits | (uint)limb;

    public static bool Passes(uint a, uint b)
    {
        if ((a & Bits) >> LimbBits is not (> 0 and var group) || (b & Bits) >> LimbBits != group) return false;
        var all = Volatile.Read(ref s_masks);
        return group < all.Length && all[group] is { } masks && (masks[a & LimbMask] & 1u << (int)(b & LimbMask)) != 0;
    }
}
