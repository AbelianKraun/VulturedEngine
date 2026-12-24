using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics;

/// <summary>
/// The surface walk, away from the yard: four floors that sound and splash differently under a walking character, dropped
/// crates and balls, and shots. <see cref="SurfaceWalk"/> builds it when U is pressed.
/// </summary>
internal sealed partial class PhysicsScene
{
    private SurfaceWalk _surfaces = null!;
    private Texture _dent = null!;

    private void BuildSurfaces()
    {
        _dent = Own(DentTexture());
        Scene.ResolveSceneTexture = (key, normal) => key == SurfaceWalk.Dent && !normal ? _dent : null;
        _surfaces = _runtime.App.AddBehaviour<SurfaceWalk>(Scene.Root.Add(new Node("Surface walk")), walk =>
        {
            (walk.Cube, walk.Sphere) = (Shared.Cube, Shared.Sphere);
            walk.Body = Own(Mesh.Create(Device, MeshData.Capsule(0.3f, 1.5f)));
            walk.Paint = (color, metallic, roughness) => Paint(color, metallic, roughness);
        });
    }

    private Texture DentTexture()
    {
        const int size = 64;
        var pixels = new byte[size * size * 4];
        for (var index = 0; index < size * size; index++)
        {
            var away = Vector2.Distance(new(index % size, index / size), new(size / 2f - 0.5f)) / (size / 2f);
            var ring = MathF.Exp(-60 * (away - 0.7f) * (away - 0.7f));
            (pixels[index * 4], pixels[index * 4 + 1], pixels[index * 4 + 2]) = (28, 18, 10);
            pixels[index * 4 + 3] = (byte)(255 * Math.Clamp(MathF.Max(0.75f * (1 - away * 1.6f), ring * 0.9f), 0, 1));
        }
        return new(Device, size, size, pixels, srgb: true, "Dent");
    }

    private void DrawSurfaceLabels()
    {
        if (!_surfaces.IsOpen) return;
        foreach (var (name, position) in _surfaces.Floors) DrawWorldLabel(name.ToUpperInvariant(), position + new Vector3(0, 0.1f, 2.3f));
        DrawWorldLabel(_surfaces.LastStep, _surfaces.Walker + new Vector3(0, 2, 0));
        DrawWorldLabel(_surfaces.LastImpact, SurfaceWalk.Place + new Vector3(0, 0.6f, -3.1f));
    }
}

/// <summary>
/// Gives floors, crates and a character their surfaces from script. U opens the walk or goes back, I drops a crate and a
/// ball on every floor, H shoots at the next floor and O freezes the water, by registering another type under its name.
/// </summary>
internal sealed class SurfaceWalk : KeyScript
{
    public const string Dent = "dent";
    public static readonly Vector3 Place = new(0, 0, 60);
    private const float Spacing = 3.4f, Reach = 6, Stride = 0.8f;
    private static readonly string[] Names = ["wood", "metal", "grass", "water"];

    public Mesh Cube = null!, Sphere = null!, Body = null!;
    public Func<Vector4, float, float, Material> Paint = null!;

    private readonly List<Node> _dropped = [];
    private Node? _stage;
    private Node _walker = null!;
    private Material _water = null!;
    private (Vector3 Position, float Yaw, float Pitch) _view;
    private float _walked, _side = 1;
    private int _shots;

    public bool IsOpen => _stage is not null;
    public IEnumerable<(string Name, Vector3 Position)> Floors => Names.Select((name, index) => (App.Surfaces.Types.Get(name)!.Tag, FloorAt(index)));
    public Vector3 Walker => _walker.WorldMatrix.Translation;
    public string LastStep { get; private set; } = "";
    public string LastImpact { get; private set; } = "";

