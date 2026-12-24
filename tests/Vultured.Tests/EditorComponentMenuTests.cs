using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;

namespace Vultured.Tests;

public class EditorComponentMenuTests
{
    private static readonly ProjectAssets Assets = new(".");

    [Fact]
    public void The_area_light_inspector_can_hide_the_plane_without_changing_the_light()
    {
        var area = ComponentEditing.Find("areaLight");
        var panel = new Node("Panel");
        ComponentEditing.AddDefault(panel, area, Assets);
        Assert.Contains(new ComponentField("showPlane", typeof(bool)), area.Fields);
        var initial = Assert.IsType<AreaLightSettings>(area.Get(panel));
        Assert.True(initial.ShowPlane);

        area.Set(panel, new JsonObject { ["showPlane"] = false }, Assets);
        Assert.Equal(initial with { ShowPlane = false }, panel.Components!.AreaLight);
        area.Set(panel, new JsonObject { ["showPlane"] = true }, Assets);
        Assert.Equal(initial, panel.Components.AreaLight);
    }

    [Fact]
    public void The_force_zone_inspector_shows_only_what_its_shape_and_mode_use()
    {
        var component = ComponentEditing.Find("forceZone");
        var node = new Node("Fan");
        ComponentEditing.AddDefault(node, component, Assets);
        Assert.Equal(["shape", "size", "mode", "direction", "strength", "followWind", "maxSpeed", "falloff", "layerMask", "affectBodies",
            "affectCharacters", "affectParticles"], Shown());
        component.Set(node, new JsonObject { ["followWind"] = true }, Assets);
        Assert.DoesNotContain("direction", Shown());

        component.Set(node, new JsonObject { ["shape"] = "Capsule", ["mode"] = "GravityWell", ["affectBodies"] = false }, Assets);
        Assert.Equal(["shape", "radius", "height", "mode", "strength", "falloff", "affectBodies", "affectCharacters", "affectParticles"], Shown());
        Assert.Throws<ArgumentException>(() => component.Set(node, new JsonObject { ["radius"] = -1 }, Assets));
        Assert.Equal(ForceZoneMode.GravityWell, node.Components!.ForceZone!.Mode);

        string[] Shown()
        {
            var settings = component.Serialize(component.Get(node)!);
            return [.. component.Fields.Select(field => field.Name).Where(name => EditorApp.ShowsField(node, component, name, settings))];
        }
    }

    [Fact]
    public void The_cable_inspector_brings_a_mesh_renderer_and_shows_only_what_its_mode_uses()
    {
        var component = ComponentEditing.Find("cable");
        var (scene, hook, node) = (new Scene(), new Node("Hook"), new Node("Wire"));
        scene.Root.Add(hook);
        scene.Root.Add(node);
        ComponentEditing.AddDefault(node, component, Assets);
        Assert.NotNull(node.Components!.MeshRenderer);
        Assert.Contains("breakTension", Shown());
        Assert.Contains("endOffset", Shown());
        Assert.DoesNotContain("endNodeOffset", Shown());

        component.Set(node, new JsonObject { ["mode"] = "Static", ["endNode"] = hook.Id.ToString(), ["length"] = 4 }, Assets);
        Assert.Equal(["mode", "startNode", "startOffset", "startFree", "endNode", "endNodeOffset", "endFree", "length", "segments", "radius", "sides", "smoothness", "metersPerV"],
            Shown().Order(Comparer<string>.Create((a, b) => Index(a).CompareTo(Index(b)))));
        Assert.Throws<ArgumentException>(() => component.Set(node, new JsonObject { ["endNode"] = Guid.NewGuid().ToString() }, Assets));
        Assert.Throws<ArgumentException>(() => component.Set(node, new JsonObject { ["radius"] = 0 }, Assets));

        int Index(string name) => component.Fields.Select(field => field.Name).ToList().IndexOf(name);
        string[] Shown()
        {
            var settings = component.Serialize(component.Get(node)!);
            return [.. component.Fields.Select(field => field.Name).Where(name => EditorApp.ShowsField(node, component, name, settings))];
        }
    }

