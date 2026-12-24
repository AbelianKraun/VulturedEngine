using System.Numerics;

namespace Vultured;

/// <summary>
/// Two bodies of a physics step that press or slide on each other, at least one with a surface. The one that came faster is
/// the mover. <see cref="Normal"/> points out of the struck body, <see cref="Speed"/> is how fast the two closed along it and
/// <see cref="Slide"/> the velocity of the mover over the struck one.
/// </summary>
internal readonly record struct SurfaceContact(object Mover, object Struck, Node? MoverNode, Node? StruckNode,
    SurfaceType? MoverSurface, SurfaceType? StruckSurface, Vector3 Point, Vector3 Normal, float Speed, Vector3 Slide, bool StruckMoves, bool Is2D)
{
    /// <param name="velocityA">Velocity of A at the point before the step.</param>
    /// <param name="normal">Out of B, towards A.</param>
    public static SurfaceContact Between(object a, object b, Node? nodeA, Node? nodeB, SurfaceType? surfaceA, SurfaceType? surfaceB,
        Vector3 point, Vector3 normal, Vector3 velocityA, Vector3 velocityB, bool movesA, bool movesB, bool is2D = false)
    {
        var relative = velocityA - velocityB;
        var along = Vector3.Dot(relative, normal);
        var slide = relative - normal * along;
        var first = movesA == movesB ? velocityA.LengthSquared() >= velocityB.LengthSquared() : movesA;
        return first ? new(a, b, nodeA, nodeB, surfaceA, surfaceB, point, normal, -along, slide, movesB, is2D)
            : new(b, a, nodeB, nodeA, surfaceB, surfaceA, point, -normal, -along, -slide, movesA, is2D);
    }

    public bool IsBetween(object a, object b) => Mover == a && Struck == b || Mover == b && Struck == a;
}
