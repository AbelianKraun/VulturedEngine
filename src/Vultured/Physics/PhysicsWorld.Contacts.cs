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
    private readonly List<ContactImpulseEvent> _pendingContactImpulses = [];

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
        if ((*info->pairFlags & PxPairFlags.SolveContact) != 0)
        {
            var bits = a.word1 | b.word1;
            if ((bits & SweptBit) != 0) *info->pairFlags |= PxPairFlags.DetectCcdContact;
            if ((bits & ContactReportBit) != 0)
                *info->pairFlags |= PxPairFlags.NotifyTouchFound | PxPairFlags.NotifyTouchPersists | PxPairFlags.NotifyContactPoints
                    | ((bits & SweptBit) != 0 ? PxPairFlags.NotifyTouchCcd : 0);
        }
        return default;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnContactNative(void* userData, PxContactPairHeader* header, PxContactPair* pairs, uint count)
    {
        if (header->flags != 0 || GCHandle.FromIntPtr((nint)userData).Target is not PhysicsWorld world ||
            world.ContactImpulse is null) return;
        // The binding represents these two native pointers as a fixed byte field.
        var actors = (nint*)header;
        if (!world._byActor.TryGetValue(actors[0], out var a) || !world._byActor.TryGetValue(actors[1], out var b))
            return;

        var points = stackalloc PxContactPairPoint[byte.MaxValue];
        Vector3 impulse = default, weightedPoint = default;
        var weight = 0f;
        for (var i = 0u; i < count; i++)
        {
            var pair = pairs + i;
            if ((pair->flags & (PxContactPairFlags.RemovedShape0 | PxContactPairFlags.RemovedShape1)) != 0 ||
                (pair->flags & PxContactPairFlags.InternalHasImpulses) == 0) continue;
            var size = PxContactPair_extractContacts(pair, points, byte.MaxValue);
            for (var j = 0u; j < size; j++)
            {
                Vector3 applied = points[j].impulse;
                var magnitude = applied.Length();
                impulse += applied;
                weightedPoint += (Vector3)points[j].position * magnitude;
                weight += magnitude;
            }
        }
        if (weight > 0) world._pendingContactImpulses.Add(new(a, b, weightedPoint / weight, impulse));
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
