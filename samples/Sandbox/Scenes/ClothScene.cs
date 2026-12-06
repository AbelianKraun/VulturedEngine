using System.Numerics;
using Vultured;
using Vultured.Physics;
using Vultured.Physics.Soft;
using Silk.NET.Input;

internal sealed class ClothScene : DemoScene
{
    private readonly List<SoftMesh> _meshes = [];
    private PhysicsWorld _physics = null!;
    private SoftWorld _soft = null!;
    private bool _wind = true;

    public override string Name => "cloth";
    public override string Description => "Bandiera al vento, stoffa su una sfera e cubi deformabili su ostacoli PhysX.";

    protected override void OnLoad()
    {
        PlaceCamera(new(6.2f, 4.8f, 9.0f), new(0.1f, 1.6f, -0.3f));
        AddGround(new(0.34f, 0.39f, 0.47f, 1), checkered: false);
        _physics = Own(new PhysicsWorld());
        _soft = Own(new SoftWorld(_physics, new SoftWorldOptions { Substeps = 7 }));
        _physics.CreateStatic(new ColliderShape.Box(new(20, 1, 20)), new(0, -0.5f, 0));
        var dark = Paint(new(0.10f, 0.15f, 0.2f, 1), 0.5f, 0.44f);

        var pole = Own(Mesh.Create(Device, MeshData.Cylinder(radius: 0.065f, height: 4.0f)));
        Add("Flagpole", pole, dark, new(-3.9f, 2, -0.75f));
        Add("Flagpole base", Shared.Cube, dark, new(-3.9f, 0.15f, -0.75f), new(0.66f, 0.3f, 0.66f));
        var flag = Cloth.Create(new ClothOptions
        {
            Center = new(-2.7f, 3.15f, -0.75f), Width = 2.4f, Length = 1.25f, Columns = 19, Rows = 12,
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2),
        });
        for (var row = 0; row < flag.Rows; row++) flag.Pin(flag.ParticleAt(0, row));
        Display("Wind flag", flag, Paint(new(0.93f, 0.28f, 0.12f, 1), roughness: 0.86f));

        var globe = new Vector3(-0.1f, 1.1f, 0.55f);
        _physics.CreateStatic(new ColliderShape.Sphere(1.1f), globe);
        Add("Drape sphere", Shared.Sphere, dark, globe, new(2.2f));
        var drape = Cloth.Create(new ClothOptions
        {
            Center = globe + new Vector3(0, 1.40f, 0), Width = 3.2f, Length = 3.0f, Columns = 23, Rows = 23,
            Drag = 0.035f, Lift = 0,
        });
        // Hold the center against the crown so the wind moves the folds without blowing the cloth off the display.
        drape.Pin(drape.ParticleAt(11, 11), globe + new Vector3(0, 1.12f, 0));
        drape.Pin(drape.ParticleAt(10, 11), globe + new Vector3(-0.15f, 1.11f, 0));
        drape.Pin(drape.ParticleAt(12, 11), globe + new Vector3(0.15f, 1.11f, 0));
        Display("Blue drape", drape, Paint(new(0.12f, 0.54f, 0.9f, 1), roughness: 0.74f));

        var stand = Paint(new(0.46f, 0.42f, 0.38f, 1), roughness: 0.78f);
        for (var i = 0; i < 2; i++)
        {
            var position = new Vector3(2.6f + i * 1.8f, 0.37f + i * 0.22f, -0.2f - i * 2f);
            var size = new Vector3(1.7f, position.Y * 2, 1.65f);
            _physics.CreateStatic(new ColliderShape.Box(size), position);
            Add("Jelly platform", Shared.Cube, stand, position, size);
            var cube = SoftBody.Create(TetMesh.Box(new(1.06f), cells: 3), new SoftBodyOptions
            {
                Position = position + new Vector3(0, 2.6f, 0),
                Rotation = Quaternion.CreateFromYawPitchRoll(i * 0.5f, 0.15f, 0.1f),
                EdgeCompliance = i == 0 ? 8e-6f : 2e-5f,
                VolumeCompliance = 1e-8f,
            });
            Display("Jelly", cube, Paint(i == 0 ? new(0.28f, 0.83f, 0.4f, 1) : new(0.74f, 0.33f, 0.85f, 1), roughness: 0.24f));
        }
    }

    private void Display(string name, SoftObject body, Material material)
    {
        _soft.Add(body);
        var mesh = Own(new SoftMesh(Device, body));
        _meshes.Add(mesh);
        Add(name, mesh.Mesh, material, Vector3.Zero);
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.V) _wind = !_wind;
    }

    public override void Update(float deltaSeconds)
    {
        var t = (float)Time.Total;
        _soft.Wind = _wind ? new(7.5f, 0.4f * MathF.Sin(t * 2.1f), 2f * MathF.Cos(t * 2.6f)) : Vector3.Zero;
        _physics.Advance(deltaSeconds);
        foreach (var mesh in _meshes) mesh.Update(_soft.Alpha);
        DrawHint("V  Attiva / disattiva il vento    WASD + mouse  Esplora");
    }
}
