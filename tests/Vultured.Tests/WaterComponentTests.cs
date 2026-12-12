using System.Runtime.InteropServices;
using System.Numerics;
using Vultured.Editor;

namespace Vultured.Tests;

public sealed class WaterComponentTests
{
    private static AppServices Services(Scene scene) =>
        new(null!, scene, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);

    private static Node Water(Scene scene, string name, WaterSettings settings, Vector3 position)
    {
        var node = scene.Root.Add(new Node(name) { Components = new() { Water = settings } });
        node.Transform.Position = position;
        return node;
    }

    [Fact]
    public void Rectangle_and_circle_hold_water_only_inside_their_outline()
    {
        var scene = new Scene();
        var pool = Water(scene, "Pool", new() { Shape = WaterShape.Rectangle, Size = new(4, 2) }, new(10, 1, 0)).Runtime.Water!;
        Assert.Equal(1, pool.GetHeight(11.9f, 0.9f), 5);
        Assert.True(float.IsNaN(pool.GetHeight(12.1f, 0)));
        Assert.True(float.IsNaN(pool.GetHeight(10, 1.1f)));

        // A quarter turn swaps the sides; scale stretches them.
        pool.Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        pool.Node.Transform.Scale = new(2, 1, 1);
        Assert.True(pool.Contains(10.9f, 3.9f));
        Assert.False(pool.Contains(11.1f, 0));

        var puddle = Water(scene, "Puddle", new() { Shape = WaterShape.Circle, Size = new(2, 1) }, new(-5, 0.2f, -5)).Runtime.Water!;
        Assert.True(puddle.Contains(-4.05f, -5));
        Assert.False(puddle.Contains(-5, -4.4f));
        Assert.False(puddle.Contains(-4.3f, -4.6f));
        Assert.Equal(0.2f, puddle.GetHeight(-5, -5.3f), 5);

        var sea = Water(scene, "Sea", new() { Shape = WaterShape.Infinite, Waves = WaterWaves.Still }, new(0, -1, 0)).Runtime.Water!;
        Assert.True(sea.Contains(5000, -5000));
        Assert.Equal(-1, sea.GetHeight(5000, -5000), 5);
    }

    [Fact]
    public void A_behaviour_fills_a_puddle_reshapes_it_and_splashes_it()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Puddle"));
        var services = Services(scene);
        using var scripts = new ScriptSession(scene, null!, services, null);
        var script = scripts.Add(node, new FillingPuddle());

        var water = services.GetWater(node);
        Assert.Same(script.Water, water);
        Assert.Equal(0.02f, water!.Level, 5);
        Assert.Equal(WaterShape.Circle, node.Components!.Water!.Shape);
        Assert.Equal(0.02f, water.GetHeight(0.9f, 0), 5);
        Assert.False(water.Contains(0.9f, 0.9f));

        scripts.Update(new Time());
        Assert.Equal(0.07f, water.Level, 5);
        Assert.Equal(0.07f, node.Transform.Position.Y, 5);
        Assert.Equal(WaterShape.Rectangle, node.Components!.Water!.Shape);
        Assert.True(water.Contains(0.9f, 0.9f));

        // The splash lands on the water under the point and moves its surface once the ripples step.
        Assert.True(script.Splashed);
        Assert.Single(water.PendingImpulses);
        Assert.False(services.SplashWater(new Vector3(5, 0, 5), 0.2f, 1));
        Assert.Same(water, services.WaterAt(new Vector3(0.5f, 0.3f, 0.5f)));
        var before = water.GetHeight(0.5f, 0.5f);
        foreach (var impulse in water.PendingImpulses) water.Ripples.Impulse(in impulse);
        for (var i = 0; i < 4; i++) water.Ripples.Step();
        Assert.True(water.GetHeight(0.5f, 0.5f) > before);

