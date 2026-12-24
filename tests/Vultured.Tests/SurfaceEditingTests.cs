using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Surface types in a project: the tools that write them, what names them, and what a build carries.</summary>
public sealed class SurfaceEditingTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-surface-editing-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public SurfaceEditingTests()
    {
        _project = new Workspace(_path);
        _project.Initialize("Surfaces", demo: false);
        _project.CreateScene("Level", demo: false);
        _assets = new ProjectAssets(_project.Assets);
        foreach (var clip in new[] { "step.wav", "knock.wav", "crash.wav" }) File.WriteAllBytes(Path.Combine(_project.Assets, clip), Wav());
        PngEncoder.Save(Path.Combine(_project.Assets, "Dent.png"), 1, 1, [40, 20, 10, 255]);
        new PrefabAssets(_assets).Create("Dust.prefab.json", new Node("Parent").Add(new Node("Dust")));
        new PrefabAssets(_assets).Create("Spark.prefab.json", new Node("Parent").Add(new Node("Spark")));
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private static byte[] Wav()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write("RIFF"u8); writer.Write(36 + 200); writer.Write("WAVEfmt "u8); writer.Write(16);
            writer.Write((short)1); writer.Write((short)1); writer.Write(8000); writer.Write(16000); writer.Write((short)2); writer.Write((short)16);
            writer.Write("data"u8); writer.Write(200); writer.Write(new byte[200]);
        }
        return stream.ToArray();
    }

    private async Task<JsonElement> Call(string tool, object args) =>
        JsonSerializer.SerializeToElement(await new EditorTools(_project).Execute(tool, JsonSerializer.SerializeToElement(args), default), Workspace.Json);

    [Fact]
    public async Task Tools_make_ground_soft_and_turn_marks_on()
    {
        await Call("surface_type_set", new { asset = "Mud.surfacetype", settings = new { marks = new { depth = 0.1, rim = 0.5 } } });
        await Call("surface_type_set", new { asset = "Mud.surfacetype", settings = new { marks = new { depth = 0.2 } } });
        Assert.Equal(new SurfaceMarks { Depth = 0.2f, Rim = 0.5f }, _assets.ReadSurfaceType("Mud.surfacetype").Marks);
        await Call("surface_type_set", new { asset = "Mud.surfacetype", settings = new { marks = (object?)null } });
        Assert.Null(_assets.ReadSurfaceType("Mud.surfacetype").Marks);
        await Assert.ThrowsAnyAsync<Exception>(() => Call("surface_type_set", new { asset = "Mud.surfacetype", settings = new { marks = new { depth = 7 } } }));

        await Call("ground_marks_set", new { scene = "Level", settings = new { enabled = true, range = 30, snow = new { depth = 0.3 } } });
        var scene = SceneSerializer.Load(File.ReadAllText(_project.ScenePath("Level")), _ => null, _ => null);
        Assert.Equal(new() { Enabled = true, Range = 30, Snow = SurfaceMarks.Snow with { Depth = 0.3f } }, scene.GroundMarks.Settings);
        await Assert.ThrowsAnyAsync<Exception>(() => Call("ground_marks_set", new { scene = "Level", settings = new { range = 1000 } }));
    }

    private Task<JsonElement> Wood() => Call("surface_type_set", new
    {
        asset = "Floors/Wood.surfacetype",
        settings = new
        {
            tag = "Flammable", friction = 0.7, footsteps = new { clips = new[] { "step.wav" } }, impacts = new { clips = new[] { "knock.wav" }, maxVolume = 0.9 },
            impactPrefab = "Dust.prefab.json", impactDecal = new { albedoTexture = "Dent.png" },
        },
    });

    private async Task<string> Crate()
    {
        var id = (await Call("node_add", new { scene = "Level", primitive = "Cube", name = "Crate" })).GetProperty("changed").GetProperty("id").GetString()!;
        await Call("component_set", new { scene = "Level", nodeId = id, component = "body", settings = new { surface = "Floors/Wood.surfacetype" } });
        await Call("surface_effects_set", new
        {
            scene = "Level",
            settings = new { maxVoices = 8, responses = new object[] { new { a = "Floors/Wood.surfacetype", b = "Stone", sounds = new { clips = new[] { "crash.wav" } }, prefab = "Spark.prefab.json" } } },
        });
        return id;
    }

    [Fact]
    public async Task The_tools_make_a_type_change_part_of_it_and_refuse_what_is_not_there()
    {
        await Wood();
        await Call("surface_type_set", new { asset = "Floors/Wood.surfacetype", settings = new { bounce = 0.2, impacts = new { minPitch = 0.8 } } });
        var type = _assets.ReadSurfaceType("Floors/Wood.surfacetype");
        Assert.Equal(("Flammable", 0.7f, 0.2f), (type.Tag, type.Friction, type.Bounce));
        Assert.Equal((0.9f, 0.8f, "knock.wav"), (type.Impacts.MaxVolume, type.Impacts.MinPitch, Assert.Single(type.Impacts.Clips)));

        await Assert.ThrowsAnyAsync<Exception>(() => Call("surface_type_set", new { asset = "Floors/Wood.surfacetype", settings = new { bounce = 2 } }));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("surface_type_set", new { asset = "Floors/Wood.surfacetype", settings = new { slides = new { clips = new[] { "nothing.wav" } } } }));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("surface_effects_set", new { scene = "Level", settings = new { responses = new object[] { new { prefab = "Nothing.prefab.json" } } } }));
        Assert.Equal(0.2f, _assets.ReadSurfaceType("Floors/Wood.surfacetype").Bounce);
    }

    [Fact]
    public async Task What_names_a_type_or_its_files_follows_them_when_they_move()
    {
        await Wood();
        await Crate();
        _assets.NewFolder("", "Audio");
        _assets.NewFolder("", "Effects");
        _assets.MoveAsset("Floors/Wood.surfacetype", "Oak.surfacetype");
        _assets.MoveAsset("knock.wav", "Audio/thud.wav");
        _assets.MoveAsset("Spark.prefab.json", "Effects/Spark.prefab.json");

        var scene = _project.Load("Level").Scene;
        Assert.Equal("Oak.surfacetype", scene.Root.Find("Crate")!.Components!.Body!.Surface);
        var response = Assert.Single(scene.SurfaceEffects.Responses);
        Assert.Equal(("Oak.surfacetype", "Stone", "Effects/Spark.prefab.json", 8), (response.A, response.B, response.Prefab, scene.SurfaceEffects.MaxVoices));
        Assert.Equal("Audio/thud.wav", Assert.Single(_assets.ReadSurfaceType("Oak.surfacetype").Impacts.Clips));
        Assert.Empty(_assets.MissingReferences()); // Stone is a name for a script, not a file.
        Assert.Contains("Assets/Oak.surfacetype", _assets.ReferencesTo("Dent.png"));

        File.Delete(Path.Combine(_project.Assets, "step.wav"));
        Assert.Equal("step.wav", Assert.Single(_assets.MissingReferences()).Reference);
    }

    [Fact]
    public async Task A_build_carries_the_types_with_their_sounds_decals_and_prefabs()
    {
        await Wood();
        await Crate();
        var level = _project.Load("Level");

        var shipped = BuildExport.Requested(_project, _assets, [level], [], []).ToArray();
        foreach (var key in new[] { "Floors/Wood.surfacetype", "step.wav", "knock.wav", "crash.wav" }) Assert.Contains(shipped, asset => asset.Key == key);
        Assert.Contains(shipped, asset => asset is { Key: "Dent.png", Kind: BuildAssetKind.Color });
        Assert.Equal(["Dust.prefab.json", "Spark.prefab.json"], BuildExport.SpawnablePrefabs(_project, _assets, [level], []).Select(file => file.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_type_that_cannot_be_read_is_a_problem_of_the_project()
    {
        await Wood();
        File.WriteAllText(Path.Combine(_project.Assets, "Broken.surfacetype"), """{ "bounce": 7 }""");
        Assert.Equal("Broken.surfacetype", Assert.Single(_assets.UnreadableAssets()).Asset);
    }
}
