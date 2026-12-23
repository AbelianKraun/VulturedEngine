using System.Globalization;
using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// The probe gallery behind the overview: two closed rooms joined by a doorway, each with a Reflection probe, a chrome
/// ball and a satin floor. <see cref="ReflectionProbeDemo"/> builds it and owns its keys.
/// </summary>
internal sealed partial class ReflectionsScene
{
    private ReflectionProbeDemo _gallery = null!;

    private void AddProbeGallery() =>
        _gallery = _runtime.App.AddBehaviour<ReflectionProbeDemo>(Scene.Root.Add(new Node("Probe gallery")
        {
            Transform = { Position = new(0, 0, 44) },
        }));
}

/// <summary>
/// Reflection probes from script. X enters and leaves the gallery, J switches the box projection of both probes, K hides
/// them so that the closed rooms reflect the sky again, L paints the red wall green and captures the warm room anew, and N
/// makes the warm room's probe realtime while its lamp moves.
/// </summary>
internal sealed class ReflectionProbeDemo : KeyScript
{
    private const float Height = 3.6f;

    private ReflectionProbe _warm = null!, _cool = null!;
    private Mesh _cube = null!, _sphere = null!;
    private Material _accent = null!;
    private Node _lamp = null!;
    private (Vector3 Position, Vector3 Target) _before;
    private (bool Screen, bool Rays) _effects;
    private float _seconds;
    private int _captures;

    /// <summary>Whether the main camera is in the gallery.</summary>
    public bool IsShown { get; private set; }

    public string Status { get; private set; } = "";

    public override void Start()
    {
        Build();
        // Each box is the inside of its room: reflections meet the walls where they stand. The rooms share the doorway.
        _warm = Probe("Warm room probe", new(-3, 1.5f, 0), new(6, Height, 8), new(-3, Height / 2, 0));
        _cool = Probe("Cool room probe", new(3, 1.5f, 0), new(6, Height, 8), new(3, Height / 2, 0));
    }

