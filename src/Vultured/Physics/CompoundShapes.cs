using System.Numerics;

namespace Vultured.Physics;

/// <summary>Which components make up the body of a node: its own shape, its Colliders, and those of the nodes below it that have no body.</summary>
internal static class CompoundShapes
{
    /// <param name="Index">In the Colliders component of <paramref name="Node"/>; -1 for the shape of the Body component.</param>
    /// <param name="ToBody">From the space of <paramref name="Node"/> to that of the body's node.</param>
    internal readonly record struct Part(Node Node, int Index, ColliderSettings Settings, Matrix4x4 ToBody)
    {
        public string? Name => string.IsNullOrEmpty(Settings.Name) ? Node.Name : Settings.Name;
    }

    /// <summary>The node whose body a Colliders component of <paramref name="node"/> joins, or null.</summary>
    public static Node? BodyOf(Node node)
    {
        for (var at = node; at is not null; at = at.Parent)
            if (at.Components?.Body is not null) return at;
        return null;
    }

    /// <summary>Whether shapes other than the body's own make it up.</summary>
    public static bool HasMore(Node body)
    {
        // Asked of every body after any change to a node, so it allocates nothing.
        if (body.Components?.Colliders is not null) return true;
        var children = body.Children;
        for (var index = 0; index < children.Count; index++)
            if (children[index] is { Transient: false, Components: null or { Body: null } } child && HasMore(child)) return true;
        return false;
    }

    /// <summary>The nodes whose Colliders join the body of <paramref name="body"/>, itself first, parents before children.</summary>
    public static IEnumerable<(Node Node, CollidersSettings Settings)> Holders(Node body)
    {
        if (body.Components?.Colliders is { } own) yield return (body, own);
        foreach (var child in body.Children)
            if (!child.Transient && child.Components?.Body is null)
                foreach (var holder in Holders(child))
                    yield return holder;
    }

    /// <summary>Every shape of a body, the one of its Body component first.</summary>
    public static IEnumerable<Part> Of(Node body)
    {
        if (body.Components?.Body is not { } settings) yield break;
        if (settings.Shape != BodyShape.None) yield return new(body, -1, ColliderSettings.Of(settings), Matrix4x4.Identity);
        foreach (var (node, colliders) in Holders(body))
        {
            var toBody = ToBody(node, body);
            for (var index = 0; index < colliders.Shapes.Length; index++) yield return new(node, index, colliders.Shapes[index], toBody);
        }
    }

    /// <summary>How the components of a node split its mesh into hulls, for each shape that does.</summary>
    public static IEnumerable<ConvexDecompositionSettings?> Decompositions(Node node)
    {
        if (node.Components?.Body is { Shape: BodyShape.ConvexPieces } body) yield return body.Decomposition;
        foreach (var shape in node.Components?.Colliders?.Shapes ?? [])
            if (shape.Shape == BodyShape.ConvexPieces) yield return shape.Decomposition;
    }

    // Through the local transforms: the world matrices of a moving body would shift its shapes by their rounding.
    public static Matrix4x4 ToBody(Node node, Node body)
    {
        var matrix = Matrix4x4.Identity;
        for (var at = node; at != body; at = at.Parent!) matrix *= at.Transform.Matrix;
        return matrix;
    }

    /// <summary>
    /// What is wrong with the transform of a shape's node, or null and where the shape goes in a body whose node has
    /// <paramref name="bodyScale"/>: the scale of its sizes and offset, and the pose of its node.
    /// </summary>
    public static string? TryPose(Node node, in Matrix4x4 toBody, Vector3 bodyScale, out (Vector3 Scale, Quaternion Rotation, Vector3 Position) pose)
    {
        pose = (bodyScale, Quaternion.Identity, Vector3.Zero);
        if (toBody.IsIdentity) return null;
        var decomposed = Matrix4x4.Decompose(toBody * Matrix4x4.CreateScale(bodyScale), out var scale, out var rotation, out var position);
        pose = (scale, rotation, position);
        if (!decomposed) return $"Collider '{node.Name}' is skewed: turn it only below nodes with an even scale.";
        var extent = Vector3.Abs(scale);
        return extent.X < 0.0001f || extent.Y < 0.0001f || extent.Z < 0.0001f ? $"Collider '{node.Name}' needs nonzero scale." : null;
    }
}
