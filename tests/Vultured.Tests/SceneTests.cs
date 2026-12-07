using System.Numerics;

namespace Vultured.Tests;

public class SceneTests
{
    [Fact]
    public void Child_world_position_follows_parent_translation_rotation_and_scale()
    {
        var parent = new Node();
        parent.Transform.Position = new Vector3(10, 0, 0);
        parent.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        parent.Transform.Scale = new Vector3(2);
        var child = parent.Add(new Node());
        child.Transform.Position = new Vector3(1, 0, 0);

        // Local +X scaled by 2, turned 90° about Y to face -Z, then moved by the parent.
        var world = Vector3.Transform(Vector3.Zero, child.WorldMatrix);
        Assert.Equal(new Vector3(10, 0, -2), world, VectorComparer.Instance);
    }

    [Fact]
    public void Clear_empties_nodes_lights_cameras_emitters_and_flames_and_restores_default_lighting()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("a"));
        node.Add(new Node("b"));
        scene.Root.Add(new Node("c"));
        scene.CreatePointLight("Point", Vector3.Zero, new PointLightSettings());
        scene.CreateSun(-Vector3.UnitY, DirectionalLightSettings.Daylight);
        scene.CreateCamera("Main Camera", Vector3.One, Vector3.Zero, new CameraSettings { Main = true });
        scene.Emitters.Add(new ParticleEmitter(maxParticles: 4));
        scene.Flames.Add(new VolumetricFlame());
        scene.Lighting = Lighting.Default with { CloudCoverage = 0 };

        scene.Clear();

        Assert.Empty(scene.Root.Children);
        Assert.Null(node.Parent);
        Assert.Null(scene.SunNode);
        Assert.Null(scene.MainCameraNode);
        Assert.Null(scene.MainCamera.Node);
        Assert.Empty(scene.Emitters);
        Assert.Empty(scene.Flames);
        Assert.Equal(Lighting.Default, scene.Lighting);
    }

    [Fact]
    public void Adding_a_node_to_a_new_parent_removes_it_from_the_old_one()
    {
        var first = new Node("first");
        var second = new Node("second");
        var child = first.Add(new Node("child"));

        second.Add(child);

        Assert.Empty(first.Children);
        Assert.Same(second, child.Parent);
    }

    [Fact]
    public void Adding_an_ancestor_as_a_child_is_rejected()
    {
        var root = new Node("root");
        var leaf = root.Add(new Node("middle")).Add(new Node("leaf"));

        Assert.Throws<InvalidOperationException>(() => leaf.Add(root));
        Assert.Throws<InvalidOperationException>(() => root.Add(root));
    }

    [Fact]
    public void Find_searches_descendants_by_name()
    {
        var root = new Node("root");
        var leaf = root.Add(new Node("middle")).Add(new Node("leaf"));

        Assert.Same(leaf, root.Find("leaf"));
        Assert.Null(root.Find("missing"));
    }

    [Fact]
    public void Nodes_without_a_mesh_and_material_are_not_drawn()
    {
        var scene = new Scene();
        scene.Root.Add(new Node("empty")).Add(new Node("also empty"));
        var items = new List<RenderItem>();

        scene.CollectRenderItems(items);

        Assert.Empty(items);
    }
}
