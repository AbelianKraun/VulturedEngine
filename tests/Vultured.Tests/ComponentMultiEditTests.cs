using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;
using Vultured.Logic;

namespace Vultured.Tests;

/// <summary>Editing several nodes at once, copied values and component presets, on a project on disk.</summary>
public sealed class ComponentMultiEditTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-multiedit-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public ComponentMultiEditTests()
    {
        _project = new Workspace(_path);
        Directory.CreateDirectory(_project.Assets);
        _assets = new ProjectAssets(_project.Assets);
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private static (Scene Scene, Node[] Lamps, EditHistory History, ComponentCard Card) Lamps(params float[] intensities)
    {
        var scene = SceneEditing.NewScene(demo: false);
        var lamps = intensities.Select((intensity, index) =>
            new Node($"Lamp {index}") { Components = new() { PointLight = new() { Intensity = intensity } } }).ToArray();
        foreach (var lamp in lamps) scene.Root.Add(lamp);
        return (scene, lamps, new EditHistory(scene), new ComponentCard([.. lamps.Select(lamp => lamp.Id)], ComponentEditing.Find("pointLight")));
    }

    [Fact]
    public void A_drag_on_several_nodes_is_one_undo_step_that_restores_each()
    {
        var (scene, lamps, history, card) = Lamps(1, 2, 3);

        foreach (var value in new[] { 5f, 6f, 7f }) Assert.True(card.Edit(lamps, "intensity", value, _assets, history));

        Assert.All(lamps, lamp => Assert.Equal(7, lamp.Components!.PointLight!.Intensity));
        Assert.Equal("Change Point light intensity of 3 objects", Assert.Single(history.Steps).Name);
        history.Jump(0, scene, json => scene = Workspace.Decode(json));
        Assert.Equal([1f, 2f, 3f], lamps.Select(lamp => SceneEditing.Find(scene, lamp.Id).Components!.PointLight!.Intensity));
        history.Jump(1, scene, json => scene = Workspace.Decode(json));
        Assert.All(lamps, lamp => Assert.Equal(7, SceneEditing.Find(scene, lamp.Id).Components!.PointLight!.Intensity));
    }

    [Fact]
    public void Giving_up_what_was_typed_returns_each_node_to_its_own_value()
    {
        var (scene, lamps, history, card) = Lamps(4, 9, 4);
        card.Edit(lamps, "range", 5f, _assets, history);
        card.EndGesture();
        card.Edit(lamps, "intensity", 7f, _assets, history);
        card.Edit(lamps, "intensity", 70f, _assets, history);

        Assert.True(card.Cancel("intensity"));
        history.CancelGesture(scene, json => scene = Workspace.Decode(json));

        Assert.Equal([4f, 9f, 4f], Read(light => light.Intensity));
        Assert.Equal([5f, 5f, 5f], Read(light => light.Range));
        Assert.Single(history.Steps);
        Assert.False(history.CanRedo);

        // Nothing typed, nothing to give up: the earlier edit stays.
        Assert.False(card.Cancel("range"));

        float[] Read(Func<PointLightSettings, float> value) => [.. lamps.Select(lamp => value(SceneEditing.Find(scene, lamp.Id).Components!.PointLight!))];
    }

    [Fact]
    public void A_value_one_node_refuses_is_written_to_none_and_names_that_node()
    {
        var scene = SceneEditing.NewScene(demo: false);
        var free = new Node("Free") { Components = new() { Camera = new() { Near = 0.1f, Far = 100 } } };
        var tight = new Node("Tight") { Components = new() { Camera = new() { Near = 5, Far = 100 } } };
        scene.Root.Add(free);
        scene.Root.Add(tight);
        var history = new EditHistory(scene);

        Assert.False(new ComponentCard([free.Id, tight.Id], ComponentEditing.Find("camera")) is var card
            && card.Edit([free, tight], "far", 2f, _assets, history));

        Assert.StartsWith("Tight: ", card.Rejected!.Message);
        Assert.Equal(100, free.Components!.Camera!.Far);
        Assert.Empty(history.Steps);
    }

    [Fact]
    public void Mixed_values_are_found_by_field_and_axis_and_follow_the_nodes()
    {
        var (_, lamps, history, card) = Lamps(1, 1);
        Assert.Empty(card.Mixed(lamps));

        card.Edit([lamps[1]], "intensity", 4f, _assets, history);
        Assert.Equal(["intensity"], card.Mixed(lamps));

        card.Edit(lamps, "intensity", 4f, _assets, history);
        Assert.Empty(card.Mixed(lamps));

        var first = new Node("A") { Components = new() { Body = new() { BoxSize = new(1, 2, 3) } } };
        var second = new Node("B") { Components = new() { Body = new() { BoxSize = new(1, 5, 3) } } };
        Assert.Equal(["boxSize", "boxSize.y"], new ComponentCard([first.Id, second.Id], ComponentEditing.Find("body")).Mixed([first, second]).Order());
    }

    [Fact]
    public void Editing_one_axis_keeps_the_others_of_each_node_unless_the_value_is_given_whole()
    {
        var first = new Node("A") { Components = new() { Body = new() { BoxSize = new(1, 2, 3) } } };
        var second = new Node("B") { Components = new() { Body = new() { BoxSize = new(4, 5, 6) } } };
        var scene = SceneEditing.NewScene(demo: false);
        scene.Root.Add(first);
        scene.Root.Add(second);
        var history = new EditHistory(scene);
        var card = new ComponentCard([first.Id, second.Id], ComponentEditing.Find("body"));

        Assert.True(card.Edit([first, second], "boxSize", Json(new Vector3(9, 2, 3)), _assets, history));
        Assert.Equal(new Vector3(9, 2, 3), first.Components!.Body!.BoxSize);
        Assert.Equal(new Vector3(9, 5, 6), second.Components!.Body!.BoxSize);

        Assert.True(card.Edit([first, second], "boxSize", Json(new Vector3(9, 2, 3)), _assets, history, whole: true));
        Assert.Equal(new Vector3(9, 2, 3), second.Components!.Body!.BoxSize);
    }

    /// <summary>The fields that the shadow and touch control features added are ordinary fields here.</summary>
    [Fact]
    public void Shadow_and_touch_control_fields_are_edited_together_and_kept_by_presets()
    {
        var scene = SceneEditing.NewScene(demo: false);
        Node[] spots = [Spot(0.1f), Spot(0.4f)];
        Node[] sticks = [Stick("Move"), Stick("Look")];
        var history = new EditHistory(scene);
        var spot = new ComponentCard([.. spots.Select(node => node.Id)], ComponentEditing.Find("spotLight"));
        var stick = new ComponentCard([.. sticks.Select(node => node.Id)], ComponentEditing.Find("widget"));

        Assert.Contains("shadowSoftness", spot.Mixed(spots));
        Assert.Contains("control", stick.Mixed(sticks));
        Assert.True(spot.Edit(spots, "shadowSoftness", 0.2f, _assets, history));
        Assert.True(spot.Edit(spots, "castShadows", true, _assets, history));
        Assert.True(stick.Edit(sticks, "control", "Steer", _assets, history));
        Assert.False(spot.Edit(spots, "shadowBias", 17f, _assets, history));
        Assert.All(spots, node => Assert.Equal((true, 0.2f, 1f),
            (node.Components!.SpotLight!.CastShadows, node.Components.SpotLight.ShadowSoftness, node.Components.SpotLight.ShadowBias)));
        Assert.All(sticks, node => Assert.Equal("Steer", node.Components!.Widget!.Control));

        ComponentPresets.Save(_assets, "Stage", spot.Type, spots[0].Components!.SpotLight!, overwrite: false);
        var node = new Node("New");
        spot.Type.Set(node, ComponentPresets.Find(_assets, "Stage").Values, _assets);
        Assert.Equal(spots[0].Components!.SpotLight, node.Components!.SpotLight);

        Node Spot(float softness) => scene.Root.Add(new Node("Spot") { Components = new() { SpotLight = new() { ShadowSoftness = softness } } });
        Node Stick(string control) => scene.Root.Add(new Node("Stick") { Components = new() { Widget = new() { Kind = WidgetKind.TouchStick, Control = control } } });
    }

    [Fact]
    public void Cards_can_tell_a_change_by_the_settings_object_because_none_is_written_in_place()
    {
        foreach (var type in ComponentEditing.Types)
            Assert.DoesNotContain(type.DataType.GetProperties(), property => property.SetMethod is { IsPublic: true } set
                && !set.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit)));
    }

    [Fact]
    public void A_card_has_a_value_for_every_switch_and_number_that_a_scene_file_leaves_out()
    {
        foreach (var type in ComponentEditing.Types)
        {
            var node = new Node("Node");
            type.Assign(node, type.Default);
            var shown = new ComponentCard([node.Id], type).Read([node])!;
            Assert.All(type.Fields.Where(field => field.Type.IsValueType && Nullable.GetUnderlyingType(field.Type) is null),
                field => Assert.True(shown[field.Name] is not null, $"{type.Name}.{field.Name}"));
        }
    }

    [Fact]
    public void A_card_reads_its_settings_again_only_after_a_change()
    {
        var scene = new Scene();
        Node[] lamps = [scene.Root.Add(new Node("Lamp") { Components = new() { SpotLight = new() } })];
        var card = new ComponentCard([lamps[0].Id], ComponentEditing.Find("spotLight"));

        var shown = card.Read(lamps)!;
        Assert.Same(shown, card.Read(lamps));
        shown["intensity"] = 12f;
        Assert.NotEqual(12f, card.Unedited["intensity"]!.GetValue<float>());
        var unedited = card.Read(lamps)!;
        Assert.True(JsonNode.DeepEquals(card.Unedited, unedited));

        Assert.True(card.Edit(lamps, "intensity", 12f, _assets, history: null));
        Assert.Equal(12f, card.Read(lamps)!["intensity"]!.GetValue<float>());
        Assert.False(card.Edit(lamps, "shadowBias", 17f, _assets, history: null));
        Assert.Equal(17f, card.Read(lamps)!["shadowBias"]!.GetValue<float>());
        lamps[0].Components = new() { SpotLight = new() { Intensity = 3 } };
        Assert.Equal((3f, null), (card.Read(lamps)!["intensity"]!.GetValue<float>(), card.Rejected));
    }

    [Fact]
    public void Transform_drags_are_relative_and_typed_numbers_are_absolute()
    {
        var first = new Node("A");
        var second = new Node("B");
        first.Transform.Position = new(1, 0, 0);
        second.Transform.Position = new(10, 5, 0);
        second.Transform.Scale = new(2);
        second.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f);
        Node[] nodes = [first, second];
        Assert.Equal(0b011, TransformEditing.Mixed(nodes, TransformPart.Position));

        TransformEditing.Change(nodes, TransformPart.Position, new(3, 0, 0), typed: false);
        Assert.Equal(new Vector3(12, 5, 0), second.Transform.Position);
        TransformEditing.Change(nodes, TransformPart.Position, new(4, 0, 0), typed: true);
        Assert.Equal(new Vector3(4, 5, 0), second.Transform.Position);
        TransformEditing.Change(nodes, TransformPart.Scale, new(1.5f, 1, 1), typed: false);
        Assert.Equal(new Vector3(2.5f, 2, 2), second.Transform.Scale);

        TransformEditing.Change(nodes, TransformPart.Rotation, new(0, 90, 0), typed: false);
        var expected = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f + MathF.PI / 2);
        Assert.Equal(1, MathF.Abs(Quaternion.Dot(expected, second.Transform.Rotation)), 4);
        Assert.Throws<ArgumentException>(() => TransformEditing.Change(nodes, TransformPart.Scale, new(float.NaN, 1, 1), typed: true));
    }

    [Fact]
    public void Copied_values_paste_onto_the_same_component_or_as_a_new_one()
    {
        var (_, lamps, _, _) = Lamps(3, 1);
        var type = ComponentEditing.Find("pointLight");
        var copied = ValueClip.Parse(new ValueClip(ClipKind.Component, type.Name, type.Serialize(type.Get(lamps[0])!)).Write())!;
        Assert.Equal((ClipKind.Component, "pointLight"), (copied.Kind, copied.Of));
        var bare = new Node("Bare");

        ComponentEditing.Apply([lamps[1], bare], type, copied.Value.AsObject(), _assets);

        Assert.Equal(lamps[0].Components!.PointLight, lamps[1].Components!.PointLight);
        Assert.Equal(lamps[0].Components!.PointLight, bare.Components!.PointLight);

        lamps[0].Transform.Position = new(1, 2, 3);
        lamps[0].Transform.Scale = new(4);
        TransformEditing.Paste([bare], ValueClip.Parse(new ValueClip(ClipKind.Transform, "", TransformEditing.Copy(lamps[0])).Write())!.Value.AsObject());
        Assert.Equal(lamps[0].Transform.Matrix, bare.Transform.Matrix);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("some text")]
    [InlineData("{\"vulturedValues\":")]
    [InlineData("{\"vulturedValues\":3,\"value\":{}}")]
    [InlineData("{\"vulturedValues\":\"Component\",\"of\":\"body\",\"value\":3}")]
    [InlineData("{\"vulturedValues\":\"Component\",\"of\":\"body\"}")]
    public void Other_clipboard_text_is_not_a_copied_value(string? text) => Assert.Null(ValueClip.Parse(text));

    [Fact]
    public void A_single_field_fits_fields_of_the_same_kind()
    {
        string Kind(string component, string field) =>
            ComponentEditing.Find(component) is var type ? ValueClip.FieldKind(type, type.Fields.Single(candidate => candidate.Name == field)) : "";
        Assert.Equal(Kind("pointLight", "color"), Kind("directionalLight", "color"));
        Assert.Equal(Kind("pointLight", "intensity"), Kind("body", "mass"));
        Assert.NotEqual(Kind("pointLight", "color"), Kind("body", "boxSize"));
        Assert.NotEqual(Kind("particles", "coneAngle"), Kind("pointLight", "intensity"));
    }

    [Fact]
    public void Script_fields_edit_every_node_and_report_what_differs()
    {
        const string type = "Scripts.Mover";
        var speed = new ScriptField("Speed", ScriptFieldKind.Float) { Default = 1f };
        var offset = new ScriptField("Offset", ScriptFieldKind.Vector3) { Default = Json(Vector3.Zero) };
        var scene = SceneEditing.NewScene(demo: false);
        Node[] nodes = [scene.Root.Add(new Node("A")), scene.Root.Add(new Node("B"))];
        foreach (var node in nodes) node.Behaviours.Add(type);

        ScriptFieldEditing.Set(scene, nodes[1], type, offset, Json(new Vector3(0, 7, 0)), _assets);
        ScriptFieldEditing.Set(scene, nodes[1], type, speed, 3f, _assets);
        Assert.Equal(["Offset", "Offset.y"], ScriptFieldEditing.Mixed(nodes, type, offset).Order());

        ScriptFieldEditing.Set(scene, nodes, type, offset, Json(new Vector3(2, 0, 0)), _assets);
        Assert.Equal(7, ScriptFieldEditing.Value(nodes[1], type, offset)!["y"]!.GetValue<float>());
        Assert.Equal(2, ScriptFieldEditing.Value(nodes[1], type, offset)!["x"]!.GetValue<float>());
        Assert.Equal(["Offset", "Offset.y"], ScriptFieldEditing.Mixed(nodes, type, offset).Order());

        // Pasting brings the saved values over and puts the others back to the script's default.
        ScriptFieldEditing.Paste(scene, [nodes[1]], type, [speed, offset], ScriptFieldEditing.Copy(nodes[0], type, [speed, offset]), _assets);
        Assert.Empty(ScriptFieldEditing.Mixed(nodes, type, speed));
        Assert.Empty(ScriptFieldEditing.Mixed(nodes, type, offset));
    }

    /// <summary>Sprites and force zones are ordinary cards; a constraint names nodes inside a list, which a preset must not carry.</summary>
    [Fact]
    public void Sprites_force_zones_and_constraints_are_edited_together_and_kept_by_presets()
    {
        var scene = SceneEditing.NewScene(demo: false);
        var history = new EditHistory(scene);
        Node[] sprites =
        [
            Add(new() { Sprite = new() { Pivot = new(0.5f, 0), Borders = new(1, 2, 3, 4), Mode = SpriteDrawMode.Sliced, Region = "a" } }),
            Add(new() { Sprite = new() { Pivot = new(0.5f, 1), Borders = new(1, 9, 3, 4), Mode = SpriteDrawMode.Sliced, Region = "b" } }),
            Add(new() { Sprite = new() { Mode = SpriteDrawMode.Sliced } }),
        ];
        var sprite = Card("sprite", sprites);
        Assert.Contains("pivot", sprite.Mixed(sprites));
        Assert.True(sprite.Edit(sprites[..2], "borders", JsonSerializer.SerializeToNode(new Vector4(5, 2, 3, 4), Workspace.Json), _assets, history));
        Assert.True(sprite.Edit(sprites, "pivot", JsonSerializer.SerializeToNode(new Vector2(0.25f, 0), Workspace.Json), _assets, history));
        Assert.True(sprite.Edit(sprites, "sortingLayer", "Front", _assets, history));
        Assert.False(sprite.Edit(sprites, "pixelsPerUnit", -1f, _assets, history));
        // A sprite without a pivot of its own takes the whole value; the others keep their Y.
        Assert.Equal([new(0.25f, 0), new(0.25f, 1), new(0.25f, 0)], sprites.Select(node => node.Components!.Sprite!.Pivot!.Value));
        Assert.Equal([new Vector4(5, 2, 3, 4), new Vector4(5, 9, 3, 4), null], sprites.Select(node => node.Components!.Sprite!.Borders));
        Assert.Equal(["a", "b", null], sprites.Select(node => node.Components!.Sprite!.Region));
        Assert.All(sprites, node => Assert.Equal(("Front", 100f), (node.Components!.Sprite!.SortingLayer, node.Components.Sprite.PixelsPerUnit)));
        Assert.Equal(sprites[1].Components!.Sprite, Preset("Card", sprite.Type, sprites[1].Components!.Sprite!).Sprite);

        Node[] zones = [Add(new() { ForceZone = new() { Size = new(1, 2, 3) } }), Add(new() { ForceZone = new() { Size = new(4, 5, 6) } })];
        var zone = Card("forceZone", zones);
        Assert.True(zone.Edit(zones, "size", JsonSerializer.SerializeToNode(new Vector3(9, 2, 3), Workspace.Json), _assets, history));
        Assert.True(zone.Edit(zones, "mode", nameof(ForceZoneMode.Conveyor), _assets, history));
        Assert.Equal([new(9, 2, 3), new(9, 5, 6)], zones.Select(node => node.Components!.ForceZone!.Size));
        Assert.All(zones, node => Assert.Equal(ForceZoneMode.Conveyor, node.Components!.ForceZone!.Mode));
        Assert.Equal(JsonSerializer.Serialize(zones[1].Components!.ForceZone, Workspace.Json),
            JsonSerializer.Serialize(Preset("Belt", zone.Type, zones[1].Components!.ForceZone!).ForceZone, Workspace.Json));

        var grip = Add(new());
        var animator = ComponentEditing.Find("animator");
        var copy = Preset("Reach", animator, new AnimatorSettings
        {
            Constraints = [new() { Name = "Hand", Bone = "hand", Weight = 0.5f, TargetNode = grip.Id.ToString(), PoleNode = grip.Id.ToString() }],
        }).Animator!;
        Assert.Equal(("Hand", 0.5f, null, null), Assert.Single(copy.Constraints!) is var hand ? (hand.Name, hand.Weight, hand.TargetNode, hand.PoleNode) : default);

        Node Add(NodeComponents components) => scene.Root.Add(new Node("Node") { Components = components });
        ComponentCard Card(string type, Node[] nodes) => new([.. nodes.Select(node => node.Id)], ComponentEditing.Find(type));
        NodeComponents Preset(string name, ComponentType type, object settings)
        {
            ComponentPresets.Save(_assets, name, type, settings, overwrite: false);
            var node = new Node("New");
            type.Set(node, ComponentPresets.Find(_assets, name).Values, _assets);
            return node.Components!;
        }
    }

    [Fact]
    public void A_preset_leaves_out_the_nodes_named_in_cutscene_steps_and_graph_values()
    {
        var target = new Node("Target");
        var id = target.Id.ToString();
        var cutscene = ComponentPresets.Save(_assets, "Intro", ComponentEditing.Find("cutscene"), new CutsceneSettings
        {
            Steps = [new() { Action = CutsceneAction.Move, TargetNode = id, ToNode = id, Seconds = 3 }],
        }, overwrite: false);
        var step = Assert.Single(cutscene.Values.Deserialize<CutsceneSettings>(Workspace.Json)!.Steps);
        Assert.Equal((3, null, null), (step.Seconds, step.TargetNode, step.ToNode));

        foreach (var name in new[] { "stateMachine", "behaviourTree" })
        {
            object settings = name == "stateMachine" ? new StateMachineSettings().With("prey", target).With("speed", 2f)
                : new BehaviourTreeSettings().With("prey", target).With("speed", 2f);
            var values = ComponentPresets.Save(_assets, name, ComponentEditing.Find(name), settings, overwrite: false).Values["values"]!.AsObject();
            Assert.Equal(["speed"], values.Select(pair => pair.Key));
        }
    }

    [Fact]
    public void Every_component_field_that_names_a_node_is_known_to_prefabs_and_presets()
    {
        foreach (var type in ComponentEditing.Types)
            Assert.Equal(type.Fields.Where(field => field.Type == typeof(string) && (field.Name.EndsWith("Node", StringComparison.Ordinal) || field.Name is "bodyA" or "bodyB"))
                .Select(field => field.Name).Order(), PrefabAssets.NodeReferences(type.Section, new JsonObject()).Select(slot => slot.Key).Order());
    }

    [Fact]
    public void A_preset_survives_the_disk_and_leaves_node_references_out()
    {
        var target = new Node("Target");
        var type = ComponentEditing.Find("electricArc");
        var arc = (ElectricArcSettings)type.Default with { EndNode = target.Id.ToString() };

        var saved = ComponentPresets.Save(_assets, "Warm arc", type, arc, overwrite: false);

        Assert.Equal("Presets/Warm arc.preset.json", saved.Key);
        var read = ComponentPresets.Find(new ProjectAssets(_project.Assets), "warm arc");
        Assert.Equal((saved.Name, type, false), (read.Name, read.Type, read.Default));
        Assert.True(JsonNode.DeepEquals(saved.Values, read.Values));
        Assert.DoesNotContain("endNode", read.Values.Select(value => value.Key));

        Assert.Throws<IOException>(() => ComponentPresets.Save(_assets, "Warm arc", type, arc, overwrite: false));
        var light = ComponentEditing.Find("pointLight");
        Assert.Throws<ArgumentException>(() => ComponentPresets.Save(_assets, "Warm arc", light, light.Default, overwrite: true));
        Assert.Throws<ArgumentException>(() => ComponentPresets.Save(_assets, "../out", light, light.Default, overwrite: true));
    }

    [Fact]
    public void A_new_component_starts_from_the_default_preset()
    {
        var type = ComponentEditing.Find("pointLight");
        var warm = ComponentPresets.Save(_assets, "Warm", type, new PointLightSettings { Intensity = 42 }, overwrite: false);
        var cold = ComponentPresets.Save(_assets, "Cold", type, new PointLightSettings { Intensity = 7 }, overwrite: false);
        ComponentPresets.SetDefault(_assets, type, warm);
        ComponentPresets.SetDefault(_assets, type, cold);
        Assert.Equal("Cold", Assert.Single(ComponentPresets.List(_assets), preset => preset.Default).Name);

        var node = new Node("Lamp");
        ComponentEditing.AddDefault(node, type, _assets);
        Assert.Equal(7, node.Components!.PointLight!.Intensity);

        // Saving over the default keeps it the default.
        ComponentPresets.Save(_assets, "Cold", type, new PointLightSettings { Intensity = 8 }, overwrite: true);
        Assert.Equal(8, ComponentPresets.DefaultFor(type, _assets)!.Values["intensity"]!.GetValue<float>());

        ComponentPresets.SetDefault(_assets, type, null);
        var plain = new Node("Plain");
        ComponentEditing.AddDefault(plain, type, _assets);
        Assert.Equal(new PointLightSettings(), plain.Components!.PointLight);
    }

    [Fact]
    public void A_default_preset_that_does_not_fit_gives_way_to_the_built_in_values()
    {
        var type = ComponentEditing.Find("pointLight");
        ComponentPresets.SetDefault(_assets, type, ComponentPresets.Save(_assets, "Broken", type, new PointLightSettings { Intensity = -1 }, overwrite: false));
        var node = new Node("Lamp");
        ComponentEditing.AddDefault(node, type, _assets);
        Assert.Equal(new PointLightSettings(), node.Components!.PointLight);
    }

    [Fact]
    public void A_damaged_preset_does_not_hide_the_others()
    {
        var type = ComponentEditing.Find("pointLight");
        ComponentPresets.Save(_assets, "Good", type, type.Default, overwrite: false);
        foreach (var (name, text) in new[] { ("a", "{"), ("b", "[]"), ("c", "{\"component\":\"gone\"}"), ("d", "{\"component\":\"pointLight\"}") })
            File.WriteAllText(Path.Combine(_project.Assets, name + ProjectAssets.PresetExtension), text);
        Assert.Equal("Good", Assert.Single(ComponentPresets.List(_assets)).Name);
    }

    [Fact]
    public async Task The_cli_edits_several_nodes_and_manages_presets()
    {
        Directory.CreateDirectory(Path.Combine(_path, "Scenes"));
        _project.CreateScene("Main", demo: false);
        var ids = new List<string>();
        foreach (var name in new[] { "A", "B" })
            ids.Add((await Call("node_add", new { scene = "Main", name })).GetProperty("changed").GetProperty("id").GetString()!);

        var set = await Call("component_set", new { scene = "Main", nodeIds = ids, component = "pointLight", settings = new { intensity = 12 } });
        Assert.Equal(2, set.GetProperty("changed").GetProperty("nodes").GetArrayLength());
        await Call("preset_save", new { scene = "Main", nodeId = ids[0], component = "pointLight", name = "Lamp", @default = true });
        await Call("component_set", new { scene = "Main", nodeId = ids[0], component = "pointLight", settings = new { intensity = 1 } });
        await Call("component_remove", new { scene = "Main", nodeId = ids[1], component = "pointLight" });

        await Call("preset_apply", new { scene = "Main", nodeIds = ids, preset = "Lamp" });
        Assert.Equal([12f, 12f], Intensities());

        await Call("component_remove", new { scene = "Main", nodeIds = ids, component = "pointLight" });
        await Call("component_set", new { scene = "Main", nodeId = ids[0], component = "pointLight", settings = new { range = 3 } });
        Assert.Equal((12, 3), (Light(ids[0])!.Intensity, Light(ids[0])!.Range));

        var listed = (await Call("preset_list", new { component = "pointLight" })).GetProperty("presets");
        Assert.True(Assert.Single(listed.EnumerateArray()).GetProperty("default").GetBoolean());
        await Call("preset_default", new { component = "pointLight" });
        Assert.Null(ComponentPresets.DefaultFor(ComponentEditing.Find("pointLight"), _assets));

        // One bad node changes nothing.
        await Assert.ThrowsAnyAsync<Exception>(() => Call("component_set",
            new { scene = "Main", nodeIds = new[] { ids[0], Guid.NewGuid().ToString() }, component = "pointLight", settings = new { intensity = 99 } }));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("component_set", new { scene = "Main", component = "pointLight" }));
        Assert.Equal(12, Light(ids[0])!.Intensity);

        PointLightSettings? Light(string id) => SceneEditing.Find(_project.Load("Main").Scene, Guid.Parse(id)).Components?.PointLight;
        IEnumerable<float> Intensities() => ids.Select(id => Light(id)!.Intensity);
    }

    [Fact]
    public void Moving_an_asset_updates_the_presets_that_use_it()
    {
        var type = ComponentEditing.Find("audio");
        File.WriteAllBytes(_assets.TextureFile("hum.wav"), new byte[64]);
        ComponentPresets.Save(_assets, "Hum", type, new AudioSourceSettings { Clip = "hum.wav" }, overwrite: false);

        _assets.MoveAsset("hum.wav", "drone.wav");

        Assert.Equal("drone.wav", ComponentPresets.Find(_assets, "Hum").Values["clip"]!.GetValue<string>());
    }

    private static JsonNode Json(Vector3 value) => JsonSerializer.SerializeToNode(value, Workspace.Json)!;

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);
}
