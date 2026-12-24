using System.Numerics;
using MagicPhysX;

namespace Vultured.Physics;

public sealed unsafe partial class PhysicsWorld
{
    /// <summary>On shapes that name a surface: their contacts play its effects.</summary>
    internal const uint SurfaceReportBit = 1u << 27;
    private int _surfaceVersion;

    /// <summary>The surface types that colliders and materials name. In a scene they are those of <c>App.Surfaces</c>.</summary>
    public SurfaceTypes Surfaces { get; internal init; } = new();

    /// <summary>Whether any shape ever named a surface.</summary>
    internal bool HasSurfaces { get; set; }

    /// <summary>Takes the hits and slides of every step, for whoever plays them; null collects none.</summary>
    internal List<SurfaceContact>? SurfaceContacts { get; set; }

    internal void SurfaceNamed(PhysicsMaterial material)
    {
        HasSurfaces = true;
        foreach (var body in _bodies)
        {
            if (body.BaseMaterial == material) ReportSurfaces(body);
            foreach (var collider in body.Colliders)
                if (collider.Material == material) collider.ReportSurface();
        }
    }

    /// <summary>Reports the contacts of a body whose shapes have no collider handles.</summary>
    internal void ReportSurfaces(PhysicsBody body)
    {
        HasSurfaces = true;
        foreach (var shape in ShapesOf(body)) PhysicsCollider.WriteFilterBit(shape, SurfaceReportBit, true);
        ResetFiltering(body);
    }

    /// <summary>Keeps the motion of every body before a step, for those who ask after a contact.</summary>
    internal bool KeepsMotion { get; set; }

    /// <summary>Before a step: a type that a script replaced changes the materials that name it, and bodies keep the speed they come with.</summary>

    private void PrepareSurfaces()
    {
        if (HasSurfaces && _surfaceVersion != Surfaces.Version)
        {
            _surfaceVersion = Surfaces.Version;
            foreach (var material in _materials)
                if (material.Surface is not null) material.ReadSurface();
        }
        if (!KeepsMotion && (!HasSurfaces || SurfaceContacts is null)) return;
        foreach (var body in _dynamicBodies) body.CaptureMotion();
    }

    private SurfaceType? SurfaceOf(PhysicsBody body, nint shape, Vector3 point) => !HasSurfaces ? null
        : Surfaces.Get(_colliders.TryGetValue(shape, out var collider) ? collider.SurfaceName : body.SurfaceAt?.Invoke(point) ?? body.BaseMaterial?.Surface);

    /// <summary>Keeps the contact where two shapes close in fastest, when one of them has a surface.</summary>
    private void CollectSurfaces(PhysicsBody a, PhysicsBody b, nint shapeA, nint shapeB, PxContactPairPoint* points, uint count)
    {
        var (best, fastest) = (0u, float.NegativeInfinity);
        for (var index = 0u; index < count; index++)
        {
            Vector3 at = points[index].position;
            var closing = -Vector3.Dot(a.VelocityBefore(at) - b.VelocityBefore(at), points[index].normal);
            if (closing > fastest) (best, fastest) = (index, closing);
        }
        Vector3 point = points[best].position;
        var (first, second) = (SurfaceOf(a, shapeA, point), SurfaceOf(b, shapeB, point));
        if (first is null && second is null) return;
        SurfaceContacts!.Add(SurfaceContact.Between(a, b, a.Tag as Node, b.Tag as Node, first, second, point, points[best].normal,
            a.VelocityBefore(point) + Belt(a, b, point), b.VelocityBefore(point) + Belt(b, a, point), a.IsDynamic, b.IsDynamic));
    }

    /// <summary>How fast a conveyor moves the top of a body that stands still, for the one that rests on it.</summary>
    private Vector3 Belt(PhysicsBody surface, PhysicsBody load, Vector3 point) => !surface.IsStatic && !surface.IsKinematic
        ? Vector3.Zero : ForceZones.Belt(Zones.Items, ZoneTarget.Body, point, PhysicsLayers.Bit(load.Layer));
}
