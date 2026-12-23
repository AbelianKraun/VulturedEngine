using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;
using Xunit;

namespace Vultured.Tests;

public class InputMapAssetTests
{
    [Fact]
    public async Task The_editor_commands_edit_the_map_and_a_move_keeps_the_project_setting()
    {
        var root = Directory.CreateTempSubdirectory("vultured-input-");
        try
        {
            var project = new Workspace(Path.Combine(root.FullName, "project"));
            project.Initialize("Input");
            var tools = new EditorTools(project);
            await Assert.ThrowsAsync<ArgumentException>(() => Call("input_map_read", new { }));
            await Call("input_map_write", new { asset = "Game.input.json" });
            await Assert.ThrowsAsync<IOException>(() => Call("input_map_write", new { asset = "Game.input.json" }));
            await Call("input_map_use", new { asset = "Game.input.json" });
            await Call("input_action_set", new { action = "Lean", type = "Axis", set = "Gameplay", bindings = new[] { new { negative = "Key/Q", positive = "Key/E" } } });
            await Call("input_binding_set", new { action = "Lean", binding = 0, part = "positive", path = "Key/R" });
            await Call("input_binding_set", new { action = "Lean", path = "Pad/RightStickX", deadZone = 0.3f });
            await Call("input_binding_set", new { action = "Jump", binding = 0 });
            await Assert.ThrowsAsync<ArgumentException>(() => Call("input_binding_set", new { action = "Lean", binding = 1, path = "Pad/LeftStick" }));

            new ProjectAssets(project.Assets).MoveAsset("Game.input.json", "Player.input.json");
            Assert.Equal("Player.input.json", project.Settings.InputMap);
            var map = project.ReadInputMap(project.Settings)!;
            Assert.Equal([new(Negative: "Key/Q", Positive: "Key/R"), new("Pad/RightStickX", DeadZone: 0.3f)], map.Find("Lean")!.Bindings);
            Assert.Equal("Pad/A", map.Find("Jump")!.Bindings[0].Path);
            Assert.True((await Call("input_controls", new { device = "Gamepad" })).GetProperty("controls").GetArrayLength() > 20);

            // Without a path, a dead zone or scale tunes the binding, and nothing at all removes it.
            await Call("input_binding_set", new { action = "Lean", binding = 1, scale = -1f });
            await Call("input_binding_set", new { action = "Lean", binding = 0 });
            Assert.Equal([new("Pad/RightStickX", DeadZone: 0.3f, Scale: -1)], project.ReadInputMap(project.Settings)!.Find("Lean")!.Bindings);
            await Assert.ThrowsAsync<ArgumentException>(() => Call("input_binding_set", new { action = "Lean" }));
            await Call("input_action_remove", new { action = "Lean" });
            Assert.Null(project.ReadInputMap(project.Settings)!.Find("Lean"));

            async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
                await tools.Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);
        }
        finally { root.Delete(recursive: true); }
    }
}
