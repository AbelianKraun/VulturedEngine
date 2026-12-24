using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics;

public sealed unsafe partial class PhysicsWorld
{
    /// <summary>On every shape once the world has had a conveyor: contacts with a surface ask <see cref="MoveBelts"/>.</summary>
    internal const uint BeltBit = 1u << 28;
    private const uint ObjectTypeMask = 0xF;
    private const uint KinematicObject = 1 << 4;

    /// <summary><c>PxContactModifyPair</c> as PhysX lays it out; MagicPhysX's struct loses the pointers of its arrays.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 104)]
    private struct NativeModifyPair
    {
        [FieldOffset(0)] public nint Actor0;
        [FieldOffset(8)] public nint Actor1;
        [FieldOffset(88)] public PxContactSet Contacts;
        [FieldOffset(88)] public uint Count;
    }

    /// <summary>A <c>PxContactModifyCallback</c> made by hand: MagicPhysX binds the class but offers no way to derive from it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BeltCallback
    {
        public void** Methods;
        public nint World;
        public void* Modify;
        public void* Delete;
        public void* DeleteAndFree; // The Itanium ABI has two destructors.
    }

    private BeltCallback* _beltCallback;
    private int _beltVersion;
    private bool _pushing;

    /// <summary>The zones that act in this world; the scene that owns it keeps them up to date.</summary>
    internal ForceZones Zones { get; set; } = new();

    internal bool HasBelts => _beltCallback is not null;

    /// <summary>Gives every simulated body the push of the force zones and of the water it floats in, before a step.</summary>
    internal void ApplyForces(BodySplashes.WaterLookup? waterAt, float seconds)
    {
        var zones = Zones.Items;
        UpdateBelts();
        var active = zones.Count > 0 || waterAt is not null;
        // One more pass after the last zone went wakes the bodies it held in place.
        if (!active && !_pushing) return;
        _pushing = active;
        var gravity = Gravity;
        foreach (var body in _dynamicBodies)
        {
            if (body.IsKinematic) continue;
            var (linear, angular) = waterAt is null ? default : Buoyancy.Lift(body, waterAt, gravity, seconds);
            if (zones.Count > 0)
            {
                var push = ForceZones.Push(zones, ZoneTarget.Body, body.CenterOfMass, body.LinearVelocity, gravity, seconds,
                    body.GravityScale, PhysicsLayers.Bit(body.Layer), body.Owner?.LayerMask ?? uint.MaxValue);
                linear += push.Change;
                if (push.Damping > 0) angular -= body.AngularVelocity * ForceZones.Slowed(push.Damping, seconds);
            }
            body.Push(linear, angular);
        }
    }

    /// <summary>
    /// Pushes the dynamic bodies and characters within <paramref name="radius"/> metres of <paramref name="position"/> away
    /// from it, once. <paramref name="impulse"/> is in N·s at the centre and fades to nothing at the radius, so light
    /// bodies fly further. The distance counts to the nearest point of a body, where the impulse also lands and makes it
    /// spin. A negative impulse pulls in. A character takes it as 70 kg.
    /// </summary>
    /// <param name="layerMask">Layers of the bodies to push. Characters are always pushed.</param>
    /// <param name="lineOfSight">Spares what stands behind a static or kinematic body. Dynamic bodies give no cover.</param>
    /// <returns>How many bodies and characters were pushed.</returns>
    public int Explode(Vector3 position, float radius, float impulse, uint layerMask = PhysicsLayers.All, bool lineOfSight = false)
    {
        ThrowIfDisposed();
        if (!float.IsFinite(position.LengthSquared()) || !(radius > 0) || !float.IsFinite(radius) || !float.IsFinite(impulse))
            throw new ArgumentException("An explosion needs a finite position and impulse and a positive radius.");
        // Whatever it breaks comes apart first, so that it pushes the pieces.
        Blasting?.Invoke(position, radius, impulse, layerMask, lineOfSight);
        var reached = new List<PhysicsBody>();
        OverlapSphere(position, radius, reached, new() { LayerMask = layerMask });
        var pushed = 0;
        foreach (var body in reached)
        {
            if (!body.IsDynamic || body.IsKinematic || !ClosestPoint(body, position, out var point, out var distance) || distance >= radius) continue;
            if (lineOfSight && Covered(position, point) && Covered(position, body.CenterOfMass)) continue;
            body.ApplyImpulseAt(ForceZones.Away(position, body.CenterOfMass) * (impulse * (1 - distance / radius) * body.BlastShare), point);
            pushed++;
        }
        foreach (var character in _characters)
        {
            var (middle, capsuleRadius, halfHeight) = character.TouchCapsule;
            var axis = middle with { Y = Math.Clamp(position.Y, middle.Y - halfHeight, middle.Y + halfHeight) };
            var distance = MathF.Max(0, Vector3.Distance(axis, position) - capsuleRadius);
            if (distance >= radius || (lineOfSight && Covered(position, axis) && Covered(position, middle))) continue;
            character.Push(CharacterDrift.Knockback(position, middle, impulse * (1 - distance / radius)));
            pushed++;
        }
        return pushed;
    }

