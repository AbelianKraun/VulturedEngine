using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics;

/// <summary>A behaviour that reacts to a key once per press.</summary>
internal abstract class KeyScript : Behaviour
{
    private readonly HashSet<Key> _held = [];

    protected bool Pressed(Key key)
    {
        if (Input.Keyboards.Count > 0 && Input.Keyboards[0].IsKeyPressed(key)) return _held.Add(key);
        _held.Remove(key);
        return false;
    }
}

/// <summary>
/// Places the main camera over the island and adds a picture-in-picture view from a camera orbiting it. The full-window
/// view follows whichever camera is Main, so switching the main camera also switches what the window shows.
/// </summary>
internal sealed class SecondViewScript : Behaviour
{
    private readonly Camera _orbit = new() { FieldOfView = 0.9f, Far = 600 };
    private View _main = null!;

    public override void Start()
    {
        Scene.MainCamera.Position = new Vector3(0, 13.5f, 17.5f);
        Scene.MainCamera.Far = 600;
        Scene.MainCamera.LookAt(new Vector3(0, 0, -9));
        // The runtime already adds a full-window view when an authored camera renders to a monitor.
        _main = Scene.Views.Find(view => view.Target is null) ?? new View(Scene.MainCamera);
        _main.Order = 0;
        if (!Scene.Views.Contains(_main)) Scene.Views.Add(_main);
        Scene.Views.Add(new View(_orbit) { Viewport = new ViewportRect(0.66f, 0.04f, 0.31f, 0.31f), Order = 1 });
    }

    public override void Update(Time time)
    {
        _main.Camera = Scene.MainCamera;
        var angle = 2.2f + (float)time.Total * 0.25f;
        _orbit.Position = new Vector3(MathF.Sin(angle) * 30, 17, -9 + MathF.Cos(angle) * 30);
        _orbit.LookAt(new Vector3(0, 0.6f, -9));
    }
}

/// <summary>Drives the physical sky clock and lets the cloud cover breathe. T speeds the clock up, H jumps to dusk and back.</summary>
internal sealed class SkyClockScript : KeyScript
{
    private const double Afternoon = 16.8;
    private const double Dusk = 21.2;

    public override void Start() =>
        Scene.Rendering.TimeOfDay = new TimeOfDay { Date = new DateOnly(2026, 7, 10), Hour = Afternoon, Latitude = 41, Speed = 0.04 };

    public override void Update(Time time)
    {
        var clock = Scene.Rendering.TimeOfDay!;
        if (Pressed(Key.T)) clock.Speed = clock.Speed > 0.1 ? 0.04 : 0.6;
        if (Pressed(Key.H)) clock.Hour = clock.Hour is > 19 or < 5 ? Afternoon : Dusk;
        var t = (float)time.Total;
        Scene.Lighting = Scene.Lighting with { CloudCoverage = 0.38f + 0.18f * MathF.Sin(t * 0.5f), WindVelocity = new(6, 2) };
    }
}

/// <summary>Volumetric fog, SSR, GTAO, depth of field and a CRT custom pass, each toggled by a key.</summary>
internal sealed class EffectsScript : KeyScript
{
    private CustomPostPass _crt = null!;

    public override void Start()
    {
        var rendering = Scene.Rendering;
        rendering.Fog.Enabled = true;
        rendering.Fog.Density = 0.012f;
        rendering.Fog.HeightFalloff = 0.35f;
        rendering.Fog.SetVolumes([FogVolume.Box(new(0, 1, -5), new(9, 1.5f, 3), 0.03f)]);
        rendering.ScreenSpace.Reflections = true;
        rendering.ScreenSpace.AmbientOcclusion = true;
        rendering.PostProcessing.FocusDistance = 22;
        rendering.PostProcessing.Aperture = 2;
        _crt = App.CreateCustomPostPass(Path.Combine(AppContext.BaseDirectory, "Assets", "Shaders", "crt.glsl"),
            [new("strength", ShaderParameterType.Float)]);
        _crt.Parameters.SetFloat("strength", 0.21f);
        _crt.Enabled = false;
        rendering.CustomPostProcessing.Add(_crt);
    }

