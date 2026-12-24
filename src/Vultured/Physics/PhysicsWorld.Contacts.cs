using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics;

/// <summary>Net normal impulse on A in N·s (B receives its opposite), at the impulse-weighted contact point.</summary>
public readonly record struct ContactImpulseEvent(PhysicsBody A, PhysicsBody B, Vector3 Point, Vector3 ImpulseOnA);

public sealed unsafe partial class PhysicsWorld
{
    internal const uint ContactReportBit = 1u << 31;
    internal const uint SweptBit = 1u << 30;
    internal const uint CollisionReportBit = 1u << 29;
    private const PxPairFlags TouchFlags = PxPairFlags.NotifyTouchFound | PxPairFlags.NotifyTouchPersists | PxPairFlags.NotifyContactPoints;
    private readonly List<ContactImpulseEvent> _pendingContactImpulses = [];

    /// <summary>
    /// <c>PxContactPair</c> as PhysX lays it out. MagicPhysX's struct lacks one of the pointers: its flags and events read
    /// other fields, and its size steps to the wrong place for every pair after the first.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct NativeContactPair
    {
        [FieldOffset(0)] public nint Shape0;
        [FieldOffset(8)] public nint Shape1;
        [FieldOffset(48)] public PxContactPairFlags Flags;
        [FieldOffset(50)] public PxPairFlags Events;
    }

    /// <summary>Raised after a fixed step for body pairs with <see cref="PhysicsBody.ReportContactImpulses"/> enabled on either side.</summary>
    public event Action<ContactImpulseEvent>? ContactImpulse;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static PxFilterFlags ContactFilter(FilterShaderCallbackInfo* info)
    {
        // MagicPhysX ran the default shader first. A suppressed pair has no flags.
        if (*info->pairFlags == 0) return PxFilterFlags.Suppress;
        var a = info->filterData0;
        var b = info->filterData1;
        // Shapes without authored simulation data (such as controllers) use the default layer.
        if ((a.word3 != 0 && (a.word2 & (b.word3 == 0 ? 1u : b.word3)) == 0) ||
            (b.word3 != 0 && (b.word2 & (a.word3 == 0 ? 1u : a.word3)) == 0))
            return PxFilterFlags.Suppress;
        if (SelfCollision.Passes(a.word1, b.word1)) return PxFilterFlags.Suppress;
        if ((*info->pairFlags & PxPairFlags.SolveContact) != 0)
        {
            var bits = a.word1 | b.word1;
            if (TouchesSurface(info)) *info->pairFlags |= PxPairFlags.ModifyContacts;
            if ((bits & SweptBit) != 0) *info->pairFlags |= PxPairFlags.DetectCcdContact;
            if ((bits & (ContactReportBit | CollisionReportBit | SurfaceReportBit)) != 0)
                *info->pairFlags |= TouchFlags | ((bits & SweptBit) != 0 ? PxPairFlags.NotifyTouchCcd : 0)
                    | ((bits & CollisionReportBit) != 0 ? PxPairFlags.NotifyTouchLost : 0);
        }
        return default;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnContactNative(void* userData, PxContactPairHeader* header, PxContactPair* firstPair, uint count)
    {
        if (header->flags != 0 || GCHandle.FromIntPtr((nint)userData).Target is not PhysicsWorld world) return;
        // The binding represents these two native pointers as a fixed byte field.
        var actors = (nint*)header;
        if (!world._byActor.TryGetValue(actors[0], out var a) || !world._byActor.TryGetValue(actors[1], out var b))
            return;
        var touch = a.ReportCollisions || b.ReportCollisions ? world.TouchOf(a, b, isTrigger: false) : null;
        var flipped = touch is not null && touch.A != a;
        var surfaces = world.HasSurfaces && world.SurfaceContacts is not null;
        if (touch is null && world.ContactImpulse is null && !surfaces) return;

        var points = stackalloc PxContactPairPoint[byte.MaxValue];
        Vector3 impulse = default, weightedPoint = default;
        var weight = 0f;
        var pairs = (NativeContactPair*)firstPair;
        for (var i = 0u; i < count; i++)
        {
            var pair = pairs + i;
            var removed = (pair->Flags & (PxContactPairFlags.RemovedShape0 | PxContactPairFlags.RemovedShape1)) != 0;
            var touching = !removed && (pair->Events & (TouchFlags | PxPairFlags.NotifyTouchCcd) & ~PxPairFlags.NotifyContactPoints) != 0;
            if (touch is not null)
            {
                var key = flipped ? (pair->Shape1, pair->Shape0) : (pair->Shape0, pair->Shape1);
                if (touching)
                {
                    touch.Reported = true;
                    // The swept pass may see a touch that is over by the end of the step, and then reports no loss.
                    if ((pair->Events & (PxPairFlags.NotifyTouchFound | PxPairFlags.NotifyTouchPersists)) != 0) touch.Shapes.Add(key);
                }
                if (removed || (pair->Events & PxPairFlags.NotifyTouchLost) != 0) touch.Shapes.Remove(key);
            }
            if (removed || (touch is null && !surfaces && (pair->Flags & PxContactPairFlags.InternalHasImpulses) == 0)) continue;
            var size = PxContactPair_extractContacts((PxContactPair*)pair, points, byte.MaxValue);
            if (surfaces && touching && size > 0) world.CollectSurfaces(a, b, pair->Shape0, pair->Shape1, points, size);
            var (own, theirs) = touch is null ? default : (world.ColliderOf((PxShape*)pair->Shape0)?.Name, world.ColliderOf((PxShape*)pair->Shape1)?.Name);
            for (var j = 0u; j < size; j++)
            {
                Vector3 applied = points[j].impulse;
                if (touch is not null && touching)
                {
                    var contact = new ContactPoint(points[j].position, points[j].normal, points[j].separation, applied)
                    {
                        OwnSurface = world.SurfaceOf(a, pair->Shape0, points[j].position), Surface = world.SurfaceOf(b, pair->Shape1, points[j].position),
                        OwnCollider = own, Collider = theirs,
                    };
                    touch.Contacts.Add(flipped ? contact.Flipped : contact);
                }
                var magnitude = applied.Length();
                impulse += applied;
                weightedPoint += (Vector3)points[j].position * magnitude;
                weight += magnitude;
            }
        }
        if (weight > 0 && world.ContactImpulse is not null && (a.ReportContactImpulses || b.ReportContactImpulses))
            world._pendingContactImpulses.Add(new(a, b, weightedPoint / weight, impulse));
    }

    private void DispatchContactImpulses()
    {
        try
        {
            foreach (var contact in _pendingContactImpulses)
                if (!contact.A.IsDestroyed && !contact.B.IsDestroyed) ContactImpulse?.Invoke(contact);
        }
        finally
        {
            _pendingContactImpulses.Clear();
        }
    }
}
