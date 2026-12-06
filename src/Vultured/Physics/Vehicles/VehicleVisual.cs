using System.Numerics;

namespace Vultured.Physics;

/// <summary>
/// The procedural look of a <see cref="Vehicle"/>: body, glass cabin, tyres and hubs added as transient children of a
/// chassis node. The caller moves the chassis node with the body's interpolated pose; <see cref="Update"/> moves the
/// wheels with the suspension, steering and spin. Owns its meshes and materials.
/// </summary>
public sealed class VehicleVisual : IDisposable
{
    private readonly List<IDisposable> _owned = [];
    private readonly Node[] _wheels;
    private readonly Material _paint;
    private readonly Node _chassis;
    private readonly List<Node> _children = [];

    public VehicleVisual(GraphicsDevice device, Renderer renderer, Vehicle vehicle, Node chassis, Vector4 color)
    {
        _chassis = chassis;
        var white = Own(Texture.SolidColor(device, Vector4.One, srgb: true));
        _paint = Own(renderer.CreateMaterial(white, color));
        _paint.Metallic = 0.35f;
        _paint.Roughness = 0.32f;
        var glass = Own(renderer.CreateMaterial(white, new Vector4(0.05f, 0.07f, 0.09f, 1)));
        glass.Metallic = 0.6f;
        glass.Roughness = 0.12f;
        var rubber = Own(renderer.CreateMaterial(white, new Vector4(0.035f, 0.035f, 0.04f, 1)));
        rubber.Roughness = 0.9f;
        var rim = Own(renderer.CreateMaterial(white, new Vector4(0.72f, 0.74f, 0.78f, 1)));
        rim.Metallic = 1;
        rim.Roughness = 0.3f;

        var size = vehicle.Description.Chassis.Size;
        Child(chassis, "Body", Own(Mesh.Create(device, VehicleMeshes.Body(size.X - 0.1f, size.Z))), _paint);
        Child(chassis, "Cabin", Own(Mesh.Create(device, VehicleMeshes.Cabin(size.X - 0.3f, size.Z))), glass);
        _wheels = new Node[vehicle.Description.Wheels.Count];
        for (var i = 0; i < _wheels.Length; i++)
        {
            var wheel = vehicle.Description.Wheels[i];
            _wheels[i] = Child(chassis, $"Wheel {i}", Own(Mesh.Create(device, VehicleMeshes.Tyre(wheel.Radius, wheel.Width))), rubber);
            var hub = _wheels[i].Add(new Node("Hub") { Mesh = Own(Mesh.Create(device, VehicleMeshes.Hub(wheel.Radius, wheel.Width))), Material = rim });
            hub.Transient = true;
        }
        Vehicle = vehicle;
        Update();
    }

    public Vehicle Vehicle { get; }

    /// <summary>Paint of the body; change <see cref="Material.BaseColor"/> to repaint the car.</summary>
    public Material Paint => _paint;

    public void Update()
    {
        var alpha = Vehicle.World.Alpha;
        for (var i = 0; i < _wheels.Length; i++)
        {
            Vehicle.GetWheelLocalPose(i, alpha, out var position, out var rotation);
            _wheels[i].Transform.Position = position;
            _wheels[i].Transform.Rotation = rotation;
        }
    }

    /// <summary>Removes the child nodes and frees the meshes and materials; the renderer must be done with them.</summary>
    public void Dispose()
    {
        foreach (var child in _children) _chassis.Remove(child);
        for (var i = _owned.Count - 1; i >= 0; i--) _owned[i].Dispose();
        _owned.Clear();
    }

    private Node Child(Node parent, string name, Mesh mesh, Material material)
    {
        var node = parent.Add(new Node(name) { Mesh = mesh, Material = material });
        node.Transient = true;
        _children.Add(node);
        return node;
    }

    private T Own<T>(T resource) where T : IDisposable
    {
        _owned.Add(resource);
        return resource;
    }
}