    public override void Update(Time time)
    {
        var rendering = Scene.Rendering;
        if (Pressed(Key.F)) rendering.Fog.Enabled = !rendering.Fog.Enabled;
        if (Pressed(Key.R)) rendering.ScreenSpace.Reflections = !rendering.ScreenSpace.Reflections;
        if (Pressed(Key.G)) rendering.ScreenSpace.AmbientOcclusion = !rendering.ScreenSpace.AmbientOcclusion;
        if (Pressed(Key.Z)) rendering.PostProcessing.DepthOfField = !rendering.PostProcessing.DepthOfField;
        if (Pressed(Key.X)) _crt.Enabled = !_crt.Enabled;
    }
}

/// <summary>Builds the island, then drops glowing bodies that each carry a point light. B drops another.</summary>
internal sealed class SpawnerScript : KeyScript
{
    private const int MaxBodies = 24;
    private readonly List<(Node Node, PhysicsBody? Body, Node Light)> _bodies = [];
    private PhysicsWorld? _world;
    private Mesh _sphere = null!, _cube = null!;

    public override void Start()
    {
        _sphere = App.Own(Mesh.Create(App.Graphics, MeshData.Sphere()));
        _cube = App.Own(Mesh.Create(App.Graphics, MeshData.Cube()));
        // Its top is at y = 0, where every station stands.
        var island = Scene.Root.Add(new Node("Island", _cube, App.CreateMaterial(new(0.46f, 0.42f, 0.34f, 1))));
        island.Transform.Position = new Vector3(0, -0.3f, -12);
        island.Transform.Scale = new Vector3(34, 0.6f, 36);
        island.MeshRenderer!.Material!.Roughness = 0.35f;
        var pillar = Scene.Root.Add(new Node("Pillar", _cube, App.CreateMaterial(new(0.2f, 0.24f, 0.3f, 1))));
        pillar.Transform.Position = new Vector3(-2.5f, 1.5f, -2);
        pillar.Transform.Scale = new Vector3(1.2f, 3, 1.2f);
        try
        {
            _world = App.Physics;
            _world.CreateStatic(new ColliderShape.Box(island.Transform.Scale), island.Transform.Position);
            _world.CreateStatic(new ColliderShape.Box(pillar.Transform.Scale), pillar.Transform.Position);
        }
        catch (PhysicsUnavailableException error)
        {
            Log.Warning($"Physics disabled. {error.Message}");
        }
        for (var i = 0; i < 6; i++)
        {
            var angle = i * MathF.Tau / 6;
            Spawn(new Vector3(MathF.Cos(angle) * 2.6f, 2.2f + i * 0.9f, MathF.Sin(angle) * 2.6f), i);
        }
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.B) && _bodies.Count < MaxBodies)
            Spawn(new Vector3(0.3f * (_bodies.Count % 5) - 0.6f, 6, 0.2f * (_bodies.Count % 3)), _bodies.Count);
        foreach (var (node, body, light) in _bodies)
        {
            if (body is null || body.IsDestroyed) continue;
            body.GetInterpolatedPose(_world!.Alpha, out var position, out var rotation);
            node.Transform.Position = position;
            node.Transform.Rotation = rotation;
            light.Transform.Position = position + new Vector3(0, 0.6f, 0);
        }
    }

    private void Spawn(Vector3 position, int index)
    {
        var color = SharedAssets.HueToRgb(index * 0.17f % 1);
        var sphere = index % 2 == 0;
        var material = App.CreateMaterial(new Vector4(color * 0.6f + new Vector3(0.1f), 1));
        material.Roughness = 0.3f;
        material.EmissiveColor = color * 0.8f;
        var size = sphere ? 0.7f : 0.6f;
        var node = Scene.Root.Add(new Node(sphere ? "Glowing sphere" : "Glowing crate", sphere ? _sphere : _cube, material));
        node.Transform.Position = position;
        node.Transform.Scale = new Vector3(size);
        var body = _world?.CreateDynamic(sphere ? new ColliderShape.Sphere(size / 2) : new ColliderShape.Box(new Vector3(size)), position,
            Quaternion.CreateFromYawPitchRoll(index * 0.7f, index * 0.3f, 0));
        _bodies.Add((node, body, Scene.CreatePointLight("Body light", position, new() { Color = color * 5, Range = 4.5f })));
    }
}

/// <summary>Starts clear with a Gerstner ocean around the island, then brings in rain. 1-4 pick the weather, Q cycles the ocean preset.</summary>
internal sealed class WeatherOceanScript : KeyScript
{
    private bool _rainStarted;

