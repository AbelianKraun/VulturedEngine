using System.Numerics;
using Vultured;
using Vultured.Animation;
using Silk.NET.Input;

/// <summary>
/// Animation in one valley: the easing gallery with a sequence, a parallel group and a curve-driven light in front,
/// two toon explorers on the left, two GPU-skinned ribbons on the right and a mannequin that walks by root motion beside
/// the gallery, with another on its left that climbs over blocks by constraints and a third behind it whose cape and ponytail
/// swing on spring bones. P pauses them all, C looks closer at the blocks, at the cape and then at the parade ground behind
/// the camera, where a crowd takes fewer poses the farther it stands and a click says which bone of the target it hit, then
/// at two faces that change their expression with morph targets, at a runner whose clips a state machine chooses, and
/// at last at three people of different build that play the clips of one.
/// </summary>
internal sealed partial class AnimationScene : DemoScene
{
    private static readonly Vector3 Gallery = new(0, 0, 3.4f);
    private static readonly Vector3 Toon = new(-4.2f, 0, -3.2f);
    private static readonly Vector3 Skinning = new(4.2f, 0, -3.2f);
    private static readonly string[] RampNames = ["3 bands / texture", "2 bands", "5 bands", "texture"];

    private readonly TweenManager _tweens = new();
    private readonly List<(EaseType Ease, Vector3 Position)> _labels = [];
    private readonly AnimationCurve _lightCurve = AnimationCurve.EaseInOut(0, 0.3f, 1.15f, 12);
    private readonly List<(Node Node, Material Analytic, Material Textured, bool StartsTextured)> _parts = [];
    private Node _light = null!;
    private Material _lampMaterial = null!;
    private Model _opaque = null!;
    private Model _masked = null!;
    private AnimationClip _clip = null!;
    private float _elapsed;
    private bool _paused;
    private int _view;
    private int _ramp;

    public override string Name => "animation";
    public override string Description =>
        "Easing gallery, tween sequences and groups, a ping-pong light curve, GPU skinning, a mannequin blending idle, walk and run, another whose feet, gaze and arm follow steps and a lantern, a third with a cape and a ponytail on spring bones, a crowd that saves poses by distance, a target that names the bone a shot hits, faces with expressions, blinks and mouth shapes on morph targets, a runner whose idle, walk, run and jump an animator controller chooses, a short and a tall figure that play the clips of a mannequin through humanoid avatars, and toon-shaded explorers with outlines.";

    protected override void OnLoad()
    {
        LookAtStations();
        Scene.Lighting = Scene.Lighting with
        {
            SkyZenith = new(0.09f, 0.26f, 0.50f),
            SkyHorizon = new(0.55f, 0.65f, 0.73f),
            CloudCoverage = 0,
            ShadowDistance = 35,
        };
        SetSun(new(0.85f, -0.85f, -0.45f), new(4.0f, 3.4f, 2.85f));
        Scene.Rendering.Outlines.InvertedHull = true;
        Scene.Rendering.Outlines.ScreenSpace = true;
        Scene.Rendering.Fog.Enabled = true;
        Scene.Rendering.Fog.Density = 0.012f;
        AddTerrain();
        AddGallery();
        AddToonStation();
        AddSkinningStation();
        AddWalkingStation();
    }

    private void LookAtStations()
    {
        if (_view == 6) PlaceCamera(Troupe + new Vector3(0.9f, 2.1f, 4.4f), Troupe + new Vector3(0, 0.95f, -1.2f));
        else if (_view == 5) PlaceCamera(Running + new Vector3(0, 3.4f, 8.4f), Running + new Vector3(0, 1.7f, 0));
        else if (_view == 4) PlaceCamera(Faces + new Vector3(0, 1.75f, 5.2f), Faces + new Vector3(0, 1.6f, 0));
        else if (_view == 1) PlaceCamera(Climbing + new Vector3(-0.6f, 2.6f, 6.4f), Climbing + new Vector3(0, 1.5f, 0));
        else if (_view == 3) PlaceCamera(Parade + new Vector3(0, 2.7f, 5), Parade + new Vector3(0, 0.9f, -4));
        else if (_view == 2) PlaceCamera(Caped + new Vector3(0.6f, 3.2f, 5.4f), Caped + new Vector3(0, 1.6f, 0));
        else PlaceCamera(new(0, 10.5f, 11.8f), new(0, 0.6f, 0.2f));
    }