    public override void Start()
    {
        Define("wood", "Wood", new(0.62f, 0.40f, 0.20f, 1), new() { Friction = 0.6f, ImpactDecal = new() { AlbedoTexture = Dent, Size = new(0.7f, 0.7f, 0.3f), Lifetime = 30 } });
        Define("metal", "Metal", new(1, 0.75f, 0.30f, 1), new() { Friction = 0.35f, Slides = Sounds("metal-slide-1") });
        Define("grass", "Grass", new(0.35f, 0.62f, 0.16f, 1), new() { Friction = 0.9f, Bounce = 0 });
        Define("water", "Shallow water", new(0.55f, 0.80f, 0.95f, 1), new() { Friction = 0.5f, Bounce = 0 });
        App.Surfaces.Types.Register("bullet", new());
        // A pair with a sound of its own; what it leaves out still comes from the two types.
        Scene.SurfaceEffects = Scene.SurfaceEffects with
        {
            Responses = [new() { A = "metal", B = "wood", MinSpeed = 3, Sounds = new() { Clips = ["wood-crash-1", "wood-crash-2"], MinPitch = 0.7f, MaxPitch = 0.8f } }],
        };
        App.Surfaces.Played += Note;
    }

    public override void Stop() => App.Surfaces.Played -= Note;

    /// <summary>A type with the sounds and the puff of its name.</summary>
    private void Define(string name, string title, Vector4 color, SurfaceType type)
    {
        var puff = $"{name} puff";
        App.Prefabs.Register(puff, new Node(puff)
        {
            Components = new()
            {
                Particles = new()
                {
                    Burst = 26, Rate = 0, Capacity = 32, LifetimeMin = 0.35f, LifetimeMax = 0.8f, ConeAngle = 1.1f, SpeedMin = 0.8f, SpeedMax = 2.6f, Drag = 1.5f,
                    Gravity = new(0, -5, 0), StartSize = 0.09f, EndSize = 0.03f, StartColor = color, EndColor = color with { W = 0 },
                },
            },
        });
        App.Surfaces.Types.Register(name, type with
        {
            Tag = title, Tint = color, Footsteps = Sounds($"{name}-step-1", $"{name}-step-2", $"{name}-step-3"), Impacts = Sounds($"{name}-hit-1", $"{name}-hit-2"),
            FootstepPrefab = puff, ImpactPrefab = puff,
        });
    }

    private static SurfaceSoundSet Sounds(params string[] clips) => new() { Clips = clips, ReferenceDistance = 5 };

    public override void Update(Time time)
    {
        if (Pressed(Key.U))
        {
            if (_stage is null) Open();
            else Close();
        }
        if (_stage is null) return;
        if (Pressed(Key.I)) Drop();
        if (Pressed(Key.H)) Shoot();
        if (Pressed(Key.O)) Freeze();
        Walk(time.Delta);
    }

    private void Open()
    {
        _stage = new Node("Surface stage") { Transform = { Position = Place } };
        _water = Paint(new(0.10f, 0.32f, 0.42f, 1), 0.1f, 0.08f);
        Material[] looks = [Paint(new(0.48f, 0.29f, 0.14f, 1), 0, 0.6f), Paint(new(0.55f, 0.57f, 0.60f, 1), 1, 0.35f), Paint(new(0.16f, 0.34f, 0.08f, 1), 0, 0.95f), _water];
        for (var index = 0; index < Names.Length; index++) Part($"{Names[index]} floor", looks[index], new(FloorAt(index).X, -0.1f, 0), new(Spacing - 0.1f, 0.2f, 4.4f), Names[index]);
        _walker = _stage.Add(new Node("Walker") { Components = new() { Character = new() { Keyboard = false, Radius = 0.3f, Height = 1.5f } } });
        _walker.Transform.Position = new(-Reach, 0.05f, 1.3f);
        _walker.Add(new Node("Body", Body, Paint(new(0.90f, 0.38f, 0.07f, 1), 0, 0.5f)) { Transform = { Position = new(0, 0.75f, 0) } });
        // Nodes built in code get their bodies as soon as they join the running scene.
        App.Spawn(_stage);
        var camera = Scene.MainCamera;
        _view = (camera.Position, camera.Yaw, camera.Pitch);
        camera.Position = Place + new Vector3(0, 6.2f, 7.6f);
        camera.LookAt(Place + new Vector3(0, 0, 0.1f));
        (_walked, _side) = (0, 1);
        Drop();
        Log.Info("Surface demo: Behaviour built four floors.");

        void Part(string name, Material material, Vector3 position, Vector3 size, string surface)
        {
            var node = _stage.Add(new Node(name, Cube, material));
            node.Components = node.Components! with { Body = new() { Surface = surface } };
            (node.Transform.Position, node.Transform.Scale) = (position, size);
        }
    }