    public override void Start()
    {
        Scene.Weather = new WeatherSystem(WeatherPreset.Clear, seed: 7);
        var ocean = Scene.Root.Add(new Node("Ocean")
        {
            Components = new()
            {
                Water = new WaterSettings
                {
                    Shape = WaterShape.Infinite, Size = new(64, 64), Waves = WaterWaves.Ocean, Preset = WaterPreset.Gerstner, WindSpeed = 9,
                    // Crests wash over the deck, where they would lift the light crates and lamps of the other stations.
                    Buoyancy = false,
                },
            },
        });
        ocean.Transform.Position = new(0, -0.4f, 0);
    }

    public override void Update(Time time)
    {
        var weather = Scene.Weather!;
        if (!_rainStarted && time.Total > 2)
        {
            weather.SetPreset(WeatherPreset.Rain, transitionSeconds: 2);
            _rainStarted = true;
        }
        if (Pressed(Key.Number1)) weather.SetPreset(WeatherPreset.Clear);
        if (Pressed(Key.Number2)) weather.SetPreset(WeatherPreset.Rain);
        if (Pressed(Key.Number3)) weather.SetPreset(WeatherPreset.Snow);
        if (Pressed(Key.Number4)) weather.SetPreset(WeatherPreset.Storm);
        if (Pressed(Key.Q) && App.GetWater(Scene.Root.Find("Ocean")!) is { } ocean)
            ocean.Settings = ocean.Settings with { Preset = (WaterPreset)(((int)ocean.Settings.Preset + 1) % Enum.GetValues<WaterPreset>().Length) };
    }
}

/// <summary>
/// Lights and cameras as nodes with components: creates a point, a spot and an area light around its node and an overhead
/// camera above the island, then moves and recolours the lights through their nodes and <c>App.GetLight</c>. C moves the
/// Main flag from one Camera component to the other, L switches the lamp off and on.
/// </summary>
internal sealed class LightsAndCamerasScript : KeyScript
{
    private Node _lamp = null!;
    private Node _spot = null!;
    private Node _target = null!;
    private Node _overhead = null!;
    private Vector3 _origin;

    public override void Start()
    {
        _origin = Node.Transform.Position;
        _lamp = Scene.CreatePointLight("Lamp", _origin + new Vector3(0, 1.4f, 2.2f),
            new PointLightSettings { Color = new(1, 0.55f, 0.25f), Intensity = 7, Range = 6, CastShadows = true });
        _spot = Scene.CreateSpotLight("Spot", _origin + new Vector3(2.8f, 3.6f, 1.8f), new Vector3(-0.3f, -1, -0.8f),
            new SpotLightSettings { Color = new(0.45f, 0.7f, 1), Intensity = 45, Range = 9, InnerAngle = 0.22f, OuterAngle = 0.36f });
        Scene.CreateAreaLight("Panel", _origin + new Vector3(-3.2f, 1.1f, 0.6f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2),
            new AreaLightSettings { Color = new(1, 0.3f, 0.6f), Intensity = 6, Range = 8, Size = new(1.4f, 0.7f) });
        _overhead = Scene.CreateCamera("Overhead camera", new Vector3(0, 44, 2), new Vector3(0, 0, -12), new CameraSettings { FieldOfView = 0.9f, Far = 600 });
        _target = Scene.Root.Find("Target")!;
    }

    public override void Update(Time time)
    {
        var t = (float)time.Total;
        // Moving the node moves the light; App.GetLight changes the colour and intensity stored in its component.
        _lamp.Transform.Position = _origin + new Vector3(2.2f * MathF.Sin(t * 0.8f), 1.4f, 2.2f * MathF.Cos(t * 0.8f));
        App.GetLight(_lamp)!.Color = SharedAssets.HueToRgb(t * 0.08f % 1) * 0.6f + new Vector3(0.4f);
        // Rotating the node aims the light: it shines along the node's local -Z.
        _target.Transform.Position = _origin + new Vector3(2.4f * MathF.Cos(t * 0.5f), 0.2f, -1.2f + MathF.Sin(t * 0.5f));
        _spot.LookAt(_target.Transform.Position);

        if (Pressed(Key.L)) _lamp.Visible = !_lamp.Visible;
        if (Pressed(Key.C)) SwitchMainCamera();
    }

