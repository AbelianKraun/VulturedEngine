using System.Text.Json;
using Vultured.Editor;

namespace Vultured.Tests;

public sealed class LightBeamSceneTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("vultured-beams-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void Scene_files_keep_the_beams_and_older_ones_get_the_defaults()
    {
        var scene = new Scene();
        scene.Root.Add(new Node("Spot") { Components = new() { SpotLight = new() { FogScattering = 3 } } });
        scene.Root.Add(new Node("Point") { Components = new() { PointLight = new() { FogScattering = 0.5f } } });
        scene.Rendering.Fog.BeamQuality = FogBeamQuality.High;
        var text = SceneSerializer.Save(scene);
        var loaded = SceneSerializer.Load(text, _ => null, _ => null);
        Assert.Equal(3, loaded.Root.Children[0].Components!.SpotLight!.FogScattering);
        Assert.Equal(0.5f, loaded.Root.Children[1].Components!.PointLight!.FogScattering);
        Assert.Equal(FogBeamQuality.High, loaded.Rendering.Fog.BeamQuality);

        var old = string.Join('\n', text.Split('\n').Where(line =>
            !line.Contains("fogScattering", StringComparison.OrdinalIgnoreCase) && !line.Contains("beamQuality", StringComparison.OrdinalIgnoreCase)));
        Assert.NotEqual(text, old);
        old = System.Text.RegularExpressions.Regex.Replace(old, @",(\s*[}\]])", "$1");
        loaded = SceneSerializer.Load(old, _ => null, _ => null);
        Assert.Equal(1, loaded.Root.Children[0].Components!.SpotLight!.FogScattering);
        Assert.Equal(FogBeamQuality.Medium, loaded.Rendering.Fog.BeamQuality);
    }

    [Fact]
    public async Task The_editor_sets_both_and_refuses_values_out_of_range()
    {
        var project = new Workspace(Path.Combine(_folder.FullName, "Game"));
        project.Initialize("Beams", demo: false);
        var scene = project.CreateScene("Hall", demo: false);
        var lamp = scene.Scene.Root.Add(new Node("Lamp") { Components = new() { SpotLight = new() { CastShadows = true } } });
        project.Save(scene.Name, scene.Scene, scene.Revision);

        await Call("component_set", new { scene = "Hall", nodeId = lamp.Id, component = "spotLight", settings = new { fogScattering = 2 } });
        await Call("presentation_set", new { scene = "Hall", fogBeams = "high" });
        var saved = project.Load("Hall").Scene;
        Assert.Equal(2, SceneEditing.Find(saved, lamp.Id).Components!.SpotLight!.FogScattering);
        Assert.Equal(FogBeamQuality.High, saved.Rendering.Fog.BeamQuality);
        Assert.Contains("\"beams\":\"High\"", (await Call("scene_inspect", new { scene = "Hall" })).GetRawText().Replace(" ", ""));

        await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("presentation_set", new { scene = "Hall", fogBeams = "ultra" }));
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            Call("component_set", new { scene = "Hall", nodeId = lamp.Id, component = "spotLight", settings = new { fogScattering = -1 } }));

        async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
            await new EditorTools(project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);
    }
}
