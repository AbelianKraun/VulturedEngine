using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics;

/// <summary>
/// The spawner between the pile and the platforms: crates of one prefab drop into a tray while the scene runs. The prefab
/// is built in code here; in a project it is a <c>.prefab.json</c> file and <c>App.Prefabs.Spawn</c> takes its name.
/// </summary>
internal sealed partial class PhysicsScene
{
    private const string CratePrefab = "Crate";
    private static readonly Vector3 SpawnerOrigin = new(-2.9f, 0, 4.2f);
    private CrateSpawner _spawner = null!;

    private void BuildSpawner()
    {
        var game = _runtime.App;
        var dark = Paint(new(0.13f, 0.21f, 0.28f, 1), metallic: 0.2f);
        var tray = new Node("Crate tray");
        tray.Transform.Position = SpawnerOrigin;
        Part("Floor", new(0, 0.04f, 0), new(2.2f, 0.08f, 2.2f));
        foreach (var side in new[] { -1.06f, 1.06f })
        {
            Part("Rim", new(side, 0.24f, 0), new(0.08f, 0.32f, 2.2f));
            Part("Rim", new(0, 0.24f, side), new(2.2f, 0.32f, 0.08f));
        }
        // Nodes built in code get their bodies as soon as they join the running scene.
        game.Spawn(tray);

        var crate = new Node("Crate", Shared.Cube, Paint(new(0.80f, 0.50f, 0.20f, 1), roughness: 0.6f));
        crate.Components = crate.Components! with { Body = new() { Motion = BodyMotion.Dynamic, Mass = 3 } };
        crate.Transform.Scale = new(0.42f);
        crate.SetBehaviourField<SpawnedCrate>(nameof(SpawnedCrate.Spin), new Vector3(1.5f, 0.6f, 2));
        crate.Behaviours.Add(typeof(SpawnedCrate).FullName!);
        var band = crate.Add(new Node("Band", Shared.Cube, dark));
        band.Transform.Scale = new(1.04f, 0.22f, 1.04f);
        game.Prefabs.Register(CratePrefab, crate);

        var spawner = new Node("Crate spawner") { Behaviours = { typeof(CrateSpawner).FullName! } };
        spawner.Transform.Position = SpawnerOrigin + new Vector3(0, 1.4f, 0);
        spawner.SetBehaviourField<CrateSpawner>(nameof(CrateSpawner.Prefab), CratePrefab);
        spawner.SetBehaviourField<CrateSpawner>(nameof(CrateSpawner.Limit), 6);
        _spawner = game.GetBehaviour<CrateSpawner>(game.Spawn(spawner))!;

        void Part(string name, Vector3 position, Vector3 size)
        {
            var part = tray.Add(new Node(name, Shared.Cube, dark));
            part.Components = part.Components! with { Body = new() };
            part.Transform.Position = position;
            part.Transform.Scale = size;
        }
    }

    private void DrawSpawnerLabel() =>
        DrawWorldLabel($"PREFAB SPAWNER  {_spawner.Live} live, {_spawner.Waiting} pooled", SpawnerOrigin + new Vector3(0, 0.1f, 1.5f));
}

/// <summary>
/// Drops instances of a prefab from its node. N drops one more, reusing the oldest once <see cref="Limit"/> are live, and X
/// takes them all back into the pool.
/// </summary>
internal sealed class CrateSpawner : KeyScript
{
    [Asset(AssetKind.Prefab)] public string Prefab = "";
    [Range(1, 50), Tooltip("Crates that can be live at once.")] public int Limit = 10;
    [Range(0, 10), Tooltip("Crates dropped when the scene starts.")] public int Initial = 3;

    private readonly Queue<Node> _crates = new();
    private int _dropped;

    public int Live => App.Prefabs.Count(Prefab);
    public int Waiting => App.Prefabs.Pooled(Prefab);

    public override void Start()
    {
        App.Prefabs.Prewarm(Prefab, Limit);
        for (var i = 0; i < Initial; i++) Drop();
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.N))
        {
            Drop();
            Log.Info($"Prefab spawner: dropped a crate, {Live} live and {Waiting} pooled, {App.Physics.Bodies.Count} bodies.");
        }
        if (Pressed(Key.X))
        {
            foreach (var crate in App.Prefabs.Instances(Prefab)) App.Prefabs.Despawn(crate);
            _crates.Clear();
            Log.Info($"Prefab spawner: despawned the crates, {Live} live and {Waiting} pooled, {App.Physics.Bodies.Count} bodies.");
        }
    }

    private void Drop()
    {
        if (_crates.Count == Limit) App.Prefabs.Despawn(_crates.Dequeue());
        var turn = _dropped * 2.4f;
        var above = new Vector3(MathF.Cos(turn) * 0.45f, _crates.Count * 0.3f, MathF.Sin(turn) * 0.45f);
        _crates.Enqueue(App.Prefabs.Spawn(Prefab, Node.Transform.Position + above, Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn)));
        _dropped++;
    }
}

/// <summary>Sets its crate spinning each time it is spawned.</summary>
internal sealed class SpawnedCrate : Behaviour
{
    [Tooltip("Radians per second.")] public Vector3 Spin = Vector3.Zero;

    public override void Start() => App.GetBody(Node)!.AngularVelocity = Spin;
}
