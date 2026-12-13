using System.Numerics;
using Vultured;

namespace Vultured.Tests;

/// <summary>Lights and cameras are nodes with components: scripts move, recolour and switch them through the node and App.</summary>
public sealed class EntityTests
{
    private static AppServices Services(Scene scene) =>
        new(null!, scene, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);

    private static LightGather Gather(Scene scene)
    {
        var lights = new LightGather();
        lights.Add(scene, sun: true);
        return lights;
    }

    [Fact]
    public void Behaviour_moves_recolours_and_aims_lights_and_the_renderer_gathers_the_change()
    {
        var scene = new Scene();
        using var session = new ScriptSession(scene, null!, Services(scene), null);
        var script = new LightScript();
        session.Add(scene.Root, script);

        var before = Gather(scene);
        Assert.Equal(new Vector3(0, 3, 0), Assert.Single(before.Points).Position);
        Assert.Equal(new Vector3(1, 1, 1) * 2, before.Points[0].Color);
        AssertNear(-Vector3.UnitY, Assert.Single(before.Spots).Direction);
        AssertNear(Vector3.Normalize(new Vector3(-1, -1, 0)), before.Sun!.Value.Direction);

        session.Update(new Time());

        var after = Gather(scene);
        Assert.Equal(new Vector3(2, 1, -4), Assert.Single(after.Points).Position);
        Assert.Equal(new Vector3(1, 0, 0) * 5, after.Points[0].Color);
        AssertNear(Vector3.UnitX, Assert.Single(after.Spots).Direction);
        Assert.Equal(new PointLightSettings { Color = new(1, 0, 0), Intensity = 5, Range = 10 }, script.Lamp.Components!.PointLight);
        Assert.Equal(Vector3.Zero, after.Sun!.Value.Color);

        session.Update(new Time());

        Assert.Empty(Gather(scene).Points);
        Assert.Null(scene.Root.Find("Lamp")!.Components!.PointLight);
    }

    [Fact]
    public void Behaviour_switches_the_main_camera_and_changes_its_lens()
    {
        var scene = new Scene();
        var first = scene.CreateCamera("Main Camera", new Vector3(0, 2, 8), Vector3.Zero, new CameraSettings { Main = true });
        var second = scene.CreateCamera("Overhead", new Vector3(0, 20, 0.1f), Vector3.Zero, new CameraSettings());
        using var session = new ScriptSession(scene, null!, Services(scene), null);
        session.Add(scene.Root, new CameraScript());
        Assert.Same(first, scene.MainCameraNode);
        Assert.Equal(new Vector3(0, 2, 8), scene.MainCamera.Position);

        session.Update(new Time());

        Assert.Same(second, scene.MainCameraNode);
        Assert.Same(second.Runtime.Camera, scene.MainCamera);
        Assert.Equal(new Vector3(0, 20, 0.1f), scene.MainCamera.Position);
        Assert.Equal(0.5f, scene.MainCamera.FieldOfView);
        Assert.Equal(0.5f, second.Components!.Camera!.FieldOfView);
        Assert.False(first.Components!.Camera!.Main);
        Assert.True(scene.MainCamera.Forward.Y < -0.99f);
    }

    [Fact]
    public void Moving_the_main_camera_moves_its_node_and_the_other_way_round()
    {
        var scene = new Scene();
        var node = scene.CreateCamera("Main Camera", Vector3.Zero, -Vector3.UnitZ, new CameraSettings { Main = true });

        scene.MainCamera.Position = new Vector3(1, 2, 3);
        scene.MainCamera.LookAt(new Vector3(1, 2, 0));
        Assert.Equal(new Vector3(1, 2, 3), node.Transform.Position);
        AssertNear(-Vector3.UnitZ, Vector3.Transform(-Vector3.UnitZ, node.Transform.Rotation));

        node.Transform.Position = new Vector3(5, 0, 0);
        node.LookAt(new Vector3(5, 0, 10));
        Assert.Equal(new Vector3(5, 0, 0), scene.MainCamera.Position);
        AssertNear(Vector3.UnitZ, scene.MainCamera.Forward);

        scene.MainCamera.Far = 40;
        Assert.Equal(40, node.Components!.Camera!.Far);
    }