    /// <summary>The main camera is the first node whose Camera has Main set: move the flag between it and the overhead camera.</summary>
    private void SwitchMainCamera()
    {
        var current = Scene.MainCameraNode!;
        var next = current == _overhead ? Scene.Root.Find("Main Camera")! : _overhead;
        current.Components = current.Components! with { Camera = current.Components.Camera! with { Main = false } };
        next.Components = next.Components! with { Camera = next.Components.Camera! with { Main = true } };
    }
}

internal enum BladeStyle { Slats, Paddles }

/// <summary>
/// A pinwheel whose look comes from its fields. In a project, the inspector shows them on every node that uses the script;
/// here the scene saves them with <c>Node.SetBehaviourField</c>. Either way they are set before Start reads them.
/// </summary>
internal sealed class Pinwheel : Behaviour
{
    [Header("Look"), Color] public Vector3 Tint = new(0.95f, 0.75f, 0.15f);
    [Range(0.5, 3), Tooltip("Metres from the ground to the hub.")] public float Height = 1.4f;
    [Range(2, 12)] public int Blades = 4;
    public BladeStyle Style = BladeStyle.Slats;
    [Header("Motion"), Tooltip("Degrees per second.")] public float Speed = 90;
    [Tooltip("The hub turns towards this node.")] public Node? Facing = null;

    private Node _wheel = null!;

    public override void Start()
    {
        var cube = App.CreateMesh(MeshData.Cube(1));
        Part(Node, "Post", new(0, Height / 2, 0), new(0.1f, Height, 0.1f), new(0.35f, 0.36f, 0.4f, 1));
        var hub = Node.Add(new Node("Hub"));
        hub.Transform.Position = new(0, Height, 0);
        if (Facing is not null) hub.Transform.Rotation = Transform.LookRotation(Node.Transform.Position - Facing.Transform.Position);
        _wheel = hub.Add(new Node("Wheel"));
        _wheel.Transform.Position = new(0, 0, 0.12f);
        var size = Style == BladeStyle.Paddles ? new Vector3(0.34f, 0.34f, 0.05f) : new Vector3(0.14f, 0.75f, 0.05f);
        for (var i = 0; i < Blades; i++)
        {
            var arm = _wheel.Add(new Node($"Blade {i + 1}"));
            arm.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, i * MathF.Tau / Blades);
            Part(arm, "Slat", new(0, 0.45f, 0), size, new(Tint, 1));
        }

        void Part(Node parent, string name, Vector3 position, Vector3 scale, Vector4 color)
        {
            var part = parent.Add(new Node(name, cube, App.CreateMaterial(color)));
            part.Transform.Position = position;
            part.Transform.Scale = scale;
        }
    }

    public override void Update(Time time) =>
        _wheel.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, float.DegreesToRadians(Speed) * (float)time.Total);
}

/// <summary>
/// Builds three meshes with <c>App.CreateMesh</c> around its node and edits them every frame: positions only (wave grid),
/// new triangles (ribbon) and a rare topology change on a static mesh followed by <c>App.RebuildMeshCollider</c> (bowl).
/// M switches the bowl between round and octagonal, U saves the wave grid as a .glb.
/// </summary>
internal sealed class RuntimeMeshScript : KeyScript
{
    private const int GridCells = 48;
    private const float GridSize = 4.4f;
    private const float RibbonStepsPerSecond = 24;
    private const int RibbonSteps = 200;

    private Mesh _grid = null!;
    private Vertex[] _gridVertices = null!;
    private Mesh _ribbon = null!;
    private Mesh _bowl = null!;
    private Node _bowlNode = null!;
    private int _ribbonStep;

    public int RibbonTriangles => (int)_ribbon.IndexCount / 3;
    public bool Octagonal { get; private set; }
    public string? Saved { get; private set; }

