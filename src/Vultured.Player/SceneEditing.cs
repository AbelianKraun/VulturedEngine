using System.Numerics;

namespace Vultured.Player;

internal sealed record NodeInfo(Guid Id, Guid? ParentId, string Name, bool Visible, float[] Position,
    float[] Rotation, float[] Scale, string[] Behaviours, NodeComponents? Components, uint LayerMask, string? Tag, string? Prefab);

internal static class SceneEditing
{
    public static readonly string[] Primitives = ["Empty", "Cube", "Sphere", "Plane", "Cylinder", "Cone", "Capsule"];

    public static MeshData PrimitiveMesh(string key) => PrimitiveMeshes.PrimitiveMesh(key);

    public static Scene NewScene(bool demo)
    {
        var scene = new Scene();
        scene.Camera.Position = new(4, 3, 6);
        scene.Camera.LookAt(new(0, 0.5f, 0));
        if (!demo) return scene;
        Add(scene, null, "Plane", "Ground").Transform.Scale = new(10, 1, 10);
        Add(scene, null, "Cube", "Starter Cube").Transform.Position = new(0, 0.5f, 0);
        return scene;
    }

    public static IEnumerable<Node> Traverse(Node root) => Scene.AuthoredNodes(root);

    public static Node Find(Scene scene, Guid? id) => id is null ? scene.Root
        : Traverse(scene.Root).FirstOrDefault(node => node.Id == id)
            ?? throw new ArgumentException($"No node with ID '{id}' exists in this scene.");

    public static Node Add(Scene scene, Guid? parent, string primitive, string? name)
    {
        var kind = Primitives.FirstOrDefault(type => type.Equals(primitive, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown primitive '{primitive}'.");
        var node = new Node(name is null ? kind : Name(name));
        if (kind != "Empty")
        {
            node.Components = new() { MeshRenderer = new()
            {
                Mesh = $"builtin:{kind}", Material = kind == "Plane" ? "builtin:Ground" : "builtin:Default",
            } };
        }
        return Find(scene, parent).Add(node);
    }

    public static Node Update(Scene scene, Guid id, string? name = null, bool? visible = null,
        float[]? position = null, float[]? rotation = null, float[]? scale = null)
    {
        var node = Find(scene, id);
        if (name is not null) node.Name = Name(name);
        if (visible is { } visibility) node.Visible = visibility;
        if (position is not null) node.Transform.Position = Vector(position, nameof(position));
        if (rotation is not null)
        {
            ValidateVector(rotation, 4, nameof(rotation));
            var largest = rotation.Max(value => MathF.Abs(value));
            if (largest == 0) throw new ArgumentException("Rotation must be a nonzero quaternion.");
            node.Transform.Rotation = Quaternion.Normalize(new Quaternion(
                rotation[0] / largest, rotation[1] / largest, rotation[2] / largest, rotation[3] / largest));
        }
        if (scale is not null) node.Transform.Scale = Vector(scale, nameof(scale));
        return node;
    }

    public static Node Reparent(Scene scene, Guid id, Guid? parent)
    {
        var node = Find(scene, id);
        if (node.Parent is null) throw new InvalidOperationException("The scene root cannot be moved.");
        var destination = Find(scene, parent);
        return node.Parent == destination ? node : destination.Add(node);
    }

    public static Node Remove(Scene scene, Guid id)
    {
        var node = Find(scene, id);
        var parent = node.Parent ?? throw new InvalidOperationException("The scene root cannot be deleted.");
        parent.Remove(node);
        return node;
    }

    public static Node Bind(Scene scene, Guid id, string type, bool attached)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        var node = Find(scene, id);
        if (!attached) node.Behaviours.Remove(type);
        else if (!node.Behaviours.Contains(type, StringComparer.Ordinal)) node.Behaviours.Add(type);
        return node;
    }

    public static void SetCamera(Scene scene, Vector3 position, Vector3 target)
    {
        var offset = target - position;
        if (!float.IsFinite(offset.LengthSquared()) || offset.LengthSquared() < 1e-8f)
            throw new ArgumentException("Camera position and target must be distinct finite points.");
        scene.Camera.Position = position;
        scene.Camera.LookAt(target);
    }

    public static NodeInfo Describe(Node node) => new(node.Id, node.Parent?.Id, node.Name, node.Visible,
        Components(node.Transform.Position), Components(node.Transform.Rotation), Components(node.Transform.Scale),
        [.. node.Behaviours], node.Components, node.LayerMask, node.Tag, node.Prefab?.Asset);

    public static float[] Components(Vector3 value) => [value.X, value.Y, value.Z];
    private static float[] Components(Quaternion value) => [value.X, value.Y, value.Z, value.W];

    public static Vector3 Vector(float[] values, string name)
    {
        ValidateVector(values, 3, name);
        return new(values[0], values[1], values[2]);
    }

    private static void ValidateVector(float[] values, int count, string name)
    {
        if (values.Length != count || values.Any(value => !float.IsFinite(value)))
            throw new ArgumentException($"{name} requires {count} finite numbers.");
    }

    private static string Name(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Length > 120 || name.Any(char.IsControl))
            throw new ArgumentException("Node names may have up to 120 printable characters.");
        return name.Trim();
    }
}
