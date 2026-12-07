using System.Numerics;
using System.Text.Json.Nodes;

namespace Vultured.Tests;

public class DisplacementTests
{
    [Fact]
    public void Shared_edge_factor_is_symmetric_and_adapts_to_projection_and_distance()
    {
        var a = new Vector4(0, 0, 0.7f, 1);
        var b = new Vector4(0.2f, 0.1f, 0.7f, 1);
        var p = Vector3.Zero;
        var q = new Vector3(1, 0, 0);
        var camera = new Vector3(0, 0, 4);
        var viewport = new Vector2(1024, 768);
        float Factor(Vector4 end, Vector3 eye, Vector2 size) =>
            DisplacementMath.EdgeFactor(a, end, p, q, eye, size, 48);

        var near = Factor(b, camera, viewport);
        Assert.Equal(near, DisplacementMath.EdgeFactor(b, a, q, p, camera, viewport, 48));
        Assert.True(Factor(b, camera, viewport * 0.5f) < near);
        Assert.True(Factor(b, camera * 20, viewport) < near);
        Assert.Equal(1, Factor(a, camera, viewport));
        Assert.Equal(48, Factor(b with { W = -1 }, camera, viewport));
        Assert.Equal(48, Factor(b, camera, viewport * 4));
    }

    [Fact]
    public void Parallax_steps_and_refinement_follow_the_view_angle_and_crossing()
    {
        Assert.Equal(8, DisplacementMath.ParallaxSteps(1));
        Assert.Equal(20, DisplacementMath.ParallaxSteps(0.5f));
        Assert.Equal(32, DisplacementMath.ParallaxSteps(0));
        Assert.Equal(0.25f, DisplacementMath.Refine(0.02f, -0.06f), 5);
        Assert.Equal(0, DisplacementMath.Refine(0, -0.1f));
        Assert.Equal(1, DisplacementMath.Refine(0.1f, 0));
    }

    [Fact]
    public void Scene_round_trips_material_displacement_and_loads_legacy_defaults()
    {
        var scene = new Scene();
        var surface = new SurfaceSettings
        {
            HeightMap = "textures/brick-height.png",
            DisplacementMode = DisplacementMode.Tessellation,
            HeightScale = 0.12f,
            HeightMidLevel = 0.7f,
            ParallaxDepthWrite = true,
            MaxTessellationFactor = 48,
        };
        scene.Root.Add(new Node("Wall") { Components = new NodeComponents { Surface = surface } });
        scene.Root.Add(new Node("Legacy") { Components = new NodeComponents { Surface = new() } });
        var document = JsonNode.Parse(SceneSerializer.Save(scene))!;
        var legacySurface = document["root"]!["children"]![1]!["components"]!["surface"]!.AsObject();
        foreach (var name in new[] { "displacementMode", "heightScale", "heightMidLevel", "parallaxDepthWrite", "maxTessellationFactor" })
            Assert.True(legacySurface.Remove(name));
        var copy = SceneSerializer.Load(document.ToJsonString(), _ => null, _ => null);
        Assert.Equal(surface, copy.Root.Children[0].Components!.Surface);
        var legacy = copy.Root.Children[1].Components!.Surface!;
        Assert.Equal(DisplacementMode.None, legacy.DisplacementMode);
        Assert.Equal(0.5f, legacy.HeightMidLevel);
        Assert.Null(legacy.HeightMap);
    }

    [Fact]
    public void Behaviour_changes_effective_displacement_and_can_remove_it()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Wall", null, new Material(null!, null, Vector4.One, default)));
        using var scripts = new ScriptSession(scene, null!, null!, null);
        var script = scripts.Add(node, new AnimateRelief());

        Assert.Equal(new Vector4(0.2f, 0.5f, 24, 3),
            node.MeshRenderer!.Material!.Displacement.Pack(hasHeightMap: true, supportsTessellation: true));
        Assert.Equal(new Vector4(0.2f, 0.5f, 24, 2),
            node.MeshRenderer!.Material.Displacement.Pack(hasHeightMap: true, supportsTessellation: false));
        Assert.Equal(Vector4.Zero, node.MeshRenderer!.Material.Displacement.Pack(hasHeightMap: false, supportsTessellation: true));

        scripts.Update(new Time());
        Assert.Equal(0.1f, node.MeshRenderer!.Material.Displacement.Pack(true, true).X);
        Assert.True(scripts.Remove(script));
        Assert.Equal(Vector4.Zero, node.MeshRenderer!.Material.Displacement.Pack(true, true));
    }

    private sealed class AnimateRelief : Behaviour
    {
        public override void Start() => Node.MeshRenderer!.Material!.Displacement = new DisplacementSettings
        {
            Mode = DisplacementMode.Tessellation,
            HeightScale = 0.2f,
            ParallaxDepthWrite = true,
        };

        public override void Update(Time time) =>
            Node.MeshRenderer!.Material!.Displacement = Node.MeshRenderer!.Material.Displacement with { HeightScale = 0.1f };

        public override void Stop() => Node.MeshRenderer!.Material!.Displacement = DisplacementSettings.Default;
    }
}
