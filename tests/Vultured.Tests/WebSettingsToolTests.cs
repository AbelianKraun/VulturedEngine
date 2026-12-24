using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>The settings of a web export through the editor's tools.</summary>
public sealed class WebSettingsToolTests
{
    [Fact]
    public async Task The_tools_change_the_web_settings_of_the_project_and_an_export_reads_them()
    {
        var path = Directory.CreateTempSubdirectory("vultured-web-settings-").FullName;
        try
        {
            var project = new Workspace(path);
            project.Initialize("Phone", demo: false);
            var tools = new EditorTools(project);
            Task<object> Call(string name, object arguments) => tools.Execute(name, JsonSerializer.SerializeToElement(arguments), CancellationToken.None);

            await Call("project_web_set", new { orientation = "landscape", installable = true, mobilePreset = "always", mobileMaxPixelRatio = 1 });
            await Call("project_web_set", new { maxPixelRatio = 3 });
            var expected = new WebSettings(3, ScreenOrientation.Landscape, Installable: true) { Mobile = new(MobilePresetUse.Always, 1) };
            Assert.Equal(expected, new Workspace(path).Settings.Build!.Web);
            await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("project_web_set", new { maxPixelRatio = 100 }));

            // What the page's scripts read from player.json.
            var player = JsonSerializer.SerializeToElement(new PlayerSettings("Phone", "Main", ["Main"], "1.0", Web: expected), Workspace.Json).GetProperty("web");
            Assert.Equal("Always", player.GetProperty("mobile").GetProperty("use").GetString());
            Assert.True(player.GetProperty("installable").GetBoolean());

            await Call("project_web_set", new { reset = true });
            Assert.Null(new Workspace(path).Settings.Build!.Web);
        }
        finally { Directory.Delete(path, recursive: true); }
    }
}
