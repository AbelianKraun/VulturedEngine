using System.Numerics;
using Vultured.Editor;

namespace Vultured.Tests;

public class EditorComponentMenuTests
{
    private static readonly ProjectAssets Assets = new(".");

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