        node.Components = node.Components with { Water = null };
        Assert.Null(services.GetWater(node));
    }

    [Fact]
    public void A_parented_water_level_moves_the_node_in_world_space()
    {
        var scene = new Scene();
        var parent = scene.Root.Add(new Node("Courtyard"));
        parent.Transform.Position = new(0, 3, 0);
        parent.Transform.Scale = new(1, 2, 1);
        var basin = parent.Add(new Node("Basin") { Components = new() { Water = new() } });
        var water = basin.Runtime.Water!;
        water.Level = 4;
        Assert.Equal(4, basin.WorldMatrix.Translation.Y, 5);
        Assert.Equal(0.5f, basin.Transform.Position.Y, 5);
        Assert.Equal(4, water.GetHeight(0, 0), 5);
    }

    [Fact]
    public void Rain_ripples_still_and_flowing_water_that_nothing_shelters()
    {
        var scene = new Scene();
        var puddle = Water(scene, "Puddle", new() { Shape = WaterShape.Rectangle, Size = new(3, 3) }, Vector3.Zero).Runtime.Water!;
        var sea = Water(scene, "Sea", new() { Shape = WaterShape.Rectangle, Size = new(3, 3), Waves = WaterWaves.Ocean }, Vector3.Zero).Runtime.Water!;
        var dry = Water(scene, "Covered", new() { Shape = WaterShape.Rectangle, Size = new(3, 3) }, Vector3.Zero).Runtime.Water!;
        var off = Water(scene, "Off", new() { Shape = WaterShape.Rectangle, Size = new(3, 3), RainRipples = false }, Vector3.Zero).Runtime.Water!;

        var drops = 0;
        for (var frame = 0; frame < 30; frame++)
        {
            drops += puddle.Rain(1f / 30, 1, null);
            Assert.Equal(0, sea.Rain(1f / 30, 1, null));
            Assert.Equal(0, dry.Rain(1f / 30, 1, _ => true));
            Assert.Equal(0, off.Rain(1f / 30, 1, null));
        }
        // About intensity × DropsPerSquareMetre × area drops a second, less those that miss the outline.
        Assert.InRange(drops, 20, (int)(WaterBody.DropsPerSquareMetre * 9) + 1);
        Assert.Equal(drops, puddle.PendingImpulses.Count);
        Assert.Empty(sea.PendingImpulses);
        Assert.Equal(0, puddle.Rain(1, 0, null));
    }

    [Fact]
    public void A_script_soaks_the_shore_and_the_wet_ground_follows_the_level()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Puddle"));
        node.Transform.Position = new(3, 0, -2);
        var services = Services(scene);
        using var scripts = new ScriptSession(scene, null!, services, null);
        var script = scripts.Add(node, new SoakingPuddle());
        var water = script.Water;

        var decals = new List<DecalInstance>();
        scene.CollectDecals(decals);
        var wet = Assert.Single(decals);
        Assert.Equal(DecalMask.WetEllipse, wet.Settings.Mask);
        AssertWetBox(wet, level: -0.05f, top: 0.02f);
        // The ellipse is a third wider than the 2 × 1 m water, centred on it.
        var box = DecalProjection.Box(in wet);
        Assert.Equal(2 * 1.35f, new Vector3(box.M11, box.M12, box.M13).Length(), 4);
        Assert.Equal(1 * 1.35f, new Vector3(box.M21, box.M22, box.M23).Length(), 4);
        Assert.Equal(3, box.M41, 4);
        Assert.Equal(-2, box.M43, 4);

        // Rain fills the puddle and the soaked band rises with it; the script also turns off the mirror.
        scripts.Update(new Time());
        Assert.False(water.Settings.ScreenReflections);
        decals.Clear();
        scene.CollectDecals(decals);
        AssertWetBox(Assert.Single(decals), level: 0.01f, top: 0.04f);

        water.Settings = water.Settings with { WetShore = 0 };
        decals.Clear();
        scene.CollectDecals(decals);
        Assert.Empty(decals);
        water.Settings = water.Settings with { WetShore = 0.03f, Waves = WaterWaves.Ocean };
        scene.CollectDecals(decals);
        Assert.Empty(decals);

        static void AssertWetBox(DecalInstance decal, float level, float top)
        {
            var box = DecalProjection.Box(in decal);
            var bottom = Vector3.Transform(new Vector3(0, 0, -0.5f), box).Y;
            Assert.Equal(top, Vector3.Transform(new Vector3(0, 0, 0.5f), box).Y, 4);
            Assert.Equal(level - 0.5f, bottom, 4);
            // The fade starts at the level: AlbedoWeight is its height in box units.
            Assert.Equal(level, Vector3.Transform(new Vector3(0, 0, decal.Settings.AlbedoWeight), box).Y, 4);
        }
    }

    [Fact]
    public void Both_renderers_read_a_puddle_from_the_same_uniforms_and_wet_mask()
    {
        var scene = new Scene();
        var settings = new WaterSettings
        {
            Size = new(3, 2), DeepColor = new(0.01f, 0.011f, 0.012f), Absorption = new(26, 28, 30), ShoreBlend = 0.008f,
            WetShore = 0.02f, ScreenReflections = true, Roughness = 0.035f,
        };
        var water = Water(scene, "Puddle", settings, new(1, 0.03f, -4)).Runtime.Water!;
        Assert.True(water.Refresh());
        water.AdvanceClock(0.5f);

        var uniforms = WaterSurfaceUniforms.For(water, open: false, default);
        Assert.Equal(new Vector4(0, 0, 0.03f, 0.5f), uniforms.OriginAndTime);
        Assert.Equal(WaterSurfaceUniforms.CurrentOrStill, uniforms.RippleGrid.W);
        Assert.Equal(1 / water.Ripples.Spacing, uniforms.RippleGrid.Z);
        Assert.Equal(new Vector4(26, 28, 30, 8), uniforms.Absorption);
        Assert.Equal(new Vector4(0.008f, 1, 1, 0.035f), uniforms.Shore);
        // A script turning the mirror off reaches the shaders the next frame.
        water.Settings = water.Settings with { ScreenReflections = false };
        Assert.True(water.Refresh());
        Assert.Equal(0, WaterSurfaceUniforms.For(water, open: false, default).Shore.Y);

        // The wet shore joins the scene's decals, which desktop and web pack alike (DecalBatcher).
        var decals = new List<DecalInstance>();
        scene.CollectDecals(decals);
        var batcher = new DecalBatcher();
        batcher.Begin(CollectionsMarshal.AsSpan(decals));
        var lens = Matrix4x4.CreatePerspectiveFieldOfView(1, 1, 0.1f, 500);
        int Visible(Vector3 eye, Vector3 target) => batcher.Prepare(Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY) * lens, eye,
            uint.MaxValue, yUp: true, (_, _) => -1);
        var eye = new Vector3(1, 2, 2);
        Assert.Equal(1, Visible(eye, new(1, 0, -4)));
        var mask = batcher.Visible[0];
        Assert.Equal((float)DecalMask.WetRectangle, mask.Maps.W);
        Assert.Equal(new Vector2(-1, -1), new Vector2(mask.Maps.X, mask.Maps.Y));
        // The puddle's centre at the level lies inside the box, at the height where the soaked band starts to dry.
        var local = Vector3.Transform(new Vector3(1, 0.03f, -4), mask.WorldToBox);
        Assert.Equal(0, local.X, 4);
        Assert.Equal(0, local.Y, 4);
        Assert.Equal(mask.Surface.Y, local.Z, 4);
        Assert.Equal(MathF.Cos(80 * MathF.PI / 180), mask.Fade.X, 5);
        Assert.Equal(MathF.Cos(35 * MathF.PI / 180), mask.Fade.Y, 5);
        // Culled like any decal: outside the view, or past its fade distance, it is skipped.
        Assert.Equal(0, Visible(eye, new(1, 0, 8)));
        Assert.Equal(0, Visible(new(1, 2, 200), new(1, 0, -4)));
    }

    [Fact]
    public void Shore_settings_reject_values_out_of_range()
    {
        new WaterSettings { ShoreBlend = 0.02f, WetShore = 0.05f, Roughness = 0.03f, ScreenReflections = true }.Validate();
        Assert.Throws<ArgumentException>(() => new WaterSettings { ShoreBlend = -0.01f }.Validate());
        Assert.Throws<ArgumentException>(() => new WaterSettings { WetShore = float.NaN }.Validate());
        Assert.Throws<ArgumentException>(() => new WaterSettings { Roughness = 0 }.Validate());
    }

    [Fact]
    public void A_falling_body_splashes_once_and_is_forgotten_when_destroyed()
    {
        var scene = new Scene();
        var pool = Water(scene, "Pool", new() { Shape = WaterShape.Rectangle, Size = new(4, 4) }, Vector3.Zero).Runtime.Water!;
        using var world = new Vultured.Physics.PhysicsWorld();
        var node = scene.Root.Add(new Node("Ball"));
        var ball = world.CreateDynamic(new Vultured.Physics.ColliderShape.Sphere(0.25f), new Vector3(0, 0.5f, 0));
        var resting = world.CreateDynamic(new Vultured.Physics.ColliderShape.Sphere(0.25f), new Vector3(1, 0.5f, 1));
        var bodies = new List<(Node, Vultured.Physics.PhysicsBody, BodyMotion)> { (node, ball, BodyMotion.Dynamic), (node, resting, BodyMotion.Dynamic) };
        var splashes = new BodySplashes();
        BodySplashes.WaterLookup waterAt = (Vector3 position, out float height) =>
        {
            height = pool.GetHeight(position.X, position.Z);
            return float.IsNaN(height) ? null : pool;
        };

        splashes.Update(bodies, waterAt);
        Assert.Equal(2, splashes.Tracked);
        ball.SetPose(new Vector3(0, -0.1f, 0), Quaternion.Identity);
        ball.LinearVelocity = new Vector3(0, -3, 0);
        splashes.Update(bodies, waterAt);
        Assert.Single(pool.PendingImpulses);

        world.Destroy(ball);
        splashes.Update(bodies, waterAt);
        Assert.Equal(1, splashes.Tracked);
        world.Destroy(resting);
        splashes.Update(bodies, waterAt);
        Assert.Equal(0, splashes.Tracked);
    }

    [Fact]
    public void A_mesh_water_follows_runtime_edits_of_its_mesh()
    {
        var mesh = new Mesh(null, MeshData.Plane(2), MeshUsage.Static);
        var node = new Node("Channel");
        node.AddMeshRenderer(mesh);
        node.Components = node.Components! with { Water = new() { Shape = WaterShape.Mesh, Waves = WaterWaves.Flow } };
        var water = node.Runtime.Water!;
        Assert.Equal(0, water.GetHeight(0.5f, 0.5f), 5);
        Assert.True(float.IsNaN(water.GetHeight(1.5f, 0)));

        mesh.Edit(data =>
        {
            for (var i = 0; i < data.Vertices.Count; i++)
                data.Vertices[i] = data.Vertices[i] with { Position = data.Vertices[i].Position * 2 + Vector3.UnitY };
        });
        Assert.Equal(1, water.GetHeight(1.5f, 0), 5);
    }

    [Fact]
    public void Invalid_settings_draw_nothing_and_a_script_cannot_assign_them()
    {
        var node = new Node { Components = new() { Water = new() { Size = new(-1, 2) } } };
        var water = node.Runtime.Water!;
        Assert.False(water.Refresh());
        Assert.True(float.IsNaN(water.GetHeight(0, 0)));
        Assert.Throws<ArgumentException>(() => water.Settings = new WaterSettings { NormalTiling = 0 });
    }

    [Fact]
    public void Editor_adds_water_and_offers_a_ripple_only_where_water_exists()
    {
        var assets = new ProjectAssets(".");
        var scene = new Scene();
        var emitter = scene.Root.Add(new Node("Drip"));
        var ripple = ComponentEditing.Find("ripple");
        Assert.Equal("Needs Water on this or another node.", ComponentEditing.Unavailable(emitter, ripple, assets));

        var pool = scene.Root.Add(new Node("Pool"));
        var water = ComponentEditing.Find("water");
        Assert.Equal("Effects", ComponentEditing.Category(water));
        ComponentEditing.AddDefault(pool, water, assets);
        Assert.Equal(new WaterSettings(), pool.Components!.Water);
        Assert.Null(ComponentEditing.Unavailable(emitter, ripple, assets));
        ComponentEditing.AddDefault(emitter, ripple, assets);
        Assert.Null(emitter.Components!.Ripple!.WaterNode);

        Assert.Throws<ArgumentException>(() => ripple.Set(emitter, new() { ["waterNode"] = emitter.Id.ToString() }, assets));
        ripple.Set(emitter, new() { ["waterNode"] = pool.Id.ToString() }, assets);
        Assert.Throws<ArgumentException>(() => water.Set(pool, new() { ["size"] = new System.Text.Json.Nodes.JsonObject { ["x"] = 0, ["y"] = 1 } }, assets));

        // Mesh-shaped water draws the node's mesh, so it cannot share it with cloth.
        var flag = scene.Root.Add(new Node("Flag") { Components = new() { Cloth = new() } });
        Assert.Throws<ArgumentException>(() => water.Set(flag, new() { ["shape"] = nameof(WaterShape.Mesh) }, assets));
        water.Set(flag, new() { ["shape"] = nameof(WaterShape.Circle) }, assets);
        Assert.Equal("Wind direction (°)", ComponentEditing.FieldLabel(water, "windDirectionDegrees"));
    }

    private sealed class SoakingPuddle : Behaviour
    {
        public WaterBody Water { get; private set; } = null!;

        public override void Start()
        {
            Node.Components = (Node.Components ?? new()) with
            {
                Water = new WaterSettings
                {
                    Shape = WaterShape.Circle, Size = new(2, 1), ShoreBlend = 0.01f, WetShore = 0.07f, ScreenReflections = true,
                },
            };
            Water = App.GetWater(Node)!;
            Water.Level = -0.05f;
        }

        public override void Update(Time time)
        {
            Water.Level = 0.01f;
            Water.Settings = Water.Settings with { WetShore = 0.03f, ScreenReflections = false };
        }
    }

    private sealed class FillingPuddle : Behaviour
    {
        public WaterBody Water { get; private set; } = null!;
        public bool Splashed { get; private set; }

        public override void Start()
        {
            Node.Components = (Node.Components ?? new()) with
            {
                Water = new WaterSettings { Shape = WaterShape.Circle, Size = new(2, 2), DeepColor = new(0.03f, 0.025f, 0.02f) },
            };
            Water = App.GetWater(Node)!;
            Water.Level = 0.02f;
        }

        public override void Update(Time time)
        {
            Water.Level += 0.05f;
            Water.Settings = Water.Settings with { Shape = WaterShape.Rectangle };
            Splashed = App.SplashWater(new Vector3(0.5f, 0.1f, 0.5f), 0.3f, 2);
        }
    }
}
