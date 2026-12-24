using System.Numerics;

namespace Vultured.Physics2D;

public sealed partial class PhysicsWorld2D
{
    /// <summary>Takes the hits and slides of every step, for whoever plays them; null collects none.</summary>
    internal List<SurfaceContact>? SurfaceContacts { get; init; }

    /// <summary>Keeps what presses on something, when one of the two has a surface. It runs before the solver stops the bodies.</summary>
    private void CollectSurfaces(List<SurfaceContact> found, float seconds)
    {
        foreach (var contact in _active)
        {
            if (contact.Sensor || contact.Manifold.Count == 0) continue;
            var (first, second) = (contact.A.Collider.Surface, contact.B.Collider.Surface);
            if (first is null && second is null) continue;
            // A character has its footsteps.
            var (a, b) = (contact.BodyA, contact.BodyB);
            if (a.ReportsStatic || b.ReportsStatic) continue;
            // The normal goes from A to B.
            var normal = -contact.Manifold.Normal;
            var point = contact.Manifold.P0.Point;
            if (contact.Manifold.Count > 1 && Closing(contact.Manifold.P1.Point) > Closing(point)) point = contact.Manifold.P1.Point;
            // The solver stops a body just before the surfaces touch, so what meets within the step counts now.
            if (!contact.Touching && contact.Manifold.Separation > Closing(point) * seconds) continue;
            var (nodeA, nodeB) = (a.Tag as Node, b.Tag as Node);
            var depth = (nodeA ?? nodeB)?.WorldMatrix.M43 ?? 0;
            found.Add(SurfaceContact.Between(a, b, nodeA, nodeB, first, second, new(point, depth), new(normal, 0),
                new(a.VelocityAt(point), 0), new(b.VelocityAt(point), 0), a.Motion != BodyMotion.Static, b.Motion != BodyMotion.Static, is2D: true));

            float Closing(Vector2 at) => -Math2D.Dot(a.VelocityAt(at) - b.VelocityAt(at), normal);
        }
    }
}