    [Fact]
    public void The_first_visible_directional_light_drives_the_sun()
    {
        var scene = new Scene();
        var first = scene.CreateSun(-Vector3.UnitY, new DirectionalLightSettings { Color = new(1, 0, 0), Intensity = 2 });
        var second = scene.CreateSun(-Vector3.UnitX, new DirectionalLightSettings { Color = new(0, 0, 1) }, "Moon");

        Assert.Same(first, scene.SunNode);
        Assert.Equal(new Vector3(2, 0, 0), Gather(scene).Sun!.Value.Color);

        first.Visible = false;

        Assert.Same(second, scene.SunNode);
        Assert.Equal(new Vector3(0, 0, 1), Gather(scene).Sun!.Value.Color);
        AssertNear(-Vector3.UnitX, Gather(scene).Sun!.Value.Direction);

        second.Visible = false;
        Assert.Null(Gather(scene).Sun);
    }

    [Fact]
    public void Area_lights_span_their_size_across_the_node_axes_and_follow_the_parent()
    {
        var scene = new Scene();
        var parent = scene.Root.Add(new Node("Rig"));
        parent.Transform.Position = new Vector3(0, 1, 0);
        var panel = parent.Add(new Node("Panel") { Components = new() { AreaLight = new AreaLightSettings { Size = new(4, 2) } } });
        panel.Transform.Position = new Vector3(1, 0, 0);

        var rect = Assert.Single(Gather(scene).Rects);
        Assert.Equal(new Vector3(1, 1, 0), rect.Position);
        AssertNear(new Vector3(-2, 0, 0), rect.Right);
        AssertNear(new Vector3(0, 1, 0), rect.Up);
        AssertNear(-Vector3.UnitZ, Vector3.Normalize(Vector3.Cross(rect.Right, rect.Up)));
    }

    [Fact]
    public void Behaviour_hides_and_restores_the_area_plane_without_changing_the_light()
    {
        var scene = new Scene();
        using var session = new ScriptSession(scene, null!, Services(scene), null);
        session.Add(scene.Root, new AreaPlaneScript());
        var before = Assert.Single(Gather(scene).Rects);
        Assert.True(before.ShowPlane);
        Assert.NotNull(RectLightQuad.World(before));

        session.Update(new Time());
        var hidden = Assert.Single(Gather(scene).Rects);
        Assert.Null(RectLightQuad.World(hidden));
        Assert.Equal(before with { ShowPlane = false }, hidden);
        Assert.Equal(LightPacking.Rect(before, 2), LightPacking.Rect(hidden, 2));
        Assert.True(scene.Root.Find("Soft box")!.Visible);

        session.Update(new Time());
        Assert.Equal(before, Assert.Single(Gather(scene).Rects));
    }

    private sealed class AreaPlaneScript : Behaviour
    {
        private Light _light = null!;

        public override void Start()
        {
            var node = Scene.CreateAreaLight("Soft box", Vector3.UnitY, Quaternion.Identity,
                new AreaLightSettings { Size = new(2, 1), Intensity = 6, TwoSided = true });
            _light = App.GetLight(node)!;
        }

        public override void Update(Time time) => _light.ShowPlane = !_light.ShowPlane;
    }

    private static void AssertNear(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"Expected {expected}, got {actual}.");

    private sealed class LightScript : Behaviour
    {
        public Node Lamp { get; private set; } = null!;
        private Node _spot = null!;
        private int _frame;

        public override void Start()
        {
            Lamp = Scene.CreatePointLight("Lamp", new Vector3(0, 3, 0), new PointLightSettings { Intensity = 2 });
            _spot = Scene.CreateSpotLight("Spot", new Vector3(0, 4, 0), -Vector3.UnitY, new SpotLightSettings());
            Scene.CreateSun(new Vector3(-1, -1, 0), DirectionalLightSettings.Daylight);
        }

        public override void Update(Time time)
        {
            if (_frame++ == 0)
            {
                Lamp.Transform.Position = new Vector3(2, 1, -4);
                var light = App.GetLight(Lamp)!;
                light.Color = new Vector3(1, 0, 0);
                light.Intensity = 5;
                _spot.PointAlong(Vector3.UnitX);
                App.GetLight(Scene.SunNode!)!.Intensity = 0;
            }
            else
            {
                Lamp.Components = Lamp.Components! with { PointLight = null };
                Assert.Null(App.GetLight(Lamp));
            }
        }
    }

    private sealed class CameraScript : Behaviour
    {
        public override void Update(Time time)
        {
            var first = Scene.MainCameraNode!;
            first.Components = first.Components! with { Camera = first.Components.Camera! with { Main = false } };
            var overhead = Scene.Root.Find("Overhead")!;
            overhead.Components = overhead.Components! with { Camera = overhead.Components.Camera! with { Main = true } };
            App.GetCamera(overhead)!.FieldOfView = 0.5f;
        }
    }
}