    private ReflectionProbe Probe(string name, Vector3 at, Vector3 size, Vector3 center)
    {
        var node = Scene.CreateReflectionProbe(name, Node.Transform.Position + at, new()
        {
            Size = size, Offset = center - at, BlendDistance = 0.8f, BoxProjection = true, Resolution = 256,
        });
        return App.GetReflectionProbe(node)!;
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.X)) Show(!IsShown);
        if (!IsShown) return;
        if (Pressed(Key.J))
        {
            foreach (var probe in (ReflectionProbe[])[_warm, _cool])
                probe.Settings = probe.Settings with { BoxProjection = !probe.Settings.BoxProjection };
            Log.Info($"Reflection probe demo: Behaviour set box projection to {_warm.Settings.BoxProjection}.");
        }
        if (Pressed(Key.K))
        {
            _warm.Node.Visible = _cool.Node.Visible = !_warm.Node.Visible;
            Log.Info($"Reflection probe demo: Behaviour {(_warm.Node.Visible ? "showed" : "hid")} the probes.");
        }
        if (Pressed(Key.L))
        {
            _accent.BaseColor = _accent.BaseColor.X > 0.5f ? new(0.08f, 0.55f, 0.16f, 1) : new(0.75f, 0.07f, 0.05f, 1);
            _warm.Capture();
            _captures = _warm.CaptureCount;
        }
        if (_captures > 0 && _warm.CaptureCount > _captures)
        {
            _captures = 0;
            Log.Info("Reflection probe demo: Behaviour captured the warm room again.");
        }
        if (Pressed(Key.N))
        {
            var realtime = _warm.Settings.Mode != ReflectionProbeMode.Realtime;
            _warm.Settings = _warm.Settings with { Mode = realtime ? ReflectionProbeMode.Realtime : ReflectionProbeMode.Baked };
            Log.Info($"Reflection probe demo: Behaviour made the warm room's probe {_warm.Settings.Mode}.");
        }
        if (_warm.Settings.Mode == ReflectionProbeMode.Realtime)
        {
            _seconds += time.Delta;
            _lamp.Transform.Position = new(-3 + 1.6f * MathF.Sin(_seconds * 1.4f), 2.9f, -1.5f);
        }

        var weights = string.Join("    ", App.GetReflectionProbes(Scene.MainCamera.Position).Select(entry =>
            string.Create(CultureInfo.InvariantCulture, $"{entry.Probe.Node.Name} {entry.Weight:F2}")));
        Status = $"At the camera: {(weights.Length == 0 ? "sky" : weights)}    pictures of the warm room: {_warm.CaptureCount}";
    }

    /// <summary>Puts the camera in the gallery, where only the probes reflect, or back where it was.</summary>
    public void Show(bool enter)
    {
        IsShown = enter;
        var camera = Scene.MainCamera;
        var (screen, rays) = (Scene.Rendering.ScreenSpace, Scene.Rendering.RayTracing);
        if (enter)
        {
            _before = (camera.Position, camera.Position + camera.Forward);
            _effects = (screen.Reflections, rays.Reflections);
            // Both would cover the probes wherever they find something.
            screen.Reflections = rays.Reflections = false;
            camera.Position = At(new(-3.4f, 2.0f, 3.7f));
            camera.LookAt(At(new(-1.9f, 0.95f, -1.6f)));
        }
        else
        {
            (screen.Reflections, rays.Reflections) = _effects;
            camera.Position = _before.Position;
            camera.LookAt(_before.Target);
        }
        Log.Info($"Reflection probe demo: {(enter ? "in the gallery" : "back outside")}.");
    }

    public override void Stop()
    {
        _cube.Dispose();
        _sphere.Dispose();
    }

    private Vector3 At(Vector3 local) => Vector3.Transform(local, Node.WorldMatrix);

    private void Build()
    {
        _cube = Mesh.Create(App.Graphics, MeshData.Cube());
        _sphere = Mesh.Create(App.Graphics, MeshData.Sphere());
        var plaster = Paint(new(0.74f, 0.71f, 0.65f, 1));
        var slate = Paint(new(0.10f, 0.22f, 0.42f, 1));
        var ink = Paint(new(0.05f, 0.05f, 0.06f, 1));
        _accent = Paint(new(0.75f, 0.07f, 0.05f, 1));
        var satin = Paint(new(0.30f, 0.29f, 0.28f, 1), roughness: 0.24f, metallic: 0.6f);
        var chrome = Paint(new(0.95f, 0.95f, 0.95f, 1), roughness: 0.03f, metallic: 1);
        var brushed = Paint(new(0.95f, 0.68f, 0.32f, 1), roughness: 0.38f, metallic: 1);

        Block("Floor", satin, new(0, -0.1f, 0), new(12.4f, 0.2f, 8.4f));
        Block("Ceiling", plaster, new(0, Height + 0.1f, 0), new(12.4f, 0.2f, 8.4f));
        Block("Red wall", _accent, new(-6.1f, Height / 2, 0), new(0.2f, Height, 8));
        Block("Blue wall", slate, new(6.1f, Height / 2, 0), new(0.2f, Height, 8));
        foreach (var side in (float[])[-1, 1])
        {
            Block("Long wall", plaster, new(-3, Height / 2, side * 4.1f), new(6, Height, 0.2f));
            Block("Long wall", slate, new(3, Height / 2, side * 4.1f), new(6, Height, 0.2f));
            // The partition leaves a doorway 2.4 m wide.
            Block("Partition", plaster, new(0, Height / 2, side * 2.6f), new(0.16f, Height, 2.8f));
            // Black pillars along the walls make the reflected perspective easy to read.
            for (var i = 0; i < 4; i++)
                Block("Pillar", ink, new(-5.1f + i * 1.4f, Height / 2, side * 3.95f), new(0.16f, Height, 0.12f));
        }
        Glow("Warm window", new(1f, 0.62f, 0.28f), new(-3, 2.0f, -3.97f), new(1.1f, 1.7f, 0.04f));
        Glow("Cool window", new(0.3f, 0.6f, 1f), new(3, 2.0f, -3.97f), new(2.6f, 0.5f, 0.04f));

        foreach (var (material, x, z, size) in ((Material, float, float, float)[])
                 [(chrome, -2.2f, -1.4f, 1.7f), (brushed, -4.2f, -1.9f, 1.1f), (chrome, 2.4f, -1.2f, 1.4f)])
            Node.Add(new Node("Ball", _sphere, material) { Transform = { Position = new(x, size / 2, z), Scale = new(size) } });

        _lamp = Lamp("Warm lamp", new(1, 0.80f, 0.55f), new(-3, 2.9f, 0.4f));
        Lamp("Cool lamp", new(0.55f, 0.75f, 1), new(3, 2.9f, 0.4f));
    }

    private Node Lamp(string name, Vector3 color, Vector3 position) => Node.Add(new Node(name)
    {
        Components = new() { PointLight = new() { Color = color, Intensity = 9, Range = 7 } },
        Transform = { Position = position },
    });

    private void Glow(string name, Vector3 color, Vector3 position, Vector3 size)
    {
        var material = Paint(new(0, 0, 0, 1));
        material.EmissiveColor = color * 5;
        Block(name, material, position, size);
    }

    private Material Paint(Vector4 color, float roughness = 0.8f, float metallic = 0)
    {
        var material = App.CreateMaterial(color);
        (material.Roughness, material.Metallic) = (roughness, metallic);
        return material;
    }

    private void Block(string name, Material material, Vector3 position, Vector3 size) =>
        Node.Add(new Node(name, _cube, material) { Transform = { Position = position, Scale = size } });
}
