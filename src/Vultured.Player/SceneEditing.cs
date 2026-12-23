using System.Numerics;

namespace Vultured.Player;

internal sealed record NodeInfo(Guid Id, Guid? ParentId, string Name, bool Visible, float[] Position,
    float[] Rotation, float[] Scale, string[] Behaviours, NodeComponents? Components, uint LayerMask, string? Tag, string? Prefab,
    Dictionary<string, System.Text.Json.Nodes.JsonObject>? BehaviourFields);

internal static class SceneEditing
{
    public static readonly string[] Primitives = ["Empty", "Cube", "Sphere", "Plane", "Cylinder", "Cone", "Capsule",
        "Conifer", "Broadleaf", "Bush"];

    public static MeshData PrimitiveMesh(string key) => PrimitiveMeshes.PrimitiveMesh(key);

    public static Scene NewScene(bool demo)
    {
        var scene = new Scene();
        scene.CreateCamera("Main Camera", new(4, 3, 6), new(0, 0.5f, 0), new CameraSettings { Main = true });
        scene.CreateSun(DirectionalLightSettings.DefaultDirection, DirectionalLightSettings.Daylight);
        if (!demo) return scene;
        Add(scene, null, "Plane", "Ground").Transform.Scale = new(10, 1, 10);
        Add(scene, null, "Cube", "Starter Cube").Transform.Position = new(0, 0.5f, 0);
        return scene;
    }

    public static IEnumerable<Node> Traverse(Node root) => Scene.AuthoredNodes(root);

    public static Node Find(Scene scene, Guid? id) => id is null ? scene.Root
        : Traverse(scene.Root).FirstOrDefault(node => node.Id == id)
            ?? throw new ArgumentException($"No node with ID '{id}' exists in this scene.");

    /// <summary>The objects Add object makes besides the primitives: one per light component, one per type of 2D light, a camera, a sprite and a tilemap.</summary>
    public static readonly string[] Entities = ["Point light", "Spot light", "Area light", "Directional light",
        "2D point light", "2D spot light", "2D global light", "2D freeform light", "2D sprite light", "Camera", "Sprite", "Tilemap"];

    public static Node Add(Scene scene, Guid? parent, string primitive, string? name)
    {
        if (Entities.FirstOrDefault(type => type.Equals(primitive, StringComparison.OrdinalIgnoreCase)) is { } entity)
            return Find(scene, parent).Add(CreateEntity(scene, entity, name is null ? entity : Name(name)));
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

    // Lights start three metres up, the local ones shining down; a camera starts back from the origin looking at it and
    // becomes the main camera when the scene has none.
    private static Node CreateEntity(Scene scene, string entity, string name)
    {
        var node = new Node(name);
        var down = Transform.LookRotation(-Vector3.UnitY);
        (node.Components, node.Transform.Position, node.Transform.Rotation) = entity switch
        {
            "Point light" => (new NodeComponents { PointLight = new() { Intensity = 5 } }, new Vector3(0, 3, 0), Quaternion.Identity),
            "Spot light" => (new NodeComponents { SpotLight = new() { Intensity = 20 } }, new Vector3(0, 3, 0), down),
            "Area light" => (new NodeComponents { AreaLight = new() { Intensity = 5 } }, new Vector3(0, 3, 0), down),
            "Directional light" => (new NodeComponents { DirectionalLight = DirectionalLightSettings.Daylight }, Vector3.Zero,
                Transform.LookRotation(DirectionalLightSettings.DefaultDirection)),
            "2D point light" => Flat(Light2DType.Point),
            "2D spot light" => Flat(Light2DType.Spot),
            "2D global light" => Flat(Light2DType.Global),
            "2D freeform light" => Flat(Light2DType.Freeform),
            "2D sprite light" => Flat(Light2DType.Sprite),
            "Sprite" => (new NodeComponents { Sprite = new() }, Vector3.Zero, Quaternion.Identity),
            "Tilemap" => (new NodeComponents { Tilemap = new() }, Vector3.Zero, Quaternion.Identity),
            _ => (new NodeComponents { Camera = new() { Main = scene.MainCameraNode is null } }, new Vector3(0, 1.5f, 6),
                Transform.LookRotation(new Vector3(0, -1.5f, -6))),
        };
        return node;

        static (NodeComponents, Vector3, Quaternion) Flat(Light2DType type) =>
            (new() { Light2D = new() { Type = type } }, Vector3.Zero, Quaternion.Identity);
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
        if (!attached)
        {
            node.Behaviours.Remove(type);
            node.ClearBehaviourFields(type);
        }
        else if (!node.Behaviours.Contains(type, StringComparer.Ordinal)) node.Behaviours.Add(type);
        return node;
    }

    public static void SetCamera(Scene scene, Vector3 position, Vector3 target)
    {
        var offset = target - position;
        if (!float.IsFinite(offset.LengthSquared()) || offset.LengthSquared() < 1e-8f)
            throw new ArgumentException("Camera position and target must be distinct finite points.");
        var camera = scene.MainCameraNode ?? scene.CreateCamera("Main Camera", position, target, new CameraSettings { Main = true });
        camera.Transform.Position = position;
        camera.LookAt(target);
    }

    public static NodeInfo Describe(Node node) => new(node.Id, node.Parent?.Id, node.Name, node.Visible,
        Components(node.Transform.Position), Components(node.Transform.Rotation), Components(node.Transform.Scale),
        [.. node.Behaviours], node.Components, node.LayerMask, node.Tag, node.Prefab?.Asset, node.BehaviourFields);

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

    public static bool IsValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 120 && !name.Any(char.IsControl);

    private static string Name(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!IsValidName(name))
            throw new ArgumentException("Node names may have up to 120 printable characters.");
        return name.Trim();
    }
}
