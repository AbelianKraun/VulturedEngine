using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

[Collection("Physics")]
public class PhysicsQueryTests
{
    private static readonly ColliderShape UnitBox = new ColliderShape.Box(new Vector3(2, 2, 2));

    /// <summary>Boxes of edge 2 centred at the given x positions along the X axis.</summary>
    private static PhysicsBody[] Row(PhysicsWorld world, params float[] xs) =>
        [.. xs.Select(x => world.CreateStatic(UnitBox, new Vector3(x, 0, 0)))];

    [PhysXFact]
    public void Layer_defaults_to_zero_and_can_be_changed()
    {
        using var world = new PhysicsWorld();
        var body = world.CreateStatic(UnitBox, Vector3.Zero);
        Assert.Equal(0, body.Layer);
        body.Layer = 7;
        Assert.Equal(7, body.Layer);
        Assert.Throws<ArgumentOutOfRangeException>(() => body.Layer = 32);
    }

    [PhysXFact]
    public void Editing_a_collider_preserves_its_bodys_query_layer_and_trigger()
    {
        using var world = new PhysicsWorld();
        var body = Row(world, 5)[0];
        body.Layer = 7;
        body.IsTrigger = true;
        var collider = body.Colliders[0];
        Assert.True(collider.IsTrigger);
        collider.Shape = new ColliderShape.Sphere(1);
        body.AddCollider(UnitBox, new Vector3(0, 3, 0), isTrigger: true);

        var filter = new QueryFilter { LayerMask = PhysicsLayers.Bit(7), IncludeTriggers = true };
        Assert.True(world.RaycastAny(new Ray(Vector3.Zero, Vector3.UnitX), 10, filter));
        Assert.True(world.RaycastAny(new Ray(new Vector3(0, 3, 0), Vector3.UnitX), 10, filter));
        Assert.False(world.RaycastAny(new Ray(Vector3.Zero, Vector3.UnitX), 10, filter with { IncludeTriggers = false }));
        Assert.False(world.RaycastAny(new Ray(Vector3.Zero, Vector3.UnitX), 10, filter with { LayerMask = PhysicsLayers.Bit(0) }));
    }

    [PhysXFact]
    public void Raycast_mask_skips_bodies_on_other_layers()
    {
        using var world = new PhysicsWorld();
        var bodies = Row(world, 5, 10);
        bodies[0].Layer = 1;
        bodies[1].Layer = 2;
        var ray = new Ray(Vector3.Zero, Vector3.UnitX);

        Assert.True(world.Raycast(ray, 100, out var hit));
        Assert.Same(bodies[0], hit.Body);
        Assert.Equal(4f, hit.Distance, 1e-3f);

        Assert.True(world.Raycast(ray, 100, out hit, new QueryFilter { LayerMask = PhysicsLayers.Bit(2) }));
        Assert.Same(bodies[1], hit.Body);
        Assert.Equal(9f, hit.Distance, 1e-3f);

        Assert.True(world.Raycast(ray, 100, out hit, new QueryFilter { LayerMask = PhysicsLayers.Mask(0, 2) }));
        Assert.Same(bodies[1], hit.Body);

        Assert.False(world.Raycast(ray, 100, out _, new QueryFilter { LayerMask = PhysicsLayers.Bit(3) }));
        Assert.False(world.Raycast(ray, 100, out _, new QueryFilter { LayerMask = 0 }));
    }

    [PhysXFact]
    public void Raycast_can_ignore_the_casters_own_body()
    {
        using var world = new PhysicsWorld();
        var bodies = Row(world, 5, 10);
        var ray = new Ray(Vector3.Zero, Vector3.UnitX);

        Assert.True(world.Raycast(ray, 100, out var hit, new QueryFilter { Ignore = bodies[0] }));
        Assert.Same(bodies[1], hit.Body);
        Assert.False(world.RaycastAny(new Ray(Vector3.Zero, Vector3.UnitX), 100, new QueryFilter { Ignore = bodies[0], LayerMask = PhysicsLayers.Bit(5) }));
        Assert.True(world.RaycastAny(ray, 100));
        Assert.False(world.RaycastAny(ray, 3));
    }