    private void AddGallery()
    {
        var rows = new[]
        {
            Paint(new(0.10f, 0.63f, 0.83f, 1)),
            Paint(new(0.99f, 0.44f, 0.11f, 1)),
            Paint(new(0.31f, 0.76f, 0.43f, 1)),
        };
        var rail = Paint(new(0.08f, 0.14f, 0.23f, 1));
        var eases = Enum.GetValues<EaseType>();
        for (var i = 0; i < eases.Length; i++)
        {
            var row = i / 11;
            var start = Gallery + new Vector3((i % 11 - 5) * 0.96f, 0.33f, -3f + row * 1.95f);
            var cube = Add(eases[i].ToString(), Shared.Cube, rows[row], start, new(0.44f));
            Add("Start marker", Shared.Cube, rail, start with { Y = 0.065f }, new(0.72f, 0.13f, 1.24f));
            _tweens.Run(Tween.Vector3(start, start + new Vector3(0, 0.95f, 0), 1.35f,
                p => cube.Transform.Position = p).SetEase(eases[i]).SetRepeat(-1, yoyo: true));
            _labels.Add((eases[i], start with { Y = 0.08f, Z = start.Z + 0.68f }));
        }

        var sequenceAt = Gallery + new Vector3(-3.4f, 0, 3.2f);
        var sequence = Add("Sequence", Shared.Cube, rows[1], sequenceAt + new Vector3(0, 0.42f, 0), new(0.55f));
        var group = Add("Group", Shared.Cube, rows[0], Gallery + new Vector3(0, 0.42f, 3.2f), new(0.55f));
        var spin = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        var groupStep = new TweenGroup()
            .With(Tween.Quaternion(Quaternion.Identity, spin, 1.30f, q => group.Transform.Rotation = q).SetEase(EaseType.SineInOut).SetRepeat(1, yoyo: true))
            .With(Tween.Vector3(new Vector3(0.55f), new(0.87f, 0.95f, 0.87f), 1.30f,
                s => group.Transform.Scale = s).SetEase(EaseType.SineInOut).SetRepeat(1, yoyo: true));
        _tweens.Run(new TweenSequence()
            .Then(Tween.Float(0.42f, 1.1f, 0.65f, y => sequence.Transform.Position = sequenceAt with { Y = y }))
            .Wait(0.2f)
            .Then(Tween.Float(1.1f, 0.42f, 0.72f, y => sequence.Transform.Position = sequenceAt with { Y = y }).SetEase(EaseType.BounceOut))
            .Wait(0.3f).SetRepeat(-1));
        _tweens.Run(new TweenSequence().Then(groupStep).SetRepeat(-1));

        _lampMaterial = Paint(new(0.1f, 0.16f, 0.2f, 1));
        var lamp = Add("Curve light", Shared.Sphere, _lampMaterial, Gallery + new Vector3(3.4f, 0.66f, 3.2f), new(0.48f));
        _lightCurve.PostWrap = WrapMode.PingPong;
        _light = AddPointLight(lamp.Transform.Position, Vector3.One, 3.4f);
    }

