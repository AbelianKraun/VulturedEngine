using System.Numerics;
using Vultured.Physics;

namespace Vultured;

/// <summary>
/// Splashes the water a dynamic body's centre falls into, harder the faster it falls. Remembers each body's depth below
/// the surface between updates and forgets the bodies that are destroyed or no longer dynamic.
/// </summary>
internal sealed class BodySplashes
{
    internal delegate WaterBody? WaterLookup(Vector3 position, out float height);

    private readonly Dictionary<PhysicsBody, float> _depths = [];

    internal int Tracked => _depths.Count;

    internal void Clear() => _depths.Clear();

    internal void Forget(PhysicsBody body) => _depths.Remove(body);

    internal void Update(IEnumerable<(Node Node, PhysicsBody Body, BodyMotion Motion)> bodies, WaterLookup waterAt)
    {
        foreach (var (node, body, motion) in bodies)
        {
            if (motion != BodyMotion.Dynamic || body.IsDestroyed)
            {
                _depths.Remove(body);
                continue;
            }
            var position = body.Position;
            var water = waterAt(position, out var height);
            var depth = height - position.Y;
            var before = _depths.GetValueOrDefault(body, float.NaN);
            _depths[body] = depth;
            var falling = -body.LinearVelocity.Y;
            if (water is not null && before < 0 && depth >= 0 && falling > 0.5f)
                water.Splash(position, SplashRadius(node.Components?.Body, body, node.WorldMatrix), Math.Clamp(falling, 0.5f, 12));
        }
    }

    private static float SplashRadius(BodySettings? settings, PhysicsBody body, Matrix4x4 world)
    {
        if (body.Colliders.Count > 1 || settings?.Shape is BodyShape.None or BodyShape.ConvexPieces) return Math.Clamp(1.6f * MathF.Max(body.Bulk.Half.X, body.Bulk.Half.Z), 0.1f, 4);
        var scale = MathF.Max(new Vector3(world.M11, world.M12, world.M13).Length(), new Vector3(world.M31, world.M32, world.M33).Length());
        var size = settings is null ? 0.5f : settings.Shape is BodyShape.Box
            ? 0.5f * MathF.Max(settings.BoxSize.X, settings.BoxSize.Z) : settings.Radius;
        return Math.Clamp(1.6f * size * scale, 0.1f, 4);
    }
}
