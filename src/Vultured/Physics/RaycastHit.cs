using System.Numerics;

namespace Vultured.Physics;

/// <summary>Closest hit of a ray: the body, where, the surface normal there and how far along the ray.</summary>
public readonly record struct RaycastHit(PhysicsBody Body, Vector3 Point, Vector3 Normal, float Distance)
{
    /// <summary>The shape that was hit, with its <see cref="PhysicsCollider.Material"/>; null when the shape has no collider handle, such as a heightfield.</summary>
    public PhysicsCollider? Collider { get; init; }

    /// <summary>The name of the shape that was hit, for a body with several: see <see cref="PhysicsCollider.Name"/>.</summary>
    public string? ColliderName => Collider?.Name;

    /// <summary>What was hit is made of: the surface of the collider or its material, or of the terrain layer that covers the point. Null when it names none.</summary>
    public SurfaceType? Surface { get; init; }
}
