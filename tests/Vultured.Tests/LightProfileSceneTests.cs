using System.Numerics;
using System.Text.Json.Nodes;
using Vultured.Editor;

namespace Vultured.Tests;

public sealed class LightProfileSceneTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("vultured-profiles-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void A_script_gives_lights_profiles_at_run_time()
    {
        using var stage = new ForceStage();
        var lamp = stage.Add("Lamp", new() { SpotLight = new() { Intensity = 2, Color = Vector3.One, Profile = "builtin:NarrowSpot" } });
        var bulb = stage.Add("Bulb", new() { PointLight = new() { Intensity = 2, Color = Vector3.One } });
        lamp.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2);
        var script = stage.App.AddBehaviour<Relight>(lamp);
        var gathered = Gather(stage.Scene);
        Assert.Same(LightProfile.BuiltIn("builtin:NarrowSpot"), gathered.Spots[0].Profile);
        Assert.Equal(new Vector3(2), gathered.Spots[0].Color);

        script.Relit(bulb);
        gathered = Gather(stage.Scene);
        var washer = LightProfile.BuiltIn("builtin:WallWasher");
        Assert.Same(washer, gathered.Spots[0].Profile);
        Assert.Equal(new Vector3(2 * washer.MaxCandela), gathered.Spots[0].Color);
        Assert.Equal(7, gathered.Points[0].Profile!.MaxCandela);
        Assert.Null(stage.App.GetLight(lamp)!.Node.Components!.PointLight);

        // One table slot for each profile, none for an even light, and the axis of the node.
        var gpu = LightPacking.Spot(gathered.Spots[0], -1, profileSlot: 3);
        Assert.Equal(4u, gpu.Profile);
        Assert.Equal(1, gpu.ProfileAxis.X, 4);
        Assert.Equal(0u, LightPacking.Spot(gathered.Spots[0], -1).Profile);
        var tables = new LightProfileTables();
        tables.BeginFrame();
        Assert.Equal(-1, tables.Slot(null, out _));
        Assert.Empty(tables.Words);
        Assert.Equal(0, tables.Slot(washer, out var changed));
        Assert.True(changed);
        Assert.Equal(1, tables.Slot(gathered.Points[0].Profile, out _));
        Assert.Equal(0, tables.Slot(washer, out changed));
        Assert.False(changed);

        script.Clear(bulb);
        Assert.Null(Gather(stage.Scene).Points[0].Profile);
    }

    private static LightGather Gather(Scene scene)
    {
        var gathered = new LightGather();
        gathered.Add(scene, sun: true);
        return gathered;
    }

    private sealed class Relight : Behaviour
    {
        public void Relit(Node bulb)
        {
            var light = App.GetLight(Node)!;
            light.Profile = App.LoadLightProfile("builtin:WallWasher");
            light.UseProfileIntensity = true;
            App.GetLight(bulb)!.Profile = LightProfile.Create([0, 90], [0], [7, 0]);
        }

        public void Clear(Node bulb) => App.GetLight(bulb)!.Profile = null;
    }

    [Fact]
    public void An_imported_profile_is_checked_previewed_followed_and_packed()
    {
        var project = new Workspace(Path.Combine(_folder.FullName, "Game"));
        project.Initialize("Profiles", demo: false);
        var assets = new ProjectAssets(project.Assets);
        var source = Path.Combine(_folder.FullName, "Bollard.IES");
        File.WriteAllText(source, LightProfileTests.File("3 1 | 0 45 90\n 0\n 100 50 0"));
        var key = assets.ImportLightProfile(source, null);
        Assert.Equal("Bollard.ies", key);
        Assert.Equal([key], assets.ListLightProfiles());
        var broken = Path.Combine(_folder.FullName, "Broken.ies");
        File.WriteAllText(broken, "nothing");
        Assert.Throws<InvalidDataException>(() => assets.ImportLightProfile(broken, null));

        var preview = AssetPreviewCache.Read(project, assets, key);
        Assert.Contains("100 cd", preview.Details);
        Assert.NotNull(preview.Pixels);
        Assert.All(preview.Lines!, line => Assert.InRange(line.From.Y, 0, 1));
        Assert.Contains(preview.Lines!, line => line.From.Y > 0.9f); // The beam points down.
        Assert.Contains("beam", AssetPreviewCache.Read(project, assets, "builtin:NarrowSpot").Details);

        var file = project.Load("Main");
        var node = file.Scene.Root.Add(new Node("Lamp") { Components = new() { PointLight = new() } });
        var type = ComponentEditing.Find("pointLight");
        type.Set(node, new JsonObject { ["profile"] = key, ["useProfileIntensity"] = true }, assets);
        Assert.Throws<ArgumentException>(() => type.Set(node, new JsonObject { ["profile"] = "builtin:Sun" }, assets));
        Assert.Throws<ArgumentException>(() => type.Set(node, new JsonObject { ["profile"] = "lamp.png" }, assets));
        project.Save("Main", file.Scene, file.Revision);
        assets.MoveAsset(key, "Path.ies");
        var moved = project.Load("Main").Scene;
        Assert.Equal("Path.ies", SceneEditing.Find(moved, node.Id).Components!.PointLight!.Profile);
        moved.Root.Add(new Node("Spot") { Components = new() { SpotLight = new() { Profile = "builtin:NarrowSpot" } } });

        var shipped = BuildDependencies.ForScene(moved, assets).ToArray();
        Assert.Equal("Path.ies", Assert.Single(shipped, asset => asset.Key.EndsWith(".ies") || asset.Key.StartsWith("builtin:Narrow")).Key);
        var pack = Path.Combine(_folder.FullName, "game.pack");
        var cache = new CookCache(Path.Combine(_folder.FullName, "cook"));
        AssetPack.Write(pack, shipped.ToDictionary(asset => asset.Entry, asset => cache.Asset(asset, assets)), default);
        using var opened = new AssetPack(pack);
        Assert.Equal(100, new ProjectAssets(Path.Combine(_folder.FullName, "player"), opened).ReadLightProfile("Path.ies").MaxCandela);
    }
}