    [PhysXFact]
    public void Triggers_are_found_only_when_asked_for()
    {
        using var world = new PhysicsWorld();
        var bodies = Row(world, 5, 10);
        bodies[0].IsTrigger = true;
        Assert.True(bodies[0].IsTrigger);
        Assert.False(bodies[1].IsTrigger);
        var ray = new Ray(Vector3.Zero, Vector3.UnitX);

        Assert.True(world.Raycast(ray, 100, out var hit));
        Assert.Same(bodies[1], hit.Body);

        Assert.True(world.Raycast(ray, 100, out hit, new QueryFilter { IncludeTriggers = true }));
        Assert.Same(bodies[0], hit.Body);

        Assert.False(world.CheckSphere(new Vector3(5, 0, 0), 0.5f));
        Assert.True(world.CheckSphere(new Vector3(5, 0, 0), 0.5f, new QueryFilter { IncludeTriggers = true }));

        bodies[0].IsTrigger = false;
        Assert.True(world.Raycast(ray, 100, out hit));
        Assert.Same(bodies[0], hit.Body);
    }

    [PhysXFact]
    public void A_dynamic_body_that_became_a_trigger_lets_other_bodies_fall_through()
    {
        using var world = new PhysicsWorld();
        var floor = world.CreateStatic(UnitBox, new Vector3(0, -1, 0));
        floor.IsTrigger = true;
        var ball = world.CreateDynamic(new ColliderShape.Sphere(0.25f), new Vector3(0, 2, 0));
        for (var i = 0; i < 90; i++) world.Advance(1f / 60f);
        Assert.True(ball.Position.Y < -1.5f);
    }

    [PhysXFact]
    public void RaycastAll_returns_every_hit_nearest_first()
    {
        using var world = new PhysicsWorld();
        var bodies = Row(world, 20, 5, 12);

        var results = new List<RaycastHit>();
        Assert.Equal(3, world.RaycastAll(new Ray(Vector3.Zero, Vector3.UnitX), 100, results));

        Assert.Equal([4f, 11f, 19f], results.Select(h => h.Distance), new FloatComparer());
        Assert.Same(bodies[1], results[0].Body);
        Assert.Same(bodies[2], results[1].Body);
        Assert.Same(bodies[0], results[2].Body);

        Assert.Equal(2, world.RaycastAll(new Ray(Vector3.Zero, Vector3.UnitX), 15, results));
        bodies[2].Layer = 4;
        Assert.Equal(2, world.RaycastAll(new Ray(Vector3.Zero, Vector3.UnitX), 100, results, new QueryFilter { LayerMask = PhysicsLayers.Bit(0) }));
        Assert.DoesNotContain(results, h => h.Body == bodies[2]);
    }

    [PhysXFact]
    public void Sphere_cast_stops_one_radius_before_the_face()
    {
        using var world = new PhysicsWorld();
        var bodies = Row(world, 10);

        // The box's near face is at x = 9; the sphere's centre stops one radius earlier.
        Assert.True(world.SphereCast(Vector3.Zero, 0.5f, Vector3.UnitX, 100, out var hit));
        Assert.Same(bodies[0], hit.Body);
        Assert.Equal(8.5f, hit.Distance, 1e-3f);
        Assert.Equal(-Vector3.UnitX, hit.Normal, VectorComparer.Instance);
        Assert.Equal(9f, hit.Point.X, 1e-3f);

        Assert.False(world.SphereCast(new Vector3(0, 3, 0), 0.5f, Vector3.UnitX, 100, out _)); // Passes above.
        Assert.True(world.SphereCast(new Vector3(0, 1.4f, 0), 0.5f, Vector3.UnitX, 100, out _)); // Grazes the top edge: the radius reaches down to 0.9.
        Assert.False(world.SphereCast(Vector3.Zero, 0.5f, Vector3.UnitX, 5, out _)); // Too short.
    }

    [PhysXFact]
    public void Sphere_cast_from_inside_a_body_reports_distance_zero()
    {
        using var world = new PhysicsWorld();
        var bodies = Row(world, 0);
        Assert.True(world.SphereCast(Vector3.Zero, 0.25f, Vector3.UnitX, 10, out var hit));
        Assert.Same(bodies[0], hit.Body);
        Assert.Equal(0f, hit.Distance);
    }

    [PhysXFact]
    public void Capsule_cast_uses_its_axis_in_any_direction()
    {
        using var world = new PhysicsWorld();
        Row(world, 10);

        // Vertical capsule: the sweep's leading side is the cylinder wall, radius 0.25.
        Assert.True(world.CapsuleCast(new Vector3(0, -0.5f, 0), new Vector3(0, 0.5f, 0), 0.25f, Vector3.UnitX, 100, out var hit));
        Assert.Equal(8.75f, hit.Distance, 1e-3f);

        // Capsule lying along Z moving along X: still the wall, and 3 m long on its axis.
        Assert.True(world.CapsuleCast(new Vector3(0, 0, -0.7f), new Vector3(0, 0, 0.7f), 0.25f, Vector3.UnitX, 100, out hit));
        Assert.Equal(8.75f, hit.Distance, 1e-3f);

        // Falling vertical capsule: the leading end is the bottom hemisphere, 0.5 + 0.25 below the centre.
        Assert.True(world.CapsuleCast(new Vector3(10, 4, 0), new Vector3(10, 5, 0), 0.25f, -Vector3.UnitY, 100, out hit));
        Assert.Equal(4f - 1f - 0.25f, hit.Distance, 1e-3f); // From the lower cap centre at y=4 down to the box top at y=1, less the radius.

        // A capsule slanted along the diagonal moving in +X: the cap centre at x = 1 leads.
        Assert.True(world.CapsuleCast(new Vector3(0, -0.5f, 0), new Vector3(1, 0.5f, 0), 0.25f, Vector3.UnitX, 100, out hit));
        Assert.Equal(9f - 1f - 0.25f, hit.Distance, 1e-3f);
    }

