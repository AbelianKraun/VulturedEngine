using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>What the inspectors write, and how they name it.</summary>
public class InspectorEditingTests
{
    [Theory]
    [InlineData("AO radius (m)", "AO radius (m)")]
    [InlineData("SSR", "SSR")]
    [InlineData("2D gravity", "2D gravity")]
    [InlineData("Fog density", "fog density")]
    public void A_label_inside_the_name_of_a_step_keeps_its_acronyms(string label, string expected) =>
        Assert.Equal(expected, ComponentEditing.InSentence(label));

    [Fact]
    public void Steps_and_overrides_name_a_field_as_the_inspector_does()
    {
        Assert.Equal("level of detail bias", ComponentEditing.FieldInSentence(ComponentEditing.Find("meshRenderer"), "lodBias"));
        Assert.Equal("max steer", ComponentEditing.FieldInSentence(ComponentEditing.Find("vehicle"), "maxSteerDegrees"));
        var volume = ComponentEditing.Find("postVolume");
        Assert.Equal($"{volume.Label}, FXAA", EditorApp.OverrideLabel(new(Guid.NewGuid(), "Room", $"components/{volume.Section}/fxaa", PrefabOverrideKind.Changed, null, null, false)));
    }

    [Fact]
    public void Leaving_nested_prefabs_for_a_scene_outside_the_trail_closes_them_all()
    {
        string[] trail = ["Main", "Wall.prefab.json", "Door.prefab.json"];

        Assert.Empty(EditorApp.TrailTo(trail, "Other"));
        Assert.Empty(EditorApp.TrailTo(trail, "Main"));
        Assert.Equal(["Main", "Wall.prefab.json"], EditorApp.TrailTo(trail, "door.prefab.json"));
    }

    [Fact]
    public void Shadow_budgets_outside_their_range_are_refused()
    {
        var rendering = new Scene().Rendering;
        ScenePresentationEditing.ValidateRendering(rendering);

        foreach (var budget in new[] { -5, Renderer.MaxShadowedPointLights + 1 })
        {
            rendering.PointShadowBudget = budget;
            Assert.Contains("pointShadowBudget", Assert.ThrowsAny<ArgumentException>(() => ScenePresentationEditing.ValidateRendering(rendering)).Message);
        }
    }
}
