using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class DecalsScene : DemoScene
{
    private const float BackFace = -2.85f;
    private SceneRuntime _runtime = null!;
    private ImpactDecalScript _impacts = null!;

    public override string Name => "decals";
    public override string Description => "Graffiti, sporco, segnaletica e crepe proiettati su una banchina. Gli impatti vengono da un Behaviour.";

    protected override void OnLoad()
    {
        PlaceCamera(new(3.9f, 3.2f, 8.1f), new(-0.45f, 1.32f, -2.1f));
        Scene.DecalsEnabled = !Options.NoDecals;
        Scene.Lighting = Lighting.Default with
        {
            SunDirection = Vector3.Normalize(new Vector3(-0.72f, -0.62f, -0.47f)),
            SunColor = new(3.3f, 2.85f, 2.45f),
            CloudCoverage = 0,
        };
        var concrete = Paint(new(0.39f, 0.41f, 0.4f, 1), roughness: 0.83f);
        var dark = Paint(new(0.15f, 0.18f, 0.19f, 1), roughness: 0.73f);
        var steel = Paint(new(0.24f, 0.33f, 0.39f, 1), metallic: 0.55f, roughness: 0.34f);
        AddGround(new(0.24f, 0.26f, 0.27f, 1), checkered: false);
        Add("Concrete back wall", Shared.Cube, concrete, new(-0.45f, 1.9f, -3), new(9.4f, 3.8f, 0.3f));
        Add("Concrete side wall", Shared.Cube, concrete, new(-5.3f, 1.9f, -0.7f), new(0.3f, 3.8f, 4.9f));
        Add("Baseboard", Shared.Cube, dark, new(-0.45f, 0.1f, -2.77f), new(9.4f, 0.2f, 0.16f));
        Add("Wall cap", Shared.Cube, dark, new(-0.45f, 3.74f, -2.91f), new(9.4f, 0.12f, 0.38f));
        Add("Painted steel, decal opt-out", Shared.Cube, steel, new(2.48f, 0.67f, -2.55f), new(1.34f, 1.33f, 0.66f))
            .LayerMask = 2;
        Add("Steel base", Shared.Cube, dark, new(2.48f, 0.11f, -2.45f), new(1.54f, 0.22f, 0.95f));
        Scene.PointLights.Add(new PointLight(new(1.25f, 2.58f, -1.6f), new(9, 6.03f, 3.42f), 6f));

        Project("Graffiti", new(-1.83f, 2.28f, BackFace), Vector3.UnitZ, new(4.5f, 1.7f, 0.40f),
            new DecalMaterial(MakeTexture("Graffiti", Graffiti)), new DecalSettings { Roughness = 0.56f, SortOrder = 1 });
        Project("Water stains", new(2.32f, 1.74f, BackFace), Vector3.UnitZ, new(2.65f, 3.05f, 1.7f),
            new DecalMaterial(MakeTexture("Water stains", Dirt)), new DecalSettings { Blend = 0.65f, Roughness = 0.96f });
        Project("Road marking", new(-0.35f, 0, 0.92f), Vector3.UnitY, new(2.7f, 3.45f, 0.18f),
            new DecalMaterial(MakeTexture("Road marking", Road)), new DecalSettings { Roughness = 0.48f });
        Project("Spalled concrete", new(0.95f, 1.47f, BackFace), Vector3.UnitZ, new(2.08f, 2.72f, 0.5f),
            new DecalMaterial(MakeTexture("Crack mask", CrackColor), MakeTexture("Crack normals", CrackNormal, srgb: false)),
            new DecalSettings { AlbedoWeight = 0.62f, NormalStrength = 1.8f, Roughness = 0.93f, SortOrder = 2 });

        var impact = new DecalMaterial(MakeTexture("Impact", Impact));
        if (Options.DecalStress)
        {
            for (var y = 0; y < 8; y++)
            for (var x = 0; x < 12; x++)
                Project("Weathered chip", new(-4.65f + x * 0.74f, 0.36f + y * 0.41f, BackFace), Vector3.UnitZ,
                    new(0.24f, 0.23f, 0.16f), impact, new DecalSettings { Blend = 0.72f, SortOrder = 3 });
        }

        _runtime = Own(new SceneRuntime(App, Scene));
        _impacts = _runtime.App.AddBehaviour<ImpactDecalScript>(Scene.Root.Add(new Node("Impact spawner")));
        _impacts.Material = impact;
    }

    public override void Update(float deltaSeconds)
    {
        _impacts.PointerRay = TryPointerRay(out var ray) ? ray : null;
        _runtime.Update(Time);
        DrawHint("Click  Impact at cursor    F  Impact at center    C  Clear impacts");
    }

    private void Project(string name, Vector3 position, Vector3 normal, Vector3 size, DecalMaterial material, DecalSettings settings)
    {
        var pose = DecalProjection.AtSurface(position, normal);
        var node = Scene.Root.Add(new Node(name)
        {
            Components = new NodeComponents { Decal = settings with { Size = size } },
            DecalMaterial = material,
        });
        node.Transform.Position = position;
        node.Transform.Rotation = Quaternion.CreateFromRotationMatrix(pose);
    }

    private Texture MakeTexture(string name, Func<Vector2, Vector4> sample, bool srgb = true)
    {
        const int size = 256;
        var bytes = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var color = Vector4.Clamp(sample(new Vector2(x + 0.5f, y + 0.5f) / size), Vector4.Zero, Vector4.One);
            var offset = (y * size + x) * 4;
            bytes[offset] = (byte)MathF.Round(color.X * 255);
            bytes[offset + 1] = (byte)MathF.Round(color.Y * 255);
            bytes[offset + 2] = (byte)MathF.Round(color.Z * 255);
            bytes[offset + 3] = (byte)MathF.Round(color.W * 255);
        }
        return Own(new Texture(Device, size, size, bytes, srgb, name));
    }

    private static readonly Vector2[][] Letters =
    [
        [new(.08f,.73f), new(.08f,.26f), new(.22f,.26f), new(.23f,.47f), new(.08f,.48f), new(.25f,.75f)],
        [new(.30f,.27f), new(.45f,.27f)],
        [new(.375f,.27f), new(.375f,.73f)],
        [new(.30f,.73f), new(.45f,.73f)],
        [new(.53f,.73f), new(.53f,.28f), new(.69f,.28f)],
        [new(.53f,.48f), new(.665f,.48f)],
        [new(.73f,.29f), new(.93f,.29f)],
        [new(.83f,.29f), new(.83f,.73f)],
    ];

    private static readonly Vector2[][] Cracks =
    [
        [new(.32f,.04f), new(.44f,.24f), new(.36f,.38f), new(.56f,.54f), new(.49f,.65f), new(.67f,.81f), new(.75f,.98f)],
        [new(.36f,.38f), new(.24f,.45f), new(.18f,.63f), new(.07f,.70f)],
        [new(.56f,.54f), new(.72f,.42f), new(.89f,.43f), new(.97f,.32f)],
        [new(.49f,.65f), new(.34f,.78f), new(.33f,.92f)],
    ];

    private static float Distance(Vector2 p, Vector2[][] strokes)
    {
        var distance = float.PositiveInfinity;
        foreach (var stroke in strokes)
        for (var i = 1; i < stroke.Length; i++)
        {
            var a = stroke[i - 1];
            var ab = stroke[i] - a;
            var t = Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
            distance = Math.Min(distance, Vector2.DistanceSquared(p, a + ab * t));
        }
        return MathF.Sqrt(distance);
    }

    private static Vector4 Graffiti(Vector2 p)
    {
        var skew = new Vector2(0.5f + (p.X - 0.5f) * 1.14f + (p.Y - 0.5f) * 0.21f,
            p.Y + 0.07f * (p.X - 0.5f));
        var d = Distance(skew, Letters);
        var wear = Noise(p);
        var overspray = Math.Clamp((0.063f - d) * 130, 0, 1) * (0.72f + wear * 0.28f);
        var fill = Math.Clamp((0.041f - d) * 250, 0, 1);
        var pigment = Vector3.Lerp(new(.04f, .12f, .2f),
            Vector3.Lerp(new(.11f, .84f, .78f), new(.99f, .57f, .22f), Math.Clamp((p.Y - 0.34f) * 2.2f, 0, 1)), fill);
        return new(pigment * (0.82f + 0.18f * wear), overspray);
    }

    private static Vector4 Dirt(Vector2 p)
    {
        var edge = 1 - Math.Clamp((Vector2.Distance(p, new(.5f, .43f)) - 0.19f) * 4, 0, 1);
        var streak = MathF.Sin(p.X * 61 + MathF.Sin(p.Y * 7) * 1.8f) * .22f + .47f;
        return new(.18f, .22f, .18f, edge * streak * (.68f + Noise(p) * .32f));
    }

    private static Vector4 Road(Vector2 p)
    {
        var x = MathF.Abs(p.X - .5f);
        var y = 1 - p.Y - x * .68f;
        var stripe = Math.Min(MathF.Abs(y - .12f), Math.Min(MathF.Abs(y - .35f), MathF.Abs(y - .58f)));
        var alpha = Math.Clamp((.049f - stripe) * 180, 0, 1) * Math.Clamp((.38f - x) * 170, 0, 1);
        var wear = Noise(p);
        return new(.99f, .79f, .25f, alpha * (.45f + wear * .5f));
    }

    private static float CrackHeight(Vector2 p) => Math.Clamp(CrackDistance(p) * 57, 0, 1);
    private static float CrackDistance(Vector2 p) =>
        Distance(p + new Vector2(MathF.Sin(p.Y * 91) * .008f, MathF.Sin(p.X * 79) * .009f), Cracks);

    private static Vector4 CrackColor(Vector2 p)
    {
        var distance = CrackDistance(p);
        var dirt = Math.Clamp(distance * 58, 0, 1);
        return new(Vector3.Lerp(new(.10f, .105f, .10f), new(.57f, .6f, .57f), dirt),
            Math.Clamp((.046f - distance) * 35, 0, 1));
    }

    private static Vector4 CrackNormal(Vector2 p)
    {
        const float step = 1f / 256;
        var x = CrackHeight(p - new Vector2(step, 0)) - CrackHeight(p + new Vector2(step, 0));
        var y = CrackHeight(p - new Vector2(0, step)) - CrackHeight(p + new Vector2(0, step));
        return new(Vector3.Normalize(new Vector3(x, y, .38f)) * .5f + new Vector3(.5f), 1);
    }

    private static Vector4 Impact(Vector2 p)
    {
        var delta = (p - new Vector2(.5f)) * 2;
        var size = delta.Length();
        var angle = MathF.Atan2(delta.Y, delta.X);
        var edge = .61f + .12f * MathF.Sin(angle * 7) + .075f * MathF.Sin(angle * 13);
        var rim = Math.Clamp((size - .22f) * 6, 0, 1);
        return new(Vector3.Lerp(new(.055f, .05f, .047f), new(.58f, .54f, .47f), rim),
            Math.Clamp((edge - size) * 8, 0, 1) * (0.66f + Noise(p) * 0.31f));
    }

    private static float Noise(Vector2 p)
    {
        var hash = MathF.Sin(Vector2.Dot(p, new Vector2(493.27f, 769.33f))) * 17021.23f;
        return hash - MathF.Floor(hash);
    }
}

internal sealed class ImpactDecalScript : KeyScript
{
    private bool _held;
    public DecalMaterial Material { get; set; }
    public Ray? PointerRay { get; set; }

    public override void Update(Time time)
    {
        if (Pressed(Key.C)) App.Decals.Clear();
        var down = Input.Mice.FirstOrDefault()?.IsButtonPressed(MouseButton.Left) == true;
        if (down && !_held && PointerRay is { } pointer) Stamp(pointer);
        _held = down;
        if (Pressed(Key.F)) Stamp(new Ray(Scene.Camera.Position, Scene.Camera.Forward));
    }

    private void Stamp(Ray ray)
    {
        if (!Scene.Raycast(ray, out var hit, precision: RaycastPrecision.Triangles) || (hit.Node.LayerMask & 1) == 0) return;
        var handle = App.Decals.Spawn(Material, hit.Point, hit.FaceNormal, new(.36f, .36f, .16f), lifetime: 20,
            new DecalSettings { Roughness = 0.89f, Metallic = 0, SortOrder = 10 });
        if (App.Decals.TryGet(handle, out _)) Log.Info("Decal demo: Behaviour spawned an impact");
    }
}