    [Fact]
    public void Dragging_the_end_of_a_cable_moves_its_anchor_on_the_node_that_holds_it()
    {
        var (scene, hook) = (new Scene(), new Node("Hook"));
        hook.Transform.Position = new(4, 1, 0);
        hook.Transform.Scale = new(2);
        scene.Root.Add(hook);
        var node = scene.CreateCable("Wire", new(0, 2, 0), new(3, 2, 0), new());

        node.Components = node.Components! with { Cable = CableEditing.Move(node, CableEnd.End, new(5, 2, 0)) };
        Assert.Equal(new(5, 0, 0), node.Components.Cable!.EndOffset);
        node.Components = node.Components with { Cable = node.Components.Cable with { EndNode = hook.Id.ToString() } };
        node.Components = node.Components with { Cable = CableEditing.Move(node, CableEnd.End, new(4, 3, 0)) };
        Assert.Equal(new(0, 1, 0), node.Components.Cable!.EndNodeOffset);
        // The resting shape in Edit mode, which the picking ray also meets.
        Assert.Equal(new(4, 3, 0), node.Runtime.Cable!.Points[^1]);
        node.AddMeshRenderer(null, null!);
        var hits = JsonSerializer.SerializeToNode(new SceneRays(Assets).Cast(scene, new(new(0, 2, 5), -Vector3.UnitZ), RaycastPrecision.Triangles, 20, false, false))!["hits"]!.AsArray();
        Assert.Equal(node.Id.ToString(), Assert.Single(hits)!["nodeId"]!.ToString());
    }

    [Fact]
    public void A_world_canvas_is_edited_by_its_surface_and_picked_by_its_quad()
    {
        var component = ComponentEditing.Find("worldCanvas");
        Assert.Equal("UI", ComponentEditing.Category(component));
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Screen"));
        ComponentEditing.AddDefault(node, component, Assets);
        Assert.Superset(new HashSet<string> { "width", "height", "curvature", "brightness", "reach" }, Shown());
        // Half a metre right of the middle, on the quad and nothing else.
        Assert.Equal("Screen", Pick(new(0.5f, 0, 3)));
        Assert.Null(Pick(new(1, 0, 3)));

        component.Set(node, new JsonObject { ["surface"] = "Mesh", ["shading"] = "Lit", ["interactive"] = false }, Assets);
        Assert.Empty(Shown().Intersect(["width", "height", "curvature", "brightness", "reach", "blockedBy", "pressAction", "lockOnPress", "showPointer"]));
        Assert.Throws<ArgumentException>(() => component.Set(node, new JsonObject { ["pixelWidth"] = 9000 }, Assets));

        HashSet<string> Shown()
        {
            var settings = component.Serialize(component.Get(node)!);
            return [.. component.Fields.Select(field => field.Name).Where(name => EditorApp.ShowsField(node, component, name, settings))];
        }
        string? Pick(Vector3 from) => JsonSerializer.SerializeToNode(new SceneRays(Assets).Cast(scene, new(from, -Vector3.UnitZ), RaycastPrecision.Triangles, 20, false, false))!
            ["hits"]!.AsArray().SingleOrDefault()?["Name"]?.ToString();
    }

    [Fact]
    public void The_wind_zone_inspector_shows_only_what_its_mode_uses()
    {
        var component = ComponentEditing.Find("windZone");
        var node = new Node("Fan");
        ComponentEditing.AddDefault(node, component, Assets);
        string[] gusts = ["gustiness", "gustFrequency", "turbulence", "layerMask"];
        Assert.Equal(["mode", "size", "direction", "strength", "falloff", .. gusts], Shown());
        component.Set(node, new JsonObject { ["mode"] = "Radial" }, Assets);
        Assert.Equal(["mode", "radius", "strength", "falloff", .. gusts], Shown());
        component.Set(node, new JsonObject { ["mode"] = "Vortex", ["lift"] = 2 }, Assets);
        Assert.Equal(["mode", "radius", "height", "strength", "falloff", "lift", "pull", .. gusts], Shown());
        Assert.Equal(2, node.Components!.WindZone!.Lift);
        Assert.Throws<ArgumentException>(() => component.Set(node, new JsonObject { ["falloff"] = 2 }, Assets));

        string[] Shown()
        {
            var settings = component.Serialize(component.Get(node)!);
            return [.. component.Fields.Select(field => field.Name).Where(name => EditorApp.ShowsField(node, component, name, settings))];
        }
    }

    [Fact]
    public void Add_component_attaches_the_defaults_at_once_and_the_mesh_renderer_reports_its_driver()
    {
        var cube = new Node("Cube") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" } } };

        ComponentEditing.AddDefault(cube, ComponentEditing.Find("cloth"), Assets);

        Assert.Equal(new ClothSettings(), cube.Components!.Cloth);
        Assert.Equal("builtin:Cube", cube.Components.MeshRenderer!.Mesh);
        Assert.Equal("Cloth", ComponentEditing.MeshDriver(cube.Components));
    }