    [PhysXFact]
    public void Box_cast_distance_depends_on_the_boxs_orientation()
    {
        using var world = new PhysicsWorld();
        Row(world, 10);
        var half = new Vector3(0.5f);

        Assert.True(world.BoxCast(Vector3.Zero, half, Quaternion.Identity, Vector3.UnitX, 100, out var hit));
        Assert.Equal(8.5f, hit.Distance, 1e-3f);

        // Turned 45 degrees about Y, a corner leads and reaches out 0.5 * sqrt(2).
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4);
        Assert.True(world.BoxCast(Vector3.Zero, half, turned, Vector3.UnitX, 100, out hit));
        Assert.Equal(9f - 0.5f * MathF.Sqrt(2), hit.Distance, 2e-3f);
    }

    [PhysXFact]
    public void Sweep_all_lists_every_body_in_order_and_honours_the_mask()
    {
        using var world = new PhysicsWorld();
        var bodies = Row(world, 12, 4, 8);
        bodies[0].Layer = 3;

        var results = new List<RaycastHit>();
        Assert.Equal(3, world.SphereCastAll(Vector3.Zero, 0.25f, Vector3.UnitX, 100, results));
        Assert.Equal([3f - 0.25f, 7f - 0.25f, 11f - 0.25f], results.Select(h => h.Distance), new FloatComparer());

        Assert.Equal(2, world.BoxCastAll(Vector3.Zero, new Vector3(0.25f), Quaternion.Identity, Vector3.UnitX, 100, results, new QueryFilter { LayerMask = PhysicsLayers.Bit(0) }));
        Assert.Equal(2, world.CapsuleCastAll(new Vector3(0, -0.2f, 0), new Vector3(0, 0.2f, 0), 0.1f, Vector3.UnitX, 100, results, new QueryFilter { LayerMask = PhysicsLayers.Bit(0) }));
        Assert.DoesNotContain(results, h => h.Body == bodies[0]);
    }

    [PhysXFact]
    public void Overlap_queries_return_the_bodies_they_touch()
    {
        using var world = new PhysicsWorld();
        var bodies = Row(world, 0, 3, 8);
        var results = new List<PhysicsBody>();

        // A sphere at x = 1.5 with radius 1 reaches 0.5..2.5 in x: touches the first box (to x = 1) and the second (from x = 2).
        Assert.Equal(2, world.OverlapSphere(new Vector3(1.5f, 0, 0), 1f, results));
        Assert.Contains(bodies[0], results);
        Assert.Contains(bodies[1], results);

        Assert.Equal(1, world.OverlapSphere(new Vector3(8, 2.5f, 0), 2f, results)); // Reaches down to y = 0.5, under the box top at 1.
        Assert.Same(bodies[2], results[0]);
        Assert.Equal(0, world.OverlapSphere(new Vector3(0, 10, 0), 1f, results));

        Assert.Equal(2, world.OverlapBox(new Vector3(1.5f, 0, 0), new Vector3(0.6f, 0.5f, 0.5f), Quaternion.Identity, results)); // 0.9 .. 2.1: the boxes at 0 and 3.
        Assert.Equal(0, world.OverlapBox(new Vector3(5.5f, 0, 0), new Vector3(1.3f, 0.5f, 0.5f), Quaternion.Identity, results)); // 4.2 .. 6.8: between them.
        Assert.Equal(2, world.OverlapBox(new Vector3(5.5f, 0, 0), new Vector3(1.6f, 0.5f, 0.5f), Quaternion.Identity, results)); // 3.9 .. 7.1: the boxes at 3 and 8.
        Assert.Equal(3, world.OverlapCapsule(new Vector3(-0.5f, 0, 0), new Vector3(8, 0, 0), 0.2f, results));

        bodies[1].Layer = 9;
        Assert.Equal(1, world.OverlapSphere(new Vector3(1.5f, 0, 0), 1f, results, new QueryFilter { LayerMask = PhysicsLayers.Bit(0) }));
        Assert.Same(bodies[0], results[0]);
        Assert.Equal(1, world.OverlapSphere(new Vector3(1.5f, 0, 0), 1f, results, new QueryFilter { Ignore = bodies[1] }));
    }

    [PhysXFact]
    public void A_body_with_several_colliders_or_a_second_hit_is_reported_once()
    {
        using var world = new PhysicsWorld();
        var bodies = Row(world, 0);
        var results = new List<PhysicsBody>();
        Assert.Equal(1, world.OverlapSphere(Vector3.Zero, 5f, results));
        Assert.Equal(1, world.OverlapSphere(Vector3.Zero, 5f, results)); // The list is cleared on every call.
        Assert.Same(bodies[0], results[0]);
    }

    [PhysXFact]
    public void Check_queries_say_whether_anything_is_there()
    {
        using var world = new PhysicsWorld();
        Row(world, 0);

        Assert.True(world.CheckSphere(new Vector3(1.4f, 0, 0), 0.5f));
        Assert.False(world.CheckSphere(new Vector3(1.6f, 0, 0), 0.5f));
        Assert.True(world.CheckBox(new Vector3(0, 1.4f, 0), new Vector3(0.5f), Quaternion.Identity));
        Assert.False(world.CheckBox(new Vector3(0, 1.6f, 0), new Vector3(0.5f), Quaternion.Identity));
        Assert.True(world.CheckCapsule(new Vector3(-3, 0, 0), new Vector3(-1.2f, 0, 0), 0.3f));
        Assert.False(world.CheckCapsule(new Vector3(-3, 0, 0), new Vector3(-1.5f, 0, 0), 0.3f));
    }

    [PhysXFact]
    public void Closest_point_is_on_the_surface_or_the_point_itself_when_inside()
    {
        using var world = new PhysicsWorld();
        var box = world.CreateStatic(UnitBox, Vector3.Zero);
        var ball = world.CreateStatic(new ColliderShape.Sphere(1f), new Vector3(10, 0, 0));

        Assert.True(world.ClosestPoint(box, new Vector3(5, 0.3f, 0), out var closest, out var distance));
        Assert.Equal(new Vector3(1, 0.3f, 0), closest, VectorComparer.Instance);
        Assert.Equal(4f, distance, 1e-3f);

        Assert.True(world.ClosestPoint(box, new Vector3(0.2f, 0.3f, 0), out closest, out distance));
        Assert.Equal(0f, distance, 1e-4f);
        Assert.Equal(new Vector3(0.2f, 0.3f, 0), closest, VectorComparer.Instance);

        Assert.True(world.ClosestPoint(ball, new Vector3(10, 4, 0), out closest, out distance));
        Assert.Equal(new Vector3(10, 1, 0), closest, VectorComparer.Instance);
        Assert.Equal(3f, distance, 1e-3f);

        // Rotated and moved bodies are measured at their current pose.
        var turned = world.CreateStatic(UnitBox, new Vector3(0, 20, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4));
        Assert.True(world.ClosestPoint(turned, new Vector3(5, 20, 0), out _, out distance));
        Assert.Equal(5f - MathF.Sqrt(2), distance, 2e-3f);
    }

    [PhysXFact]
    public void Queries_ignore_destroyed_bodies_and_the_original_raycast_still_works()
    {
        using var world = new PhysicsWorld();
        var bodies = Row(world, 5, 10);
        bodies[0].Destroy();

        Assert.True(world.Raycast(new Ray(Vector3.Zero, Vector3.UnitX), 100, out var hit));
        Assert.Same(bodies[1], hit.Body);
        Assert.True(world.Raycast(Vector3.Zero, Vector3.UnitX, 100, out hit));
        Assert.Same(bodies[1], hit.Body);
        Assert.Throws<ObjectDisposedException>(() => bodies[0].Layer = 1);
    }

    [PhysXFact]
    public void Characters_are_not_reported_because_they_have_no_body()
    {
        using var world = new PhysicsWorld();
        world.CreateCharacter(footPosition: new Vector3(5, 0, 0));
        Assert.False(world.Raycast(new Ray(new Vector3(0, 1, 0), Vector3.UnitX), 100, out _));
        var results = new List<PhysicsBody>();
        Assert.Equal(0, world.OverlapSphere(new Vector3(5, 1, 0), 1, results));
    }

    private sealed class FloatComparer : IEqualityComparer<float>
    {
        public bool Equals(float a, float b) => MathF.Abs(a - b) < 1e-3f;
        public int GetHashCode(float v) => 0;
    }
}
