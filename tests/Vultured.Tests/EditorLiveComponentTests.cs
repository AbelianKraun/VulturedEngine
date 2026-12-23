using System.Text.Json.Nodes;
using Vultured.Editor;

namespace Vultured.Tests;

public class EditorLiveComponentTests
{
    private static readonly ProjectAssets Assets = new(".");

    private static (Scene Scene, Node Flag, EditHistory History, ComponentCard Card) ClothScene()
    {
        var scene = SceneEditing.NewScene(demo: false);
        var flag = new Node("Flag") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Plane" }, Cloth = new() } };
        scene.Root.Add(flag);
        return (scene, flag, new EditHistory(scene), new ComponentCard([flag.Id], ComponentEditing.Find("cloth")));
    }

    [Fact]
    public void A_field_change_is_written_to_the_node_at_once()
    {
        var (_, flag, history, card) = ClothScene();

        Assert.True(card.Edit([flag], "stretchCompliance", 0.25f, Assets, history));

        Assert.Equal(0.25f, flag.Components!.Cloth!.StretchCompliance);
        Assert.Equal(0.25f, card.Read([flag])!["stretchCompliance"]!.GetValue<float>());
        Assert.Single(history.Steps);
        Assert.True(history.IsDirty);
    }

    [Fact]
    public void A_drag_is_one_undo_step_and_undo_shows_in_the_card()
    {
        var (scene, flag, history, card) = ClothScene();

        foreach (var value in new[] { 0.1f, 0.2f, 0.3f }) card.Edit([flag], "stretchCompliance", value, Assets, history);
        card.EndGesture();
        card.Edit([flag], "stretchCompliance", 0.9f, Assets, history);
        Assert.Equal(2, history.Steps.Count);

        history.Jump(1, scene, json => scene = Workspace.Decode(json));
        var restored = SceneEditing.Find(scene, card.Nodes[0]);
        Assert.Equal(0.3f, card.Read([restored])!["stretchCompliance"]!.GetValue<float>());

        history.Jump(0, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(0f, card.Read([SceneEditing.Find(scene, card.Nodes[0])])!["stretchCompliance"]!.GetValue<float>());
    }

    [Fact]
    public void Another_edit_between_two_changes_of_a_field_splits_the_undo_steps()
    {
        var (_, flag, history, card) = ClothScene();

        card.Edit([flag], "stretchCompliance", 0.1f, Assets, history);
        history.EndGesture();
        card.Edit([flag], "stretchCompliance", 0.2f, Assets, history);

        Assert.Equal(2, history.Steps.Count);
    }

    [Fact]
    public void An_invalid_value_is_flagged_and_not_written()
    {
        var (_, flag, history, card) = ClothScene();

        Assert.False(card.Edit([flag], "bendCompliance", -5f, Assets, history));

        Assert.Equal(1000f, flag.Components!.Cloth!.BendCompliance);
        Assert.Empty(history.Steps);
        Assert.Equal("bendCompliance", card.Rejected!.Field);
        Assert.Equal(-5f, card.Read([flag])!["bendCompliance"]!.GetValue<float>());

        Assert.True(card.Edit([flag], "bendCompliance", 20f, Assets, history));
        Assert.Null(card.Rejected);
        Assert.Equal(20f, flag.Components!.Cloth!.BendCompliance);
    }

    [Fact]
    public void The_card_shows_a_change_made_outside_it_and_drops_a_stale_refusal()
    {
        var (_, flag, history, card) = ClothScene();
        card.Edit([flag], "bendCompliance", -5f, Assets, history);

        // The CLI and MCP component_set path.
        ComponentEditing.Find("cloth").Set(flag, new JsonObject { ["density"] = 0.75f }, Assets);

        var shown = card.Read([flag])!;
        Assert.Equal(0.75f, shown["density"]!.GetValue<float>());
        Assert.Equal(1000f, shown["bendCompliance"]!.GetValue<float>());
        Assert.Null(card.Rejected);

        ComponentEditing.Find("cloth").Remove(flag);
        Assert.Null(card.Read([flag]));
    }

    [Fact]
    public void Every_component_the_menu_offers_can_be_added()
    {
        var scene = SceneEditing.NewScene(demo: false);
        scene.Root.Add(new Node("River") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Plane" }, Water = new() { Shape = WaterShape.Mesh } } });
        scene.Root.Add(new Node("Track") { Components = new() { Path = new() } });
        foreach (var type in ComponentEditing.Types)
        {
            var cube = new Node("Cube") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" } } };
            scene.Root.Add(cube);
            if (ComponentEditing.Unavailable(cube, type, Assets) is null)
                ComponentEditing.AddDefault(cube, type, Assets);
            else Assert.Throws<ArgumentException>(() => ComponentEditing.AddDefault(cube, type, Assets));
        }
    }

    [Fact]
    public void A_nav_agent_is_a_component_that_starts_where_it_stands()
    {
        var walker = new Node("Walker");
        walker.Transform.Position = new(3, 0, -2);

        ComponentEditing.AddDefault(walker, ComponentEditing.Find("navAgent"), Assets);

        Assert.Equal(new System.Numerics.Vector3(3, 0, -2), walker.Components!.NavAgent!.Destination);
        Assert.Equal("Navigation", ComponentEditing.Category(ComponentEditing.Find("navAgent")));
    }

    [Fact]
    public void Labels_name_their_unit_and_angles_read_in_degrees()
    {
        var particles = ComponentEditing.Find("particles");
        Assert.Equal("Cone angle (°)", ComponentEditing.FieldLabel(particles, "coneAngle"));
        Assert.True(ComponentEditing.InDegrees(particles, "coneAngle"));
        Assert.Equal("Lifetime min (s)", ComponentEditing.FieldLabel(particles, "lifetimeMin"));
        Assert.Equal("Max steer (°)", ComponentEditing.FieldLabel(ComponentEditing.Find("vehicle"), "maxSteerDegrees"));
        Assert.Equal("Bend compliance", ComponentEditing.FieldLabel(ComponentEditing.Find("cloth"), "bendCompliance"));
    }

    [Fact]
    public void Every_accordion_starts_open_and_a_fold_holds_for_its_component_type()
    {
        var accordions = new ComponentAccordions();
        var meshRenderer = ComponentEditing.Find("meshRenderer");
        var pointLight = ComponentEditing.Find("pointLight");
        Assert.True(accordions.IsOpen(meshRenderer));

        accordions.Set(meshRenderer, false);
        Assert.False(accordions.IsOpen(meshRenderer));
        Assert.True(accordions.IsOpen(pointLight));

        accordions.Set(meshRenderer, true);
        Assert.True(accordions.IsOpen(meshRenderer));
    }
}
