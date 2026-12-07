using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

public class MeshRendererTests
{
    // GPU-free stand-ins: the scene only compares these by reference.
    private static T Fake<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static AppServices Services() =>
        new(null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);

    private static RenderItem Drawn(Scene scene)
    {
        var items = new List<RenderItem>();
        scene.CollectRenderItems(items);
        return Assert.Single(items);
    }

    [Fact]
    public void Behaviour_adds_changes_and_removes_a_mesh_renderer()
    {
        var (cube, sphere, red, blue) = (Fake<Mesh>(), Fake<Mesh>(), Fake<Material>(), Fake<Material>());
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Prop"));
        var script = new RendererScript(cube, sphere, red, blue) { App = Services(), Node = node, Scene = scene };

        script.Start();
        var item = Drawn(scene);
        Assert.Same(cube, item.Mesh);
        Assert.Same(red, item.Material);
        Assert.Equal(byte.MaxValue, item.RayMask);

        script.Update(new Time());
        item = Drawn(scene);
        Assert.Same(sphere, item.Mesh);
        Assert.Same(blue, item.Material);
        Assert.Equal(0, item.RayMask);
        Assert.Equal(new MeshRendererSettings { Mesh = "builtin:Sphere", RayMask = 0 }, node.Components!.MeshRenderer);

        script.Stop();
        Assert.Null(script.App.GetMeshRenderer(node));
        var items = new List<RenderItem>();
        scene.CollectRenderItems(items);
        Assert.Empty(items);
    }

    private sealed class RendererScript(Mesh cube, Mesh sphere, Material red, Material blue) : Behaviour
    {
        public override void Start() => Node.AddMeshRenderer(cube, red);

        public override void Update(Time time)
        {
            var renderer = App.GetMeshRenderer(Node)!;
            renderer.Mesh = sphere;
            renderer.Material = blue;
            renderer.Settings = renderer.Settings with { Mesh = "builtin:Sphere", RayMask = 0 };
        }

        public override void Stop() => Node.Components = Node.Components! with { MeshRenderer = null };
    }

    [Fact]
    public void Cloth_draws_its_surface_through_the_nodes_renderer_and_keeps_the_authored_mesh_and_material()
    {
        var (authored, simulated, material) = (Fake<Mesh>(), Fake<Mesh>(), Fake<Material>());
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Flag", authored, material));
        node.Components = node.Components! with
        {
            MeshRenderer = new() { Mesh = "builtin:Plane", Material = "builtin:Default" }, Cloth = new(),
        };
        node.Transform.Position = new(1, 2, 3);
        var renderer = node.MeshRenderer!;

        renderer.Simulation = new(SimulatedSurface.Cloth, simulated, Fallback: null);

        var item = Drawn(scene);
        Assert.Same(simulated, item.Mesh);
        Assert.Same(material, item.Material);
        Assert.Equal(Matrix4x4.Identity, item.Transform);
        Assert.Same(node, item.MotionKey);
        Assert.Equal(SimulatedSurface.Cloth, renderer.DrivenBy);
        Assert.Same(authored, renderer.Mesh);
        Assert.Same(material, renderer.Material);
        Assert.Empty(node.Children);
        var saved = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null).Root.Children.Single();
        Assert.Equal(node.Components, saved.Components);
        Assert.Empty(saved.Children);

        renderer.Simulation = null;
        item = Drawn(scene);
        Assert.Same(authored, item.Mesh);
        Assert.Equal(node.WorldMatrix, item.Transform);
    }

    [Fact]
    public void A_simulated_surface_without_a_renderer_material_uses_its_fallback()
    {
        var (simulated, fallback) = (Fake<Mesh>(), Fake<Material>());
        var scene = new Scene();
        var renderer = scene.Root.Add(new Node("Jelly")).AddMeshRenderer();

        renderer.Simulation = new(SimulatedSurface.SoftBody, simulated, fallback);

        Assert.Same(fallback, Drawn(scene).Material);
        Assert.Null(renderer.Material);
    }

    [Fact]
    public void Replacing_components_without_a_mesh_renderer_removes_it()
    {
        var node = new Node("Crate", Fake<Mesh>(), Fake<Material>());
        node.Components = node.Components! with { Body = new() };
        Assert.NotNull(node.MeshRenderer!.Mesh);

        node.Components = new() { Body = new() };

        Assert.Null(node.MeshRenderer);
        node.Components = node.Components with { MeshRenderer = new() };
        Assert.Null(node.MeshRenderer!.Mesh);
    }

    [Fact]
    public void Editor_lists_the_mesh_renderer_and_checks_its_keys()
    {
        var assets = new ProjectAssets(".");
        var node = new Node("Crate");
        var type = ComponentEditing.Find("meshRenderer");

        type.Set(node, new JsonObject { ["mesh"] = "builtin:Cube", ["material"] = "builtin:Ground", ["rayMask"] = 3 }, assets);

        Assert.Equal(new MeshRendererSettings { Mesh = "builtin:Cube", Material = "builtin:Ground", RayMask = 3 }, node.Components!.MeshRenderer);
        Assert.Throws<ArgumentException>(() => type.Set(node, new JsonObject { ["mesh"] = "builtin:Teapot" }, assets));
        Assert.Throws<ArgumentException>(() => type.Set(node, new JsonObject { ["material"] = "builtin:Gold" }, assets));
        type.Remove(node);
        Assert.Null(node.Components);
    }

    [Fact]
    public void Editor_names_the_component_that_drives_the_renderer()
    {
        Assert.Equal("Cloth", ComponentEditing.MeshDriver(new() { MeshRenderer = new(), Cloth = new() }));
        Assert.Equal("Soft body", ComponentEditing.MeshDriver(new() { SoftBody = new() }));
        Assert.Equal("Water", ComponentEditing.MeshDriver(new() { Water = new() { Shape = WaterShape.Mesh } }));
        Assert.Null(ComponentEditing.MeshDriver(new() { Water = new() { Shape = WaterShape.Rectangle } }));
        Assert.Null(ComponentEditing.MeshDriver(new() { MeshRenderer = new() }));
    }

    [Fact]
    public void A_path_that_generates_geometry_brings_a_mesh_renderer()
    {
        var assets = new ProjectAssets(".");
        var node = new Node("Road");

        ComponentEditing.Find("path").Set(node, new JsonObject { ["geometry"] = nameof(PathGeometry.Road) }, assets);

        Assert.Equal(new MeshRendererSettings(), node.Components!.MeshRenderer);
    }
}