    public override void Start()
    {
        var origin = Node.Transform.Position;
        // Edited every frame: the dynamic path gives each frame in flight its own copy.
        var grid = Grid();
        _gridVertices = [.. grid.Vertices];
        _grid = App.CreateMesh(grid, MeshUsage.Dynamic);
        var water = App.CreateMaterial(new Vector4(0.18f, 0.5f, 0.62f, 1));
        water.Roughness = 0.25f;
        Scene.Root.Add(new Node("Wave grid", _grid, water)).Transform.Position = origin + new Vector3(-3.5f, 0.45f, -1.6f);

        // Grows from nothing; the GPU copies double when it outgrows them.
        _ribbon = App.CreateMesh(new MeshData(), MeshUsage.Dynamic);
        Scene.Root.Add(new Node("Growing ribbon", _ribbon, App.CreateMaterial(new Vector4(0.9f, 0.45f, 0.2f, 1))))
            .Transform.Position = origin + new Vector3(3.4f, 0, -1.4f);

        // Changes only on request: uploaded once, and again after each change.
        _bowl = App.CreateMesh(Bowl(octagonal: false));
        _bowlNode = Scene.Root.Find("Bowl")!;
        App.GetMeshRenderer(_bowlNode)!.Mesh = _bowl;
        App.RebuildMeshCollider(_bowlNode);
    }

    public override void Update(Time time)
    {
        var t = (float)time.Total;
        Wave(t);
        Grow((int)(t * RibbonStepsPerSecond) % (RibbonSteps + 1));
        if (Pressed(Key.M))
        {
            Octagonal = !Octagonal;
            var bowl = Bowl(Octagonal);
            _bowl.SetGeometry(bowl.Vertices.ToArray(), bowl.Indices.ToArray());
            App.RebuildMeshCollider(_bowlNode);
        }
        if (Pressed(Key.U)) Saved = App.SaveMeshAsset(_grid, "Generated/wave-grid.glb");
    }

    private void Wave(float t)
    {
        var heights = _gridVertices.AsSpan();
        for (var i = 0; i < heights.Length; i++)
        {
            var p = heights[i].Position;
            var y = 0.16f * MathF.Sin(1.4f * p.X + 1.9f * t) + 0.12f * MathF.Sin(1.9f * p.Z - 1.3f * t)
                + 0.05f * MathF.Sin(3.1f * (p.X + p.Z) + 2.7f * t);
            heights[i] = heights[i] with { Position = p with { Y = y } };
        }
        _grid.SetVertices(_gridVertices);
        _grid.RecalculateNormals();
    }

    /// <summary>Adds ribbon quads up to <paramref name="target"/>, or starts over when the count wrapped.</summary>
    private void Grow(int target)
    {
        if (target < _ribbonStep)
        {
            _ribbon.SetGeometry([], []);
            _ribbonStep = 0;
        }
        if (target == _ribbonStep) return;
        _ribbon.Edit(data =>
        {
            for (; _ribbonStep < target; _ribbonStep++)
            {
                if (data.Vertices.Count == 0) AddEdge(data, 0);
                AddEdge(data, _ribbonStep + 1);
                var first = (uint)data.Vertices.Count - 4;
                var (inner, outer, nextInner, nextOuter) = (first, first + 1, first + 2, first + 3);
                data.Indices.AddRange([inner, nextInner, outer, outer, nextInner, nextOuter]);
            }
            data.ComputeNormals();
        });
    }

    private static void AddEdge(MeshData data, int step)
    {
        var angle = step * 0.21f;
        var height = 0.05f + step * 0.011f;
        var direction = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
        var tangent = new Vector4(-direction.Z, 0, direction.X, 1);
        var v = step / 8f;
        data.Vertices.Add(new Vertex(direction * 0.35f + Vector3.UnitY * height, Vector3.UnitY, new Vector2(0, v), tangent));
        data.Vertices.Add(new Vertex(direction * 0.8f + Vector3.UnitY * (height + 0.04f), Vector3.UnitY, new Vector2(1, v), tangent));
    }

    private static MeshData Grid()
    {
        var data = new MeshData();
        const uint row = GridCells + 1;
        for (var j = 0; j <= GridCells; j++)
        for (var i = 0; i <= GridCells; i++)
        {
            var uv = new Vector2(i, j) / GridCells;
            var position = new Vector3((uv.X - 0.5f) * GridSize, 0, (uv.Y - 0.5f) * GridSize);
            data.Vertices.Add(new Vertex(position, Vector3.UnitY, uv * 4, new Vector4(1, 0, 0, 1)));
        }
        for (uint j = 0; j < GridCells; j++)
        for (uint i = 0; i < GridCells; i++)
        {
            var a = j * row + i;
            data.Indices.AddRange([a, a + row, a + 1, a + 1, a + row, a + row + 1]);
        }
        return data;
    }

