using Vultured.Ecs;

namespace Vultured.Physics;

/// <summary>Links an entity to the physics body that drives its <see cref="SceneNode"/>.</summary>
public readonly record struct RigidBody(PhysicsBody Body);

/// <summary>
/// Writes the interpolated pose of each entity's <see cref="RigidBody"/> to its scene node. Run it every
/// frame after <see cref="PhysicsWorld.Advance"/>. Only position and rotation are written, so the node keeps
/// the scale it was given. Static bodies are left where the scene put them.
/// </summary>
public sealed class PhysicsSyncSystem(PhysicsWorld physics) : ISystem
{
    public void Update(World world, float deltaSeconds)
    {
        var alpha = physics.Alpha;
        foreach (var entity in world.Query<RigidBody, SceneNode>())
        {
            var body = world.Get<RigidBody>(entity).Body;
            if (!body.IsDynamic || body.IsDestroyed) continue;
            var transform = world.Get<SceneNode>(entity).Node.Transform;
            body.GetInterpolatedPose(alpha, out var position, out var rotation);
            // Resting bodies produce the same pose every frame; skipping the write keeps their world matrix cached.
            if (transform.Position != position) transform.Position = position;
            if (transform.Rotation != rotation) transform.Rotation = rotation;
        }
    }
}
