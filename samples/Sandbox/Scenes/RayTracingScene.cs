using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class RayTracingScene : DemoScene
{
    private Node _sphere = null!;
    private Node _cube = null!;
    private Mesh _deformingMesh = null!;
    private Vertex[] _rest = [];
    private Vertex[] _deformed = [];

    public override string Name => "raytracing";
    public override string Description => "Stanza con pareti colorate, finestra, pavimento lucido e oggetti in movimento.";
    public override bool FreeCamera => Options.Frames is null;

    protected override void OnLoad()
    {
        Scene.Rendering.RayTracing.Shadows = true;
        Scene.Rendering.RayTracing.DiffuseGlobalIllumination = true;
        Scene.Rendering.RayTracing.Reflections = true;
        Scene.Rendering.RayTracing.Probes = new ProbeGrid(new(-2.7f, 0.42f, -4.1f), 0.9f, 7, 4, 7);
        Scene.Rendering.ScreenSpace.Reflections = true;
        SetSun(Vector3.Normalize(new(-0.65f, -0.75f, -0.55f)), new(4.5f, 4.1f, 3.5f));
        Scene.Lighting = new Lighting(new(0.13f, 0.19f, 0.32f), new(0.19f, 0.20f, 0.23f), new(0.04f))
        {
            CloudCoverage = 0,
            ShadowDistance = 25,
        };
        Scene.CreatePointLight("Point light", new(0.7f, 3.0f, -1.6f), new() { Color = new(18f, 14f, 10f), Range = 8, CastShadows = true });

        var plaster = Paint(new(0.70f, 0.68f, 0.62f, 1), roughness: 0.86f);
        var red = Paint(new(0.68f, 0.055f, 0.045f, 1), roughness: 0.9f);
        var green = Paint(new(0.07f, 0.51f, 0.19f, 1), roughness: 0.9f);
        var floor = Paint(new(0.39f, 0.42f, 0.47f, 1), metallic: 0.51f, roughness: 0.12f);
        Add("Glossy floor", Shared.Cube, floor, new(0, -0.1f, -1.5f), new(6.2f, 0.2f, 6.2f));
        Add("Ceiling", Shared.Cube, plaster, new(0, 3.7f, -1.5f), new(6.2f, 0.2f, 6.2f));
        Add("Back wall", Shared.Cube, plaster, new(0, 1.8f, -4.5f), new(6.2f, 3.6f, 0.2f));
        Add("Red wall", Shared.Cube, red, new(-3, 1.8f, -1.5f), new(0.2f, 3.6f, 6.2f));

        // Four pieces leave a real opening across y=[1.6, 3.15], z=[-2.7, -0.3].
        Add("Window sill wall", Shared.Cube, green, new(3, 0.8f, -1.5f), new(0.2f, 1.6f, 6.2f));
        Add("Window lintel", Shared.Cube, green, new(3, 3.375f, -1.5f), new(0.2f, 0.45f, 6.2f));
        Add("Window rear jamb", Shared.Cube, green, new(3, 2.375f, -3.65f), new(0.2f, 1.55f, 1.9f));
        Add("Window front jamb", Shared.Cube, green, new(3, 2.375f, 0.65f), new(0.2f, 1.55f, 1.9f));
        Add("Window mullion", Shared.Cube, plaster, new(3, 2.375f, -1.5f), new(0.12f, 1.55f, 0.065f));

        Add("Plinth", Shared.Cube, plaster, new(0.9f, 0.65f, -2.6f), new(1.0f, 1.3f, 1.0f));
        _sphere = Add("Moving sphere", Shared.Sphere, Paint(new(0.82f, 0.62f, 0.26f, 1), 0.9f, 0.19f),
            new(-1.0f, 0.66f, -1.6f), new(1.3f));
        var mesh = MeshData.Cube();
        _rest = mesh.Vertices.ToArray();
        _deformed = new Vertex[_rest.Length];
        _deformingMesh = Own(Mesh.CreateEditable(Device, mesh, MeshUsage.Dynamic));
        _cube = Add("Rotating and deforming cube", _deformingMesh, Paint(new(0.14f, 0.32f, 0.62f, 1), 0.2f, 0.25f),
            new(0.9f, 1.66f, -2.6f), new(0.66f));

        PlaceCamera(new(0.18f, 1.75f, 4.4f), new(0, 1.62f, -1.8f));
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.B) Scene.Rendering.RayTracing.Shadows = !Scene.Rendering.RayTracing.Shadows;
        if (key == Key.R) Scene.Rendering.RayTracing.Reflections = !Scene.Rendering.RayTracing.Reflections;
        if (key == Key.G) Scene.Rendering.RayTracing.DiffuseGlobalIllumination = !Scene.Rendering.RayTracing.DiffuseGlobalIllumination;
        if (key == Key.P) Scene.Rendering.RayTracing.DebugProbes = !Scene.Rendering.RayTracing.DebugProbes;
    }

    public override void Update(float deltaSeconds)
    {
        var t = (float)Time.Total;
        _sphere.Transform.Position = new(-1.1f + 0.52f * MathF.Sin(t * 0.95f), 0.65f + 0.15f * MathF.Sin(t * 2f), -1.7f);
        _cube.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(t * 0.8f, 0.13f, 0.12f);
        var stretch = new Vector3(1, 1 + 0.19f * MathF.Sin(t * 2.4f), 1);
        for (var i = 0; i < _rest.Length; i++)
        {
            var vertex = _rest[i];
            _deformed[i] = vertex with { Position = vertex.Position * stretch };
        }
        _deformingMesh.SetVertices(_deformed);
        var ray = Scene.Rendering.RayTracing;
        var shadows = Renderer.SupportsRayQuery && ray.Shadows ? "ON" : "OFF";
        var gi = Renderer.SupportsRayMaterials && ray.DiffuseGlobalIllumination ? "ON" : "OFF";
        var reflections = Renderer.SupportsRayMaterials && ray.Reflections ? "ON" : "OFF";
        DrawHint($"B  RT shadows {shadows}    R  RT reflections {reflections}    G  DDGI {gi}    P  Probes {(ray.DebugProbes && gi == "ON" ? "ON" : "OFF")}");
    }

    protected override void OnUnload()
    {
        Renderer.ResetScreenSpaceHistory();
    }
}