    /// <summary>A paraboloid bowl opening upwards, round or octagonal: the two have different vertex and triangle counts.</summary>
    private static MeshData Bowl(bool octagonal)
    {
        const float radius = 1.5f;
        var segments = octagonal ? 8 : 40;
        var rings = octagonal ? 6 : 14;
        var data = new MeshData();
        for (var ring = 0; ring <= rings; ring++)
        {
            var r = radius * ring / rings;
            var level = (float)ring / rings;
            var y = 0.6f * level * level;
            for (var segment = 0; segment <= segments; segment++)
            {
                var angle = segment * MathF.Tau / segments;
                var direction = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
                data.Vertices.Add(new Vertex(direction * r + Vector3.UnitY * y, Vector3.UnitY,
                    new Vector2((float)segment / segments, (float)ring / rings), new Vector4(-direction.Z, 0, direction.X, 1)));
            }
        }
        var stride = (uint)segments + 1;
        for (uint ring = 0; ring < rings; ring++)
        for (uint segment = 0; segment < segments; segment++)
        {
            var a = ring * stride + segment;
            // The innermost ring meets at the centre, where the first triangle of each quad has no area.
            if (ring > 0) data.Indices.AddRange([a, a + 1, a + stride]);
            data.Indices.AddRange([a + 1, a + stride + 1, a + stride]);
        }
        data.ComputeNormals();
        return data;
    }
}

/// <summary>
/// Drives the authored components through <c>App</c>: wind on the cloth and soft body, K toggles the filtered ball's
/// collision layer, E splashes the river, V switches the wind and P pauses the glTF animator.
/// </summary>
internal sealed class ComponentControls : KeyScript
{
    public static readonly Vector3 BallStart = new(0.9f, 2.7f, 0.8f);

    public override void Start()
    {
        App.SoftPhysics.Wind = new Vector3(0.7f, 0, 1.8f);
        // Simulated surfaces replace the mesh of the node's own Mesh Renderer instead of adding a child node.
        foreach (var (name, surface) in new[] { ("Flag", SimulatedSurface.Cloth), ("Jelly", SimulatedSurface.SoftBody) })
        {
            var node = Scene.Root.Find(name)!;
            if (App.GetMeshRenderer(node)?.DrivenBy != surface || node.Children.Count != 0)
                throw new InvalidOperationException($"'{name}' does not draw its {surface} through its own Mesh Renderer.");
        }
    }

    public override void Update(Time time)
    {
        var origin = Node.Transform.Position;
        if (Pressed(Key.K))
        {
            var physics = App.Physics;
            physics.SetLayerCollision(0, 1, !physics.CanLayersCollide(0, 1));
            if (App.GetBody(Scene.Root.Find("Filtered ball")!) is { } ball)
            {
                ball.SetPose(origin + BallStart, Quaternion.Identity);
                ball.LinearVelocity = Vector3.Zero;
            }
        }
        if (Pressed(Key.E)) App.GetWater(Scene.Root.Find("River")!)?.Splash(origin + new Vector3(0.3f, 0, 2.35f), 1, 5);
        if (Pressed(Key.V)) App.SoftPhysics.Wind = App.SoftPhysics.Wind == Vector3.Zero ? new(0.7f, 0, 1.8f) : Vector3.Zero;
        if (Pressed(Key.P) && App.GetAnimator(Scene.Root.Find("Animator")!) is { } animator) animator.Playing = !animator.Playing;
    }
}

/// <summary>Loads, adds and unloads scenes through <c>App.Scenes</c>: 5 replaces with Blue, 6 with Amber (async), 7 adds Accent, 8 unloads it.</summary>
internal sealed class SceneKeys : KeyScript
{
    public string Status => App.Scenes.Loading is { } name ? $"Loading {name}…" : string.Join(" + ", App.Scenes.Loaded);

    public override void Update(Time time)
    {
        if (Pressed(Key.Number5)) _ = App.Scenes.Load("Blue");
        if (Pressed(Key.Number6)) _ = App.Scenes.LoadAsync("Amber");
        if (Pressed(Key.Number7)) _ = App.Scenes.LoadAsync("Accent", SceneLoadMode.Additive);
        if (Pressed(Key.Number8)) _ = App.Scenes.Unload("Accent");
    }
}

