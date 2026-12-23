using System.Text.Json;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] SpriteTools() =>
    [
        Sync("sprite_regions", "List the named regions of an image or atlas, in pixels of the imported texture, and its clips.", true, a =>
        {
            var key = a.Text("asset");
            var sheet = Assets.ReadSprites(key);
            return new { asset = key, width = sheet?.Width, height = sheet?.Height, regions = sheet?.Regions ?? [], clips = sheet?.Clips ?? [] };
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
        Change("sprite_clip_strip", "Add a clip of numbered regions to the Sprite animator of one or several nodes, or replace the clip of that name. The animator is added when missing. Use component_set for uneven durations and events.", (scene, a) =>
        {
            var clip = SpriteClip.FromStrip(a.Text("name"), a.TextOrNull("prefix") ?? "", a.Index("first") ?? 0, a.Index("count") ?? throw new ArgumentException("count is required."),
                a.TryGetProperty("framesPerSecond", out var rate) ? rate.GetSingle() : 10, Choice(a, "loop", SpriteLoop.Loop));
            var type = ComponentEditing.Find("spriteAnimator");
            return EachTarget(scene, a, node =>
            {
                var clips = node.Components?.SpriteAnimator?.Clips ?? [];
                var at = Array.FindIndex(clips, each => each.Name == clip.Name);
                SpriteClip[] next = at < 0 ? [.. clips, clip] : [.. clips[..at], clip, .. clips[(at + 1)..]];
                return new { nodeId = node.Id, settings = ComponentEditing.Set(node, type, new() { ["clips"] = JsonSerializer.SerializeToNode(next, Workspace.Json) }, Assets) };
            });
        }, [.. Targets, Value("name", "Clip name."), Value("prefix", "Start of the region names, before their number.", false),
            new Parameter("first", "integer", "Number of the first region. Default 0.", false), new Parameter("count", "integer", "Number of frames."),
            new Parameter("framesPerSecond", "number", "Default 10.", false), Value("loop", "Loop, Once or PingPong.", false)]),
    ];
}
