using System.Numerics;
using Vultured;
using Vultured.Physics;
using Silk.NET.Input;

/// <summary>PhysX rigid bodies: a pile of boxes, spheres, capsules and a cylinder falls onto the floor. F throws a sphere.</summary>
internal sealed class PhysicsScene : DemoScene
{
    private PhysicsPlayground? _physics;
    private bool _throwRequested;

    public override string Name => "physics";
    public override string Description => "Fisica PhysX: una pila di scatole, sfere, capsule e un cilindro cade sul pavimento. F lancia una sfera.";

    protected override void OnLoad()
    {
        PlaceCamera(new Vector3(3.2f, 2.6f, 4.6f), new Vector3(0, 0.6f, 0));
        AddGround();
        _physics = PhysicsPlayground.TryCreate(Scene, Shared.Sphere, Paint(new Vector4(0.95f, 0.9f, 0.2f, 1), roughness: 0.25f));
        if (_physics is null) return;
        Own(_physics);

        var world = _physics.World;
        // The visible ground is a 20 m square at y = 0; its collider is the matching slab below it.
        world.CreateStatic(new ColliderShape.Box(new Vector3(20, 1, 20)), new Vector3(0, -0.5f, 0));

        var wood = Paint(new Vector4(0.85f, 0.55f, 0.25f, 1), 0f, 0.6f);
        var teal = Paint(new Vector4(0.1f, 0.75f, 0.8f, 1), 0f, 0.35f);
        var steel = Paint(new Vector4(0.8f, 0.82f, 0.85f, 1), 1f, 0.3f);
        var pink = Paint(new Vector4(0.95f, 0.3f, 0.55f, 1), 0f, 0.4f);
        var capsuleMesh = Own(Mesh.Create(Device, MeshData.Capsule(radius: 0.2f, height: 0.9f)));
        var cylinderMesh = Own(Mesh.Create(Device, MeshData.Cylinder(radius: 0.3f, height: 0.7f)));
        var surface = world.CreateMaterial(0.7f, 0.6f, 0.15f);

        void Add(ColliderShape shape, Mesh mesh, Vector3 scale, Material material, Vector3 position, Quaternion? rotation = null) =>
            // Rolling shapes settle within a few seconds.
            _physics.AddBody(shape, mesh, material, scale, position, rotation, surface).AngularDamping = 1.5f;

        var box = new ColliderShape.Box(new Vector3(0.6f));
        foreach (var (position, yaw) in (ReadOnlySpan<(Vector3, float)>)
                 [(new Vector3(0, 0.3f, 0), 0f), (new Vector3(0.05f, 1.0f, 0.02f), 0.4f),
                  (new Vector3(-1.1f, 0.3f, -0.3f), 0.2f), (new Vector3(-1.12f, 1.0f, -0.28f), 0.9f),
                  (new Vector3(0.9f, 0.3f, 0.6f), 0.6f)])
            Add(box, Shared.Cube, new Vector3(0.6f), wood, position, Quaternion.CreateFromYawPitchRoll(yaw, 0, 0));

        Add(new ColliderShape.Sphere(0.3f), Shared.Sphere, new Vector3(0.6f), teal, new Vector3(0.45f, 2.6f, 0.1f));
        Add(new ColliderShape.Sphere(0.3f), Shared.Sphere, new Vector3(0.6f), teal, new Vector3(-0.5f, 1.8f, 0.8f));
        Add(new ColliderShape.Capsule(0.2f, 0.9f), capsuleMesh, Vector3.One, steel, new Vector3(0.2f, 3.3f, -0.35f),
            Quaternion.CreateFromYawPitchRoll(0.5f, 0, 0.9f));
        Add(new ColliderShape.Capsule(0.2f, 0.9f), capsuleMesh, Vector3.One, steel, new Vector3(0.9f, 2.4f, -0.4f),
            Quaternion.CreateFromYawPitchRoll(0, 0, 1.4f));
        Add(ColliderShape.Cylinder(0.3f, 0.7f), cylinderMesh, Vector3.One, pink, new Vector3(0.7f, 2.0f, 0.55f),
            Quaternion.CreateFromYawPitchRoll(0, 0.3f, 0));
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.F) _throwRequested = true;
    }

    public override void Update(float deltaSeconds)
    {
        if (_physics is null) return;
        if (_throwRequested)
        {
            _throwRequested = false;
            _physics.Throw(Scene.MainCamera, 0.6f);
        }
        _physics.Step(deltaSeconds);
    }
}