/// <summary>Walks its rover back and forth between two points on the baked navmesh.</summary>
internal sealed class BakedPatrol : KeyScript
{
    private NavAgent _agent = null!;
    private Vector3 _start;
    private Vector3 _end;

    public override void Start()
    {
        _agent = App.Navigation.AddAgent(Node);
        _agent.Speed = 1.85f;
        _agent.TurnSpeed = 20;
    }

    public void Patrol(Vector3 start, Vector3 end)
    {
        _start = start;
        _end = end;
        _agent.Destination = end;
    }

    public override void Update(Time time)
    {
        if (_agent.Destination is { } destination && Vector3.DistanceSquared(Node.WorldMatrix.Translation, destination) < 0.12f)
            _agent.Destination = destination == _end ? _start : _end;
    }

    public override void Stop() => App.Navigation.RemoveAgent(Node);
}

/// <summary>O switches baked occlusion culling, N the navmesh overlay.</summary>
internal sealed class BakedOcclusionControls : KeyScript
{
    public override void Update(Time time)
    {
        if (Pressed(Key.O)) Scene.Baking = Scene.Baking with { OcclusionEnabled = !Scene.Baking.OcclusionEnabled };
        if (Pressed(Key.N)) Scene.Baking = Scene.Baking with { ShowNavigation = !Scene.Baking.ShowNavigation };
    }
}

/// <summary>I switches the baked lightmaps.</summary>
internal sealed class BakedLightmapControls : KeyScript
{
    public override void Update(Time time)
    {
        if (Pressed(Key.I)) Scene.Baking = Scene.Baking with { LightmapsEnabled = !Scene.Baking.LightmapsEnabled };
    }
}

/// <summary>Draws the two key hint lines with <see cref="AppServices.Canvas"/> from the state the other scripts changed.</summary>
internal sealed class HintScript : Behaviour
{
    public override void Update(Time time)
    {
        var rendering = Scene.Rendering;
        static string On(bool value) => value ? "ON" : "OFF";
        var crt = rendering.CustomPostProcessing.Count > 0 && rendering.CustomPostProcessing[0].Enabled;
        var ocean = Scene.Root.Find("Ocean") is { } node ? App.GetWater(node)?.Settings.Preset : null;
        var meshes = App.GetBehaviour<RuntimeMeshScript>(Scene.Root.Find("Runtime meshes")!);
        var scenes = App.GetBehaviour<SceneKeys>(Scene.Root.Find("Scene controls")!);
        var saves = App.GetBehaviour<SaveStation>(Scene.Root.Find("Save games")!);
        var lamp = Scene.Root.Find("Lamp")?.Visible == true;
        Draw($"F  Fog {On(rendering.Fog.Enabled)}   R  SSR {On(rendering.ScreenSpace.Reflections)}   " +
            $"G  GTAO {On(rendering.ScreenSpace.AmbientOcclusion)}   Z  DOF {On(rendering.PostProcessing.DepthOfField)}   X  CRT {On(crt)}   " +
            $"T  Clock speed   H  Dusk   J  Hit crates   9  Save   0  Load {saves?.Status}   Y  Time x{App.Time.Scale}   B  Drop body   1-4  {Scene.Weather?.Preset}   Q  {ocean}", 1);
        Draw($"C  {Scene.MainCameraNode?.Name}   L  Lamp {On(lamp)}   M  {(meshes?.Octagonal == true ? "Octagonal" : "Round")} bowl, ribbon {meshes?.RibbonTriangles}   " +
            $"U  {meshes?.Saved ?? "Save grid"}   K  Ball layer   E  Ripple   V  Wind   P  Animator   5-8  {scenes?.Status}   " +
            $"N  Navmesh   I  Lightmap   O  PVS {Scene.OcclusionCulled} culled", 0);
    }

    /// <summary>Draws <paramref name="text"/> on the given line, counted up from the bottom of the window.</summary>
    private void Draw(string text, int line)
    {
        var canvas = App.Canvas;
        var size = canvas.MeasureText(text, 15);
        var position = new Vector2(18, canvas.Size.Y - 16 - (line + 1) * (size.Y + 12) + 12);
        canvas.DrawRect(position - new Vector2(8, 5), size + new Vector2(16, 10), new(0.035f, 0.055f, 0.08f, 0.88f));
        canvas.DrawText(text, position, 15, new(0.95f, 0.98f, 1, 1));
    }
}
