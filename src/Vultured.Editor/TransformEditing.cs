using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

/// <summary>The part of a local transform an inspector field edits.</summary>
internal enum TransformPart { Position, Rotation, Scale }

/// <summary>Edits, compares, copies and pastes the local transforms of one or more nodes. Rotations are Euler angles in degrees.</summary>
internal static class TransformEditing
{
    // Euler angles worked out from equal-looking rotations differ in the last digits.
    private const float DegreeTolerance = 0.0005f;

    public static Vector3 Read(Node node, TransformPart part) => part switch
    {
        TransformPart.Position => node.Transform.Position,
        TransformPart.Rotation => EditorWidgets.EulerDegrees(node.Transform.Rotation),
        _ => node.Transform.Scale,
    };

    /// <summary>One bit for each of X, Y and Z that differs between the nodes.</summary>
    public static int Mixed(IReadOnlyList<Node> nodes, TransformPart part)
    {
        var tolerance = part == TransformPart.Rotation ? DegreeTolerance : 0;
        var first = Read(nodes[0], part);
        var mixed = 0;
        foreach (var node in nodes.Skip(1))
        {
            var other = Read(node, part);
            for (var axis = 0; axis < 3; axis++)
                if (MathF.Abs(other[axis] - first[axis]) > tolerance) mixed |= 1 << axis;
            if (mixed == 0b111) break;
        }
        return mixed;
    }

    /// <summary>
    /// Applies what the user did to the first node's field. A drag moves, turns or scales every node by the same amount; a
    /// typed number becomes the value of that axis on every node.
    /// </summary>
    /// <param name="before">What the field showed, which for a rotation can be other angles than <see cref="Read"/> gives.</param>
    public static void Change(IReadOnlyList<Node> nodes, TransformPart part, Vector3 value, bool typed, Vector3? before = null)
    {
        if (!float.IsFinite(value.LengthSquared())) throw new ArgumentException($"{part} needs finite numbers.");
        var shown = before ?? Read(nodes[0], part);
        var turn = part == TransformPart.Rotation
            ? Quaternion.Conjugate(nodes[0].Transform.Rotation) * EditorWidgets.FromEulerDegrees(value) : Quaternion.Identity;
        foreach (var node in nodes)
        {
            var own = part == TransformPart.Rotation && EditorWidgets.MakesRotation(shown, node.Transform.Rotation) ? shown : Read(node, part);
            var next = MixedValues.Shift(own, shown, value, typed || nodes.Count == 1);
            switch (part)
            {
                case TransformPart.Position: node.Transform.Position = next; break;
                case TransformPart.Scale: node.Transform.Scale = next; break;
                default:
                    node.Transform.Rotation = Quaternion.Normalize(typed || nodes.Count == 1
                        ? EditorWidgets.FromEulerDegrees(next) : node.Transform.Rotation * turn);
                    break;
            }
        }
    }

    public static JsonObject Copy(Node node) => new()
    {
        ["position"] = JsonSerializer.SerializeToNode(node.Transform.Position, Workspace.Json),
        ["rotation"] = JsonSerializer.SerializeToNode(node.Transform.Rotation, Workspace.Json),
        ["scale"] = JsonSerializer.SerializeToNode(node.Transform.Scale, Workspace.Json),
    };

    public static void Paste(IReadOnlyList<Node> nodes, JsonObject transform)
    {
        var position = transform["position"].Deserialize<Vector3>(Workspace.Json);
        var rotation = transform["rotation"].Deserialize<Quaternion>(Workspace.Json);
        var scale = transform["scale"].Deserialize<Vector3>(Workspace.Json);
        if (!float.IsFinite(position.LengthSquared()) || !float.IsFinite(scale.LengthSquared()) || !(rotation.LengthSquared() is > 1e-8f and < float.PositiveInfinity))
            throw new ArgumentException("The clipboard holds no usable transform.");
        foreach (var node in nodes)
            (node.Transform.Position, node.Transform.Rotation, node.Transform.Scale) = (position, Quaternion.Normalize(rotation), scale);
    }
}