    [Fact]
    public void The_menu_explains_why_a_component_cannot_be_added()
    {
        var cloth = ComponentEditing.Find("cloth");
        var node = new Node("Flag");
        Assert.Null(ComponentEditing.Unavailable(node, cloth, Assets));

        node.Components = new() { SoftBody = new() };
        Assert.Equal("Soft body already drives this node's surface.", ComponentEditing.Unavailable(node, cloth, Assets));
        Assert.Throws<ArgumentException>(() => ComponentEditing.AddDefault(node, cloth, Assets));
        Assert.Equal("Already on this node.", ComponentEditing.Unavailable(node, ComponentEditing.Find("softBody"), Assets));
        Assert.NotNull(ComponentEditing.Unavailable(node, ComponentEditing.Find("ripple"), Assets));

        var empty = new Node("Empty");
        Assert.NotNull(ComponentEditing.Unavailable(empty, ComponentEditing.Find("material"), Assets));
        Assert.Null(ComponentEditing.Unavailable(empty, ComponentEditing.Find("animator"), Assets));
        Assert.NotNull(ComponentEditing.Unavailable(new Node("Car") { Components = new() { Body = new() } }, ComponentEditing.Find("vehicle"), Assets));
    }

    [Fact]
    public void Every_component_has_a_menu_group_and_appears_once()
    {
        var order = ComponentEditing.MenuOrder;
        Assert.Equal(ComponentEditing.Types.Length, order.Distinct().Count());
        Assert.All(order, type => Assert.Contains(ComponentEditing.Category(type), ComponentEditing.Categories));
        Assert.Equal("meshRenderer", order[0].Name);
    }

    [Fact]
    public void Inspector_labels_read_as_sentences_and_asset_keys_as_names()
    {
        Assert.Equal("Ray mask", ComponentEditing.FieldLabel("rayMask"));
        Assert.Equal("Catmull-Rom", ComponentEditing.FieldLabel("CatmullRom"));
        Assert.Equal("End node offset", ComponentEditing.FieldLabel("endNodeOffset"));
        Assert.Equal("Cube (built-in)", ComponentEditing.AssetKeyLabel("builtin:Cube"));
        Assert.Equal("Materials/brass", ComponentEditing.AssetKeyLabel("material:Materials/brass.material.json"));
        Assert.Equal("None", ComponentEditing.AssetKeyLabel(null));
    }

    [Fact]
    public void The_fluid_card_names_units_and_rejects_a_fill_box_beyond_its_particle_cap()
    {
        var fluid = ComponentEditing.Find("fluid");
        Assert.Equal("Particle radius (m)", ComponentEditing.FieldLabel(fluid, "particleRadius"));
        Assert.Equal("Absorption (1/m)", ComponentEditing.FieldLabel(fluid, "absorption"));
        Assert.Equal("Kill box (m)", ComponentEditing.FieldLabel(fluid, "bounds"));
        Assert.Equal("Emission rate (particles/s)", ComponentEditing.FieldLabel(fluid, "emissionRate"));

        var node = new Node("Tank");
        fluid.Set(node, new System.Text.Json.Nodes.JsonObject { ["maxParticles"] = 1000 }, Assets);
        var tooBig = new System.Text.Json.Nodes.JsonObject { ["size"] = new System.Text.Json.Nodes.JsonObject { ["x"] = 2, ["y"] = 2, ["z"] = 2 } };
        Assert.Throws<ArgumentException>(() => fluid.Set(node, tooBig, Assets));
        Assert.Equal(1000, node.Components!.Fluid!.MaxParticles);
        Assert.Equal(Vector3.One, node.Components.Fluid.Size);
    }

    [Fact]
    public void Dynamic_layers_appear_under_rendering_with_neutral_labels_and_need_a_mesh()
    {
        var layers = ComponentEditing.Find("dynamicLayers");
        Assert.Equal("Dynamic layers", layers.Label);
        Assert.Equal("Rendering", ComponentEditing.Category(layers));
        Assert.Equal("Resolution (texels)", ComponentEditing.FieldLabel(layers, "resolution"));
        Assert.Equal("UV set", ComponentEditing.FieldLabel(layers, "uv"));
        Assert.Equal("Layers", ComponentEditing.FieldLabel(layers, "layers"));
        Assert.Equal("Needs a Mesh renderer with a mesh.", ComponentEditing.Unavailable(new Node("Empty"), layers, Assets));

        var cube = new Node("Crate") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" } } };
        Assert.Null(ComponentEditing.Unavailable(cube, layers, Assets));
        ComponentEditing.AddDefault(cube, layers, Assets);
        Assert.Equal(512, cube.Components!.DynamicLayers!.Resolution);
        Assert.Empty(cube.Components.DynamicLayers.Layers);
    }

