using System.Numerics;
using Vultured.Physics2D;

namespace Vultured.Editor;

/// <summary>What a handle of a 2D collider in the scene view changes.</summary>
internal enum Collider2DHandleKind { Move, Side, Radius, Height, Point, Insert }

/// <param name="Index">The side of a box, counterclockwise from the right with the corners between, or the point.</param>
/// <param name="Position">Where the handle is, in metres on the body.</param>
internal readonly record struct Collider2DHandle(Collider2DHandleKind Kind, int Index, Vector2 Position);

/// <summary>The handles of a 2D collider and what dragging them does. The body's space is the node's with its scale applied.</summary>
internal static class Collider2DEditing
{
    private const float Smallest = 0.01f;
    private static readonly Vector2[] Sides = [new(1, 0), new(1, 1), new(0, 1), new(-1, 1), new(-1, 0), new(-1, -1), new(0, -1), new(1, -1)];

    public static List<Collider2DHandle> Handles(Collider2DSettings collider, Vector2 scale)
    {
        var handles = new List<Collider2DHandle>();
        var frame = Frame(collider, scale);
        switch (collider.ToShape(scale))
        {
            case Shape2D.Box { Size: var size }:
                for (var side = 0; side < Sides.Length; side++) handles.Add(new(Collider2DHandleKind.Side, side, frame.Apply(Sides[side] * size / 2)));
                break;
            case Shape2D.Circle { Radius: var radius }:
                handles.Add(new(Collider2DHandleKind.Radius, 0, frame.Apply(new(radius, 0))));
                break;
            case Shape2D.Capsule { Radius: var radius, Height: var height }:
                handles.Add(new(Collider2DHandleKind.Radius, 0, frame.Apply(new(radius, 0))));
                handles.Add(new(Collider2DHandleKind.Height, 0, frame.Apply(new(0, height / 2))));
                break;
            default:
                var points = collider.Outline;
                var closed = collider.Shape == Collider2DShape.Polygon || collider.Loop;
                for (var index = 0; index < points.Length; index++) handles.Add(new(Collider2DHandleKind.Point, index, At(points[index])));
                for (var index = 0; index < (closed ? points.Length : points.Length - 1); index++)
                    handles.Add(new(Collider2DHandleKind.Insert, index + 1, At((points[index] + points[(index + 1) % points.Length]) / 2)));
                handles.Add(new(Collider2DHandleKind.Move, 0, At(points.Aggregate(Vector2.Zero, (sum, point) => sum + point) / points.Length)));
                return handles;
        }
        handles.Add(new(Collider2DHandleKind.Move, 0, frame.P));
        return handles;

        Vector2 At(Vector2 point) => (collider.Offset + Turn(collider).Apply(point)) * scale;
    }

    /// <summary>The collider after <paramref name="handle"/> went to <paramref name="target"/>. The opposite side of a box stays where it is.</summary>
    public static Collider2DSettings Drag(Collider2DSettings collider, Collider2DHandle handle, Vector2 target, Vector2 scale)
    {
        var size = Vector2.Abs(scale);
        var frame = Frame(collider, scale);
        var local = frame.Unapply(target);
        switch (handle.Kind)
        {
            case Collider2DHandleKind.Move:
                return collider with { Offset = collider.Offset + (target - handle.Position) / scale };
            case Collider2DHandleKind.Side:
                var side = Sides[handle.Index];
                var half = collider.Size * size / 2;
                var next = Vector2.Max(new(Smallest), new(side.X == 0 ? 2 * half.X : half.X + side.X * local.X, side.Y == 0 ? 2 * half.Y : half.Y + side.Y * local.Y));
                return collider with { Size = next / size, Offset = frame.Apply(side * (next / 2 - half)) / scale };
            case Collider2DHandleKind.Radius:
                var radius = MathF.Max(Smallest, collider.Shape == Collider2DShape.Circle ? local.Length() : MathF.Abs(local.X))
                    / (collider.Shape == Collider2DShape.Circle ? MathF.Max(size.X, size.Y) : size.X);
                return collider with { Radius = radius, Height = collider.Shape == Collider2DShape.Capsule ? AtLeast(collider.Height, radius) : collider.Height };
            case Collider2DHandleKind.Height:
                return collider with { Height = AtLeast(2 * MathF.Abs(local.Y) / size.Y, collider.Radius) };
            case Collider2DHandleKind.Point:
                var points = collider.Outline.ToArray();
                points[handle.Index] = Local(collider, target / scale);
                return collider with { Points = points };
            default:
                return collider with { Points = [.. collider.Outline[..handle.Index], Local(collider, target / scale), .. collider.Outline[handle.Index..]] };
        }

        // A capsule is no shorter than its round ends, on this node and on one without a scale.
        float AtLeast(float height, float radius) => MathF.Max(height, 2 * radius * MathF.Max(1, size.X / size.Y));
    }

    /// <summary>The collider without a point, or null when it needs every one it has.</summary>
    public static Collider2DSettings? Remove(Collider2DSettings collider, int point)
    {
        var outline = collider.Outline;
        var next = collider with { Points = [.. outline[..point], .. outline[(point + 1)..]] };
        return outline.Length > 1 && next.Problem is null ? next : null;
    }

    private static Rot2 Turn(Collider2DSettings collider) => Rot2.From(float.DegreesToRadians(collider.Angle));
    private static Vector2 Local(Collider2DSettings collider, Vector2 point) => Turn(collider).Unapply(point - collider.Offset);

    private static Pose2 Frame(Collider2DSettings collider, Vector2 scale)
    {
        var (offset, angle) = collider.Place(scale);
        return new(offset, Rot2.From(angle));
    }
}