    private void AddToonStation()
    {
        var ramp = Own(new Texture(Device, 5, 1,
        [
             35,  18,  58, 255,   72,  43, 107, 255,  121, 105, 173, 255,
            213, 200, 245, 255,  255, 240, 218, 255,
        ], srgb: false, name: "Toon RGB ramp"));
        AddExplorer("Coral", Toon + new Vector3(-1.45f, 0, 0.25f), 0.32f, new(0.83f, 0.16f, 0.065f, 1), ramp, false);
        AddExplorer("Turquoise", Toon + new Vector3(1.45f, 0, -0.35f), 0.2f, new(0.035f, 0.46f, 0.49f, 1), ramp, true);

        AddPointLight(Toon + new Vector3(1, 2.8f, 3), new Vector3(0.50f, 0.77f, 1) * 1.8f, 6);
        var gobo = Own(new Texture(Device, 4, 1, [255, 200, 150, 255, 75, 50, 30, 255,
            255, 200, 150, 255, 75, 50, 30, 255], name: "Toon spot stripes"));
        var spot = Toon + new Vector3(-3.2f, 4.1f, 2.2f);
        AddSpotLight(spot, Toon + new Vector3(-1.4f, 1, 0) - spot, new Vector3(2.4f, 1.9f, 1.5f), range: 7, innerAngle: 0.35f, outerAngle: 0.6f)
            .Runtime.Light!.Cookie = gobo;
        AddAreaLight(Toon + new Vector3(4.2f, 3.7f, 1.1f), Vector3.UnitZ * 0.7f, Vector3.UnitY * 0.6f, new(0.65f, 0.80f, 1), intensity: 3, range: 8);
    }

    private void AddExplorer(string name, Vector3 position, float yaw, Vector4 paint, Texture ramp, bool textured)
    {
        var explorer = Scene.Root.Add(new Node(name));
        explorer.Transform.Position = position;
        explorer.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
        var shell = Palette(paint, 2.7f, new Vector3(paint.Z, paint.X, paint.Y) * 0.036f);
        var cream = Palette(new(0.88f, 0.76f, 0.51f, 1), 1.6f, new(0.026f, 0.012f, 0.02f));
        var dark = Palette(new(0.025f, 0.046f, 0.076f, 1), 0, default);
        var glass = Palette(new(0.10f, 0.59f, 0.88f, 1), 0, default);
        glass.Analytic.EmissiveColor = glass.Textured.EmissiveColor = new(0.025f, 0.24f, 0.42f);

        Part("Torso", shell, new(0, 1.26f, 0), new(1.24f, 1.22f, 0.85f));
        Part("Chest plate", cream, new(0, 1.28f, 0.39f), new(0.62f, 0.66f, 0.2f));
        Part("Indicator", glass, new(0, 1.4f, 0.49f), new(0.18f, 0.18f, 0.07f));
        Part("Head", shell, new(0, 2.14f, 0), new(1.5f, 1.17f, 1.04f));
        Part("Visor", dark, new(0, 2.16f, 0.435f), new(1.14f, 0.59f, 0.35f));
        Part("Antenna", cream, new(0.25f, 2.78f, -0.08f), new(0.12f, 0.55f, 0.12f));
        Part("Antenna light", glass, new(0.25f, 3.05f, -0.08f), new(0.22f));
        foreach (var side in new[] { -1, 1 })
        {
            Part("Eye", glass, new(side * 0.23f, 2.19f, 0.58f), new(0.16f, 0.22f, 0.085f));
            Part("Headphone", cream, new(side * 0.68f, 2.13f, 0), new(0.31f, 0.52f, 0.61f));
            Part("Arm", shell, new(side * 0.70f, 1.32f, 0.04f), new(0.36f, 0.74f, 0.4f))
                .Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, side * 0.35f);
            Part("Glove", cream, new(side * 0.81f, 1.0f, 0.10f), new(0.34f, 0.34f, 0.42f));
            Part("Leg", dark, new(side * 0.28f, 0.59f, -0.02f), new(0.36f, 0.81f, 0.44f));
            Part("Boot", shell, new(side * 0.29f, 0.28f, 0.13f), new(0.53f, 0.45f, 0.76f));
        }

