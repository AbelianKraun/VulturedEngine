using System.Numerics;

namespace Vultured.Physics2D;

/// <summary>One segment of a 2D wireframe.</summary>
public readonly record struct DebugLine2D(Vector2 From, Vector2 To);

/// <summary>
/// The outlines of 2D colliders and joints as plain segments in the world's plane, for <see cref="DebugDraw"/> or a tool of
/// the game's own.
/// </summary>
public static class PhysicsDebugDraw2D
{
    private const int CircleSegments = 24;

    /// <summary>Appends the outline of every collider and a line for every joint.</summary>
    public static void AddWorld(PhysicsWorld2D world, List<DebugLine2D> lines)
    {
        foreach (var body in world.Bodies) AddBody(body, lines);
        foreach (var joint in world.Joints) AddJoint(joint, lines);
    }

    public static void AddBody(PhysicsBody2D body, List<DebugLine2D> lines)
    {
        foreach (var collider in body.Colliders)
            // The line around a tile map stands for its tiles.
            if (collider.Use == ColliderUse.Contacts)
                foreach (var fixture in collider.Fixtures) lines.Add(new(body.Pose.Apply(fixture.Hull.Points[0]), body.Pose.Apply(fixture.Hull.Points[^1])));
            else if (collider.Use == ColliderUse.Both) AddShape(collider.Shape, body.Pose.Apply(collider.Offset), body.Angle + collider.Angle, lines);
    }

    /// <summary>Appends a line between the bodies through the anchors.</summary>
    public static void AddJoint(Joint2D joint, List<DebugLine2D> lines)
    {
        if (joint.BodyA is { } a) lines.Add(new(a.CenterOfMass, joint.AnchorA));
        lines.Add(new(joint.AnchorA, joint.AnchorB));
        if (joint.BodyB is { } b) lines.Add(new(joint.AnchorB, b.CenterOfMass));
    }

    /// <summary>Appends the outline of a shape at a pose. A circle also shows how it is turned.</summary>
    public static void AddShape(Shape2D shape, Vector2 position, float angle, List<DebugLine2D> lines)
    {
        var pose = new Pose2(position, Rot2.From(angle));
        switch (shape)
        {
            case Shape2D.Box { Size: var size }:
                var half = size / 2;
                Outline([-half, new(half.X, -half.Y), half, new(-half.X, half.Y)], closed: true);
                break;
            case Shape2D.Circle { Radius: var radius }:
                Arc(Vector2.Zero, radius, 0, CircleSegments);
                Line(Vector2.Zero, new(radius, 0));
                break;
            case Shape2D.Capsule { Radius: var radius, Height: var height }:
                var reach = new Vector2(0, MathF.Max(0, height / 2 - radius));
                Arc(reach, radius, 0, CircleSegments / 2);
                Arc(-reach, radius, CircleSegments / 2, CircleSegments / 2);
                Line(new(radius, -reach.Y), new(radius, reach.Y));
                Line(new(-radius, -reach.Y), new(-radius, reach.Y));
                break;
            case Shape2D.Polygon polygon:
                Outline(polygon.Points, closed: true);
                break;
            case Shape2D.Edge edge:
                Outline(edge.Points, edge.Loop);
                break;
        }

        void Line(Vector2 a, Vector2 b) => lines.Add(new(pose.Apply(a), pose.Apply(b)));

        void Outline(Vector2[] points, bool closed)
        {
            for (var index = closed ? 0 : 1; index < points.Length; index++) Line(points[index == 0 ? ^1 : index - 1], points[index]);
        }

        void Arc(Vector2 center, float radius, int first, int count)
        {
            for (var index = first; index < first + count; index++) Line(At(index), At(index + 1));

            Vector2 At(int index)
            {
                var (sin, cos) = MathF.SinCos(index * MathF.Tau / CircleSegments);
                return center + new Vector2(cos, sin) * radius;
            }
        }
    }
}