    private void Close()
    {
        foreach (var node in _dropped) Scene.Root.Remove(node);
        _dropped.Clear();
        Scene.Root.Remove(_stage!);
        _stage = null;
        (Scene.MainCamera.Position, Scene.MainCamera.Yaw, Scene.MainCamera.Pitch) = _view;
    }

    private static Vector3 FloorAt(int index) => Place + new Vector3((index - 1.5f) * Spacing, 0, 0);

    private void Drop()
    {
        var (wood, steel) = (Paint(new(0.80f, 0.50f, 0.20f, 1), 0, 0.6f), Paint(new(0.75f, 0.77f, 0.80f, 1), 1, 0.25f));
        for (var index = 0; index < Names.Length; index++)
        {
            Throw(new Node("Crate", Cube, wood), new(-0.7f, 2.4f + index * 0.5f, -1), new() { Motion = BodyMotion.Dynamic, Mass = 4, Surface = "wood" }, 0.5f);
            Throw(new Node("Ball", Sphere, steel), new(0.7f, 2.9f + index * 0.5f, -0.9f), new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Mass = 6, Surface = "metal", AngularDamping = 3 }, 0.42f);

            void Throw(Node node, Vector3 offset, BodySettings body, float size)
            {
                node.Components = node.Components! with { Body = body };
                node.Transform.Position = FloorAt(index) + offset;
                node.Transform.Scale = new(size);
                _dropped.Add(App.Spawn(node));
            }
        }
    }

    /// <summary>What a weapon does: a ray finds the surface and one call plays the hit.</summary>
    private void Shoot()
    {
        var from = Scene.MainCamera.Position;
        var target = FloorAt(_shots++ % Names.Length) + new Vector3(0, 0, 0.4f);
        if (!App.Physics.Raycast(new Ray(from, Vector3.Normalize(target - from)), 40, out var hit)) return;
        App.Surfaces.Impact(hit, by: "bullet");
        Log.Info($"Surface demo: Behaviour shot {hit.Surface?.Tag ?? "nothing"}.");
    }

    /// <summary>Colliders keep the name; what it stands for changes while the scene runs.</summary>
    private void Freeze()
    {
        Define("water", "Ice", new(0.85f, 0.95f, 1, 1), new() { Friction = 0.02f });
        var ice = App.Surfaces.Types.Get("water")!;
        App.Surfaces.Types.Register("water", ice with { Footsteps = Sounds("ice-step-1", "ice-step-2"), Impacts = Sounds("ice-hit-1", "ice-hit-2") });
        _water.BaseColor = new(0.62f, 0.80f, 0.90f, 1);
        Log.Info("Surface demo: Behaviour froze the water.");
    }

    private void Walk(float seconds)
    {
        var x = _walker.Transform.Position.X;
        if (_side > 0 ? x > Reach : x < -Reach) _side = -_side;
        var moved = App.GetCharacter(_walker)!.Move(new(2.6f * _side, 0, 0), seconds);
        _walked += MathF.Abs(moved.X);
        if (_walked < Stride) return;
        _walked -= Stride;
        // A model with a walk clip needs no code here: its "footstep" animation events do the same.
        App.Surfaces.Footstep(_walker);
    }

    private void Note(SurfaceEffect effect)
    {
        if (!IsOpen) return;
        if (effect.Kind == SurfaceEffectKind.Footstep)
        {
            var step = $"steps on {effect.Surface!.Tag.ToLowerInvariant()}";
            if (step != LastStep) Log.Info($"Surface demo: the walker {step}, {effect.Clip}.");
            LastStep = step;
        }
        else if (effect.Kind == SurfaceEffectKind.Impact)
        {
            LastImpact = FormattableString.Invariant($"{effect.Other?.Tag} on {effect.Surface?.Tag}: {effect.Clip}");
            if (effect.Other is { Tag.Length: > 0 }) Log.Info(FormattableString.Invariant($"Surface demo: {effect.Other.Tag} hit {effect.Surface?.Tag} at {effect.Speed:0.0} m/s, {effect.Clip}."));
        }
    }
}