    /// <summary>An explosion with its position, radius, impulse, layers and whether it needs a line of sight, before it pushes anything.</summary>
    internal event Action<Vector3, float, float, uint, bool>? Blasting;

    /// <summary>Whether an explosion gets to a body.</summary>
    internal bool IsReached(PhysicsBody body, Vector3 position, float radius, bool lineOfSight) =>
        ClosestPoint(body, position, out var point, out var distance) && distance < radius
            && !(lineOfSight && Covered(position, point) && Covered(position, body.CenterOfMass));

    private readonly List<RaycastHit> _coverHits = [];

    private bool Covered(Vector3 from, Vector3 to)
    {
        var way = to - from;
        var length = way.Length();
        if (length < 1e-4f) return false;
        RaycastAll(new Ray(from, way / length), length - 1e-3f, _coverHits);
        return _coverHits.Exists(static hit => hit.Body.IsStatic || hit.Body.IsKinematic);
    }

    // ---- Conveyors ---------------------------------------------------------------------------------------------

    private void UpdateBelts()
    {
        var version = 0;
        foreach (var zone in Zones.Items)
            if (zone.Current.Mode == ForceZoneMode.Conveyor) version = HashCode.Combine(version, RuntimeHelpers.GetHashCode(zone), zone.Version);
        if (version == _beltVersion) return;
        _beltVersion = version;
        if (!HasBelts) EnableBelts();
        foreach (var body in _dynamicBodies)
            if (body.IsSleeping && Zones.Items.Any(zone => zone.Current.Mode == ForceZoneMode.Conveyor
                    && Vector3.Distance(zone.Center, body.Position) < zone.Reach + body.Bulk.Half.Length() * 2))
                body.WakeUp();
    }

    // Contact modification costs a callback per touching pair, so a world without conveyors never asks for it.
    private void EnableBelts()
    {
        _beltCallback = (BeltCallback*)NativeMemory.AllocZeroed((nuint)sizeof(BeltCallback));
        _beltCallback->World = GCHandle.ToIntPtr(_self);
        _beltCallback->Modify = (delegate* unmanaged<BeltCallback*, NativeModifyPair*, uint, void>)&MoveBelts;
        _beltCallback->Delete = _beltCallback->DeleteAndFree = (delegate* unmanaged<BeltCallback*, void>)&KeepBelts;
        _beltCallback->Methods = &_beltCallback->Modify;
        PxScene_setContactModifyCallback_mut(_scene, (PxContactModifyCallback*)_beltCallback);
        foreach (var body in _bodies)
        {
            foreach (var shape in ShapesOf(body)) PhysicsCollider.WriteFilterBit(shape, BeltBit, true);
            ResetFiltering(body);
        }
    }

    private void ReleaseBelts()
    {
        NativeMemory.Free(_beltCallback);
        _beltCallback = null;
    }

    private static bool TouchesSurface(FilterShaderCallbackInfo* info) =>
        (info->filterData0.word1 & info->filterData1.word1 & BeltBit) != 0 && IsSurface(info->attributes0) != IsSurface(info->attributes1);

    private static bool IsSurface(uint attributes) =>
        (attributes & ObjectTypeMask) == (uint)PxFilterObjectType.RigidStatic || (attributes & KinematicObject) != 0;

    /// <summary>
    /// Gives each contact inside a conveyor zone the zone's velocity as the speed at which the two surfaces should slide,
    /// so friction carries the body. PhysX calls it from its worker threads during the step; it only reads.
    /// </summary>
    [UnmanagedCallersOnly]
    private static void MoveBelts(BeltCallback* self, NativeModifyPair* pairs, uint count)
    {
        if (GCHandle.FromIntPtr(self->World).Target is not PhysicsWorld world) return;
        var zones = world.Zones.Items;
        for (var index = 0u; index < count; index++)
        {
            var pair = pairs + index;
            if (!world._byActor.TryGetValue(pair->Actor0, out var first) || !world._byActor.TryGetValue(pair->Actor1, out var second)) continue;
            var firstIsSurface = first.IsStatic || first.IsKinematic;
            var layer = PhysicsLayers.Bit((firstIsSurface ? second : first).Layer);
            for (var contact = 0u; contact < pair->Count; contact++)
            {
                var velocity = ForceZones.Belt(zones, ZoneTarget.Body, *(Vector3*)PxContactSet_getPoint(&pair->Contacts, contact), layer);
                if (velocity == Vector3.Zero) continue;
                PxVec3 target = firstIsSurface ? -velocity : velocity;
                PxContactSet_setTargetVelocity_mut(&pair->Contacts, contact, &target);
            }
        }
    }

    [UnmanagedCallersOnly]
    private static void KeepBelts(BeltCallback* self) { }
}