    [Fact]
    public void Dynamic_layers_validation_rejects_bad_settings_and_keeps_the_node_unchanged()
    {
        var folder = Directory.CreateTempSubdirectory("vultured-dynamic-layers-");
        try
        {
            var assets = new ProjectAssets(folder.FullName);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "AssetFormats", "swatch.png"), assets.TextureFile("rust.png"));
            var type = ComponentEditing.Find("dynamicLayers");
            var node = new Node("Crate") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" } } };
            DynamicLayer Layer(string name) => new() { Name = name, Coverage = 0.5f, Pattern = LayerPattern.Splotches };
            JsonObject Patch(object value) => new() { ["layers"] = JsonSerializer.SerializeToNode(value, Workspace.Json) };

            var good = (DynamicLayersSettings)type.Set(node, new JsonObject
            {
                ["resolution"] = 256, ["uv"] = nameof(SurfaceUvSet.Uv0),
                ["layers"] = JsonSerializer.SerializeToNode(new[] { Layer("Rust") with { Texture = "rust.png", Tiling = 8 }, Layer("Moss") }, Workspace.Json),
            }, assets);
            Assert.Equal(256, good.Resolution);
            Assert.Equal(["Rust", "Moss"], good.Layers.Select(layer => layer.Name));
            Assert.Same(good, node.Components!.DynamicLayers);
            ComponentEditing.ValidateScene(SceneWith(node), assets);

            Assert.Throws<ArgumentException>(() => type.Set(node, new JsonObject { ["resolution"] = 32 }, assets));
            Assert.Throws<ArgumentException>(() => type.Set(node, Patch(Enumerable.Range(0, 6).Select(i => Layer($"L{i}")).ToArray()), assets));
            var missing = Assert.Throws<ArgumentException>(() => type.Set(node, Patch(new[] { Layer("Lost") with { Texture = "missing.png" } }), assets));
            Assert.Contains("missing.png", missing.Message);
            Assert.Same(good, node.Components.DynamicLayers);

            // JSON cannot carry NaN, so a script or a hand-edited scene is the way it arrives: scene validation catches it.
            node.Components = node.Components with { DynamicLayers = good with { Layers = [Layer("Bad") with { Color = new Vector4(float.NaN, 0, 0, 1) }] } };
            var nan = Assert.Throws<ArgumentException>(() => type.Validate(node, assets));
            Assert.Contains("Bad", nan.Message);
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        static Scene SceneWith(Node node)
        {
            var scene = new Scene();
            scene.Root.Add(node);
            return scene;
        }
    }

    [Fact]
    public void Masks_are_summarised_by_name()
    {
        string Name(int bit) => $"L{bit}";
        Assert.Equal("Everything", EditorWidgets.MaskSummary(0xFF, 8, Name));
        Assert.Equal("Everything", EditorWidgets.MaskSummary(uint.MaxValue, 32, Name));
        Assert.Equal("Nothing", EditorWidgets.MaskSummary(0, 8, Name));
        Assert.Equal("L0, L3", EditorWidgets.MaskSummary(0b1001, 8, Name));
        Assert.Equal("3 of 8", EditorWidgets.MaskSummary(0b111, 8, Name));
    }

    [Fact]
    public void Rotations_are_edited_in_degrees_and_round_trip()
    {
        var rotation = Quaternion.CreateFromYawPitchRoll(float.DegreesToRadians(30), float.DegreesToRadians(-20), float.DegreesToRadians(45));
        var degrees = EditorWidgets.EulerDegrees(rotation);
        Assert.Equal(new Vector3(-20, 30, 45), degrees, new Vector3Comparer(1e-3f));
        var back = EditorWidgets.FromEulerDegrees(degrees);
        Assert.True(MathF.Abs(Quaternion.Dot(rotation, back)) > 0.99999f);
    }

    [Fact]
    public void Delete_has_a_default_shortcut_and_every_command_a_distinct_one()
    {
        var preferences = new EditorPreferences();
        Assert.Equal(new EditorShortcut(ImGuiNET.ImGuiKey.Delete), preferences.Shortcut(EditorCommand.Delete));
        var shortcuts = Enum.GetValues<EditorCommand>().Select(preferences.Shortcut).ToArray();
        Assert.Equal(shortcuts.Length, shortcuts.Distinct().Count());
    }

    private sealed class Vector3Comparer(float tolerance) : IEqualityComparer<Vector3>
    {
        public bool Equals(Vector3 a, Vector3 b) => Vector3.Distance(a, b) <= tolerance;
        public int GetHashCode(Vector3 value) => 0;
    }
}
