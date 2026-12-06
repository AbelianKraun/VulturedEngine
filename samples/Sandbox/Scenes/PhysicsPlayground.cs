using System.Numerics;
using Vultured;
using Vultured.Ecs;
using Vultured.Physics;

/// <summary>
/// A PhysX world whose bodies drive scene nodes through the ECS, plus sphere throwing. Shared by the physics and
/// terrain scenes; disposing it releases the world and every body.
/// </summary>
internal sealed class PhysicsPlayground : IDisposable
{
    private const int MaxThrownSpheres = 40;

    private readonly Scene _scene;
    private readonly Mesh _sphere;
    private readonly Material _thrownMaterial;
    private readonly Vultured.Ecs.World _entities = new();
    private readonly SystemRunner _systems = new();
    private readonly Queue<Entity> _thrown = new();

    public PhysicsWorld World { get; }

    /// <summary>Radius of thrown spheres.</summary>
    public float ThrowRadius { get; set; } = 0.15f;

    private PhysicsPlayground(PhysicsWorld world, Scene scene, Mesh sphere, Material thrownMaterial)
    {
        World = world;
        _scene = scene;
        _sphere = sphere;
        _thrownMaterial = thrownMaterial;
        _systems.Add(new PhysicsSyncSystem(world));
    }

    /// <summary>Null, with a warning, when the PhysX library is missing.</summary>
    public static PhysicsPlayground? TryCreate(Scene scene, Mesh sphere, Material thrownMaterial)
    {
        try
        {
            return new PhysicsPlayground(new PhysicsWorld(), scene, sphere, thrownMaterial);
        }
        catch (PhysicsUnavailableException e)
        {
            Log.Warning($"Physics disabled. {e.Message}");
            return null;
        }
    }

    /// <summary>A dynamic body with a node that follows it.</summary>
    public PhysicsBody AddBody(ColliderShape shape, Mesh mesh, Material material, Vector3 scale, Vector3 position,
        Quaternion? rotation = null, PhysicsMaterial? surface = null, float density = 500f)
    {
        var body = World.CreateDynamic(shape, position, rotation, surface, density);
        var node = _scene.Root.Add(new Node("Physics body") { Mesh = mesh, Material = material });
        node.Transform.Scale = scale;
        node.Transform.Position = body.Position;
        node.Transform.Rotation = body.Rotation;
        _entities.Add(_entities.CreateWithNode(node), new RigidBody(body));
        return body;
    }

    /// <summary>Adds a sphere of <see cref="ThrowRadius"/>; the oldest thrown one goes once there are too many.</summary>
    public PhysicsBody SpawnSphere(Vector3 start, Vector3 velocity)
    {
        if (_thrown.Count >= MaxThrownSpheres)
        {
            var oldest = _thrown.Dequeue();
            _entities.Get<RigidBody>(oldest).Body.Destroy();
            _entities.DestroyWithNode(oldest);
        }

        var body = World.CreateDynamic(new ColliderShape.Sphere(ThrowRadius), start, density: 3000f);
        body.LinearVelocity = velocity;
        var node = _scene.Root.Add(new Node("Thrown sphere") { Mesh = _sphere, Material = _thrownMaterial });
        node.Transform.Scale = new Vector3(ThrowRadius * 2);
        node.Transform.Position = start;
        var entity = _entities.CreateWithNode(node);
        _entities.Add(entity, new RigidBody(body));
        _thrown.Enqueue(entity);
        return body;
    }

    /// <summary>Throws a sphere along the camera's view from <paramref name="ahead"/> metres in front of it.</summary>
    public void Throw(Camera camera, float ahead) => SpawnSphere(camera.Position + camera.Forward * ahead, camera.Forward * 14f);

    public void Step(float deltaSeconds)
    {
        World.Advance(deltaSeconds);
        _systems.Update(_entities, deltaSeconds);
    }

    public void Dispose() => World.Dispose();
}
