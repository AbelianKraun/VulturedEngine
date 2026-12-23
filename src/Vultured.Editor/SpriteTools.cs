using System.Text.Json;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] SpriteTools() =>
    [
        Sync("sprite_regions", "List the named regions of an image or atlas, in pixels of the imported texture.", true, a =>
        {
            var key = a.Text("asset");
            var sheet = Assets.ReadSprites(key);
            return new { asset = key, width = sheet?.Width, height = sheet?.Height, regions = sheet?.Regions ?? [] };
        }, [AssetPath()]),
        Sync("sprite_atlas_set", "Create or change a .atlas file, which packs a folder of images into one texture. Each image becomes a region named by its path.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var exists = File.Exists(Assets.TextureFile(key));
            var settings = exists ? JsonSerializer.SerializeToNode(Assets.ReadAtlas(key), Workspace.Json)!.AsObject() : [];
            foreach (var member in a.GetProperty("settings").EnumerateObject()) settings[member.Name] = System.Text.Json.Nodes.JsonNode.Parse(member.Value.GetRawText());
            Assets.WriteAtlas(key, settings.Deserialize<SpriteAtlas>(Workspace.Json)!, overwrite: exists);
            var sheet = Assets.ReadSprites(key)!;
            return new { asset = key, atlas = Assets.ReadAtlas(key), sheet.Width, sheet.Height, sheet.Regions };
        }, [Value("asset", "Path relative to Assets, ending in .atlas."),
            new Parameter("settings", "object", "folder relative to the atlas file (empty is its own folder), extrude, padding, maxSize, pivot {x, y}, "
                + "and sprites, a map from region name to its pivot and borders {x: left, y: top, z: right, w: bottom}.")]),
    ];
}