        (Material Analytic, Material Textured) Palette(Vector4 color, float width, Vector3 ink)
        {
            Material Create(Texture? texture)
            {
                var material = Own(Renderer.CreateMaterial(Shared.White, color, toonRamp: texture));
                material.ShadingModel = ShadingModel.Toon;
                material.OutlineWidth = width;
                material.OutlineColor = ink;
                material.Roughness = 0.28f;
                material.ToonRimStrength = width > 0 ? 0.23f : 0.04f;
                material.ToonSpecularStrength = 0.12f;
                return material;
            }
            return (Create(null), Create(ramp));
        }

        Node Part(string part, (Material Analytic, Material Textured) palette, Vector3 center, Vector3 scale)
        {
            var node = explorer.Add(new Node(part, Shared.Sphere, textured ? palette.Textured : palette.Analytic));
            node.Transform.Position = center;
            node.Transform.Scale = scale;
            _parts.Add((node, palette.Analytic, palette.Textured, textured));
            return node;
        }
    }

    private void AddSkinningStation()
    {
        var data = SkinnedGltfFixture.Import();
        _opaque = Own(Model.Create(Device, Renderer, data));
        _masked = Own(Model.Create(Device, Renderer, data));
        _clip = data.Animations[0];
        _opaque.Root.Transform.Position = Skinning + new Vector3(-1.4f, 0.08f, 0);
        _masked.Root.Transform.Position = Skinning + new Vector3(1.4f, 0.08f, 0);
        _opaque.Root.Transform.Scale = _masked.Root.Transform.Scale = new Vector3(1.5f);
        _opaque.FindNode("Ribbon")!.MeshRenderer!.Material = Paint(new(0.08f, 0.47f, 0.92f, 1), roughness: 0.35f);

        var pixels = new byte[32 * 32 * 4];
        for (var y = 0; y < 32; y++)
        for (var x = 0; x < 32; x++)
        {
            var i = (y * 32 + x) * 4;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = 255;
            pixels[i + 3] = ((x / 8 + y / 8) % 2 == 0) ? (byte)255 : (byte)0;
        }
        var cutout = Own(new Texture(Device, 32, 32, pixels, name: "Skinning cutout"));
        var mask = Paint(new(0.96f, 0.42f, 0.12f, 1), roughness: 0.4f, albedo: cutout);
        mask.AlphaMode = AlphaMode.Mask;
        mask.AlphaCutoff = 0.5f;
        _masked.FindNode("Ribbon")!.MeshRenderer!.Material = mask;
        Scene.Root.Add(_opaque.Root);
        Scene.Root.Add(_masked.Root);
    }

    /// <summary>A flat valley floor with a ridge behind the stations, painted by slope and with a path across it.</summary>
    private void AddTerrain()
    {
        const int size = 65;
        var hills = new float[size * size];
        for (var z = 0; z < size; z++)
        for (var x = 0; x < size; x++)
        {
            var u = (x - 32) / 32f;
            var v = (z - 32) / 32f;
            var ridge = MathF.Max(0, 1f - MathF.Pow((v + 0.66f) / 0.46f, 2));
            hills[z * size + x] = ridge * (0.43f + 0.22f * MathF.Cos(u * 7f + v * 2f));
        }
        var field = Heightfield.FromNormalized(hills, size, 24, 4);
        var terrain = Own(new Terrain(Device, field, layers:
        [
            Layer("Meadow", 105, 154, 127),
            Layer("Path", 188, 148, 105),
            Layer("Rock", 129, 126, 158),
            Layer("Peak", 212, 219, 224),
        ]));
        terrain.AutoPaint([new SplatRule(0), new SplatRule(2, MinSlopeDegrees: 28, SlopeBlend: 6)]);
        for (var x = -10f; x <= 10; x += 0.5f)
            terrain.Paint(1, new(x, -0.4f + 0.08f * x), radius: 1.7f, strength: 0.46f, falloff: 0.6f);
        Renderer.Terrain = terrain;

        static TerrainLayer Layer(string name, byte r, byte g, byte b) => new(name, [r, g, b, 180], 1, 0.2f, 0.9f);
    }

    public override void KeyDown(Key key)
    {
        switch (key)
        {
            case Key.P: _paused = !_paused; break;
            case Key.C:
                _view = (_view + 1) % 7;
                // Screen-space edges are as wide on a far figure as on a near one, and would blacken the crowd.
                Scene.Rendering.Outlines.ScreenSpace = _view < 3;
                LookAtStations();
                break;
            case Key.H: Scene.Rendering.Outlines.InvertedHull = !Scene.Rendering.Outlines.InvertedHull; break;
            case Key.E: Scene.Rendering.Outlines.ScreenSpace = !Scene.Rendering.Outlines.ScreenSpace; break;
            case Key.V: Scene.Rendering.Fog.Enabled = !Scene.Rendering.Fog.Enabled; break;
            case Key.R:
                _ramp = (_ramp + 1) % RampNames.Length;
                foreach (var (node, analytic, textured, startsTextured) in _parts)
                {
                    analytic.ToonBands = _ramp switch { 1 => 2, 2 => 5, _ => 3 };
                    node.MeshRenderer!.Material = _ramp == 3 || (_ramp == 0 && startsTextured) ? textured : analytic;
                }
                break;
        }
    }

    public override void Update(float deltaSeconds)
    {
        if (!_paused)
        {
            _elapsed += deltaSeconds;
            _tweens.Update(deltaSeconds);
        }
        var light = new Vector3(0.15f, 0.65f, 1f) * _lightCurve.Evaluate(_elapsed);
        _light.Runtime.Light!.Color = light;
        _lampMaterial.EmissiveColor = light * 0.36f;
        _opaque.SampleAnimation(_clip, BendTime(_elapsed), loop: false);
        _masked.SampleAnimation(_clip, BendTime(_elapsed + 0.65f), loop: false);

        _runtime!.Update(Time);

        if (_view == 3)
        {
            DrawParadeLabels();
            return;
        }
        if (_view == 4)
        {
            DrawFaceLabels();
            return;
        }
        if (_view == 5)
        {
            DrawRunnerLabels();
            return;
        }
        if (_view == 6)
        {
            DrawTroupeLabels();
            return;
        }
        DrawWalkingLabels();
        DrawClimbingLabels();
        DrawSpringLabels();
        foreach (var (ease, position) in _labels) DrawWorldLabel(ease.ToString(), position, 12);
        DrawWorldLabel("Sequence", Gallery + new Vector3(-3.4f, 0.12f, 3.95f));
        DrawWorldLabel("Parallel group", Gallery + new Vector3(0, 0.12f, 3.95f));
        DrawWorldLabel("Ping-pong light", Gallery + new Vector3(3.4f, 0.12f, 3.95f));
        DrawWorldLabel("Opaque skin", Skinning + new Vector3(-1.4f, 3.4f, 0));
        DrawWorldLabel("Alpha cutout skin", Skinning + new Vector3(1.4f, 3.4f, 0));
        DrawWorldLabel("Toon explorers", Toon + new Vector3(0, 3.5f, 0));
        DrawHint($"P  {(_paused ? "Resume" : "Pause")}    H  Hull outline {On(Scene.Rendering.Outlines.InvertedHull)}    " +
            $"E  Edges {On(Scene.Rendering.Outlines.ScreenSpace)}    R  Ramp {RampNames[_ramp]}    V  Fog {On(Scene.Rendering.Fog.Enabled)}    T  Pace    G  Wave    F  Feet    K  Reach    B  Wind    J  Jump    C  Closer");

        static string On(bool value) => value ? "ON" : "OFF";
    }

    private static float BendTime(float seconds) => (1 - MathF.Cos(seconds * 2.4f)) * 0.5f;
}
