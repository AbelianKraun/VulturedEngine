using System.Numerics;
using Vultured;
using Vultured.Ecs;

/// <summary>The entity-component-system: two systems drive scene nodes, one orbiting spheres and one spinning a ring of cubes.</summary>
internal sealed class EcsScene : DemoScene
{
    private record struct Orbit(float Radius, float Speed, float Phase, float Height);
    private record struct Spin(float Speed);

    private sealed class OrbitSystem : ISystem
    {
        private float _time;

        public void Update(Vultured.Ecs.World world, float deltaSeconds)
        {
            _time += deltaSeconds;
            foreach (var e in world.Query<Orbit, SceneNode>())
            {
                var o = world.Get<Orbit>(e);
                var a = o.Phase + _time * o.Speed;
                world.Get<SceneNode>(e).Node.Transform.Position = new Vector3(MathF.Cos(a) * o.Radius, o.Height, MathF.Sin(a) * o.Radius);
            }
        }
    }

    private sealed class SpinSystem : ISystem
    {
        public void Update(Vultured.Ecs.World world, float deltaSeconds)
        {
            foreach (var e in world.Query<Spin, SceneNode>())
            {
                var transform = world.Get<SceneNode>(e).Node.Transform;
                transform.Rotation *= Quaternion.CreateFromAxisAngle(Vector3.UnitY, world.Get<Spin>(e).Speed * deltaSeconds);
            }
        }
    }

    private readonly Vultured.Ecs.World _world = new();
    private readonly SystemRunner _systems = new();

    public override string Name => "ecs";
    public override string Description => "ECS: sei sfere in orbita e un anello di cubi che ruotano, mossi da due sistemi.";

    protected override void OnLoad()
    {
        PlaceCamera(new Vector3(4.5f, 3.6f, 5.5f), new Vector3(0, 0.8f, 0));
        AddGround();
        Add("Pedestal", Shared.Cube, Paint(new Vector4(0.8f, 0.8f, 0.8f, 1), roughness: 0.6f),
            new Vector3(0, 0.6f, 0), new Vector3(0.8f, 1.2f, 0.8f));

        _systems.Add(new OrbitSystem());
        _systems.Add(new SpinSystem());
        for (var i = 0; i < 6; i++)
        {
            var node = new Node($"Orbiter {i}") { Mesh = Shared.Sphere, Material = Paint(new Vector4(0.3f + i * 0.1f, 0.9f - i * 0.12f, 0.5f, 1)) };
            node.Transform.Scale = new Vector3(0.25f);
            var e = _world.CreateWithNode(node, Scene.Root);
            _world.Add(e, new Orbit(Radius: 2.2f, Speed: 0.8f, Phase: i * MathF.Tau / 6, Height: 2.4f));
        }
        for (var i = 0; i < 12; i++)
        {
            var angle = i * MathF.Tau / 12;
            var node = new Node($"Spinner {i}")
            {
                Mesh = Shared.Cube,
                Material = Paint(new Vector4(SharedAssets.HueToRgb(i / 12f), 1), roughness: 0.4f),
            };
            node.Transform.Position = new Vector3(MathF.Cos(angle) * 3.2f, 0.25f, MathF.Sin(angle) * 3.2f);
            node.Transform.Scale = new Vector3(0.5f);
            _world.Add(_world.CreateWithNode(node, Scene.Root), new Spin(0.5f + i * 0.15f));
        }
    }

    public override void Update(float deltaSeconds) => _systems.Update(_world, deltaSeconds);
}
