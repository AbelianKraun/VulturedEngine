using System.Text.Json;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] AssetTools() =>
    [
        .. InputTools(),
        .. ModelTools(),
        .. StringTools(),
        Sync("asset_folder_create", "Create a folder within Assets.", false, a =>
        {
            using var locked = project.Lock();
            return new { folder = Assets.NewFolder(a.TextOrNull("folder") ?? "", a.Text("name")) };
        }, [Value("folder", "Parent folder relative to Assets.", false), Value("name", "Folder name.")]),
        Sync("asset_import_file", "Import a model, image, sound, video, shader, font, string table or RAW into an Assets folder and remember its source.", false, a =>
        {
            using var locked = project.Lock();
            return new { asset = Assets.ImportFile(a.Text("source"), a.TextOrNull("folder") ?? "", a.TextOrNull("name"), model: a.TryGetProperty("settings", out _) ? ModelSettings(a, null) : null) };
        }, [Value("source", "Local source path."), Value("folder", "Folder relative to Assets.", false), Value("name", "Asset name without extension.", false),
            new("settings", "object", "Import settings of a model, as in asset_model_configure.", false)]),
        Sync("asset_import_settings", "Read the recorded import source and settings.", true, a =>
            Assets.ImportSettings(a.Text("asset")), [AssetPath()]),
        Sync("asset_import_configure", "Set texture import settings.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var current = Assets.ImportSettings(key);
            var color = a.TextOrNull("colorSpace")?.ToLowerInvariant() switch
            {
                null => current.Srgb,
                "automatic" => null,
                "srgb" => true,
                "linear" => false,
                _ => throw new ArgumentException("Expected Automatic, sRGB or Linear."),
            };
            var settings = current with
            {
                Srgb = color, Lossless = a.Flag("lossless") ?? current.Lossless, NormalMap = a.Flag("normalMap") ?? current.NormalMap,
                Filter = Choice(a, "filter", current.Filter), Wrap = Choice(a, "wrap", current.Wrap), Mipmaps = a.Flag("mipmaps") ?? current.Mipmaps,
                WebMaxSize = a.Index("webMaxSize") switch { null => current.WebMaxSize, -1 => null, var size => size },
                Sprites = a.TryGetProperty("sprites", out var sprites) ? sprites.Deserialize<SpriteImport>(Workspace.Json) : current.Sprites,
                Streaming = Streaming(a, current.Streaming ?? TextureStreamingSettings.Default),
            };
            Assets.SetImportSettings(key, settings);
            return settings;
        }, [AssetPath(), Value("colorSpace", "Raster color space: Automatic, sRGB or Linear.", false),
            Flag("lossless", "Store raster textures as RGBA8.", false),
            Flag("normalMap", "Import as a tangent-space normal map.", false),
            Value("filter", "Linear, or Point for pixel art.", false), Value("wrap", "Repeat, Clamp or Mirror.", false),
            Flag("mipmaps", "Store smaller copies for distant surfaces.", false),
            new("sprites", "object", "Named regions of an image: cellWidth and cellHeight in pixels with optional offsetX, offsetY, spacingX, spacingY, prefix, skipEmpty, "
                + "pivot and borders, or a regions list of {name, x, y, width, height, pivot, borders}. extrude and padding repack the image with room around each region. Null removes them.", false),
            Value("streaming", "Automatic, Streamed to keep only the mip levels in view in memory, or Resident to keep all of it.", false),
            new("streamingPriority", "integer", "Mip levels sharper than other textures when the texture memory runs out, -8 to 8.", false),
            new("minimumMip", "integer", "The mip level that never leaves memory, 0 to 14; -1 keeps 64 px.", false),
            new("webMaxSize", "integer", "Longest side in a web export, in texels: 0 keeps the full size, -1 restores the automatic limit. Images and models.", false)]),
        Sync("asset_animation_events", "Replace the events of a model's clip. Behaviours on an Animator's node receive them in OnAnimationEvent.", false, a =>
        {
            using var locked = project.Lock();
            var markers = a.GetProperty("events").Deserialize<AnimationMarker[]>(Workspace.Json)!;
            return new { events = Assets.SetAnimationEvents(a.Text("asset"), a.Text("clip"), markers) };
        }, [AssetPath(), Value("clip", "Clip name from asset_model_inspect."),
            new Parameter("events", "array", "Objects with a name and a time in seconds. Empty removes them all.", ElementType: "object")]),
        Sync("asset_references", "List project documents and models that use this asset.", true, a =>
            new { references = Assets.ReferencesTo(a.Text("asset")) }, [AssetPath()]),
        Sync("asset_missing", "Find unresolved GUIDs and paths in saved project documents.", true, _ =>
            new { missing = Assets.MissingReferences() }),
        Sync("asset_move", "Move an asset, preserve its GUID and update its references.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var destination = a.Text("destination");
            Assets.MoveAsset(key, destination);
            return new { asset = destination, guid = Assets.Metadata(destination).Guid };
        }, [AssetPath(), Value("destination", "New path relative to Assets.")]),
        Sync("asset_reimport", "Validate and replace the imported bytes under the same asset key.", false, a =>
        {
            using var locked = project.Lock();
            var asset = a.Text("asset");
            Assets.Reimport(asset, a.TextOrNull("source"));
            return new { asset };
        }, [AssetPath(), Value("source", "Replacement source path. Defaults to the recorded source.", false)], destructive: true),
        Sync("material_asset_read", "Read a shared material's surface settings.", true, a =>
            ProjectAssets.DescribeMaterial(Assets.ReadMaterial(a.Text("asset"))), [AssetPath()]),
        Sync("material_asset_write", "Write a shared .material.json asset.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var settings = ProjectAssets.ParseMaterial(a.GetProperty("settings").Deserialize<System.Text.Json.Nodes.JsonObject>()
                ?? throw new ArgumentException("Expected material settings."));
            Assets.WriteMaterial(key, settings, a.Flag("overwrite") ?? false);
            return new { asset = key, settings = ProjectAssets.DescribeMaterial(Assets.ReadMaterial(key)) };
        }, [AssetPath(), new Parameter("settings", "object", "Surface material settings from component_types. With a parent, the path of another material, "
                + "only the settings given are overridden and the rest follow it; an overridden list of names, separated by commas, says otherwise."),
            Flag("overwrite", "Replace an existing material.", false)]),
        Sync("shader_create", "Create a custom shader for materials: a .shader.glsl file and its WGSL twin for the browser, with a parameter to start from.", false, a =>
        {
            using var locked = project.Lock();
            return new { asset = Assets.CreateShader(a.Text("asset")) };
        }, [Value("asset", "Path relative to Assets, ending in .shader.glsl. Its folder must exist.")]),
        Sync("shader_inspect", "Compile a custom shader and read its parameters, its mode and what is wrong in it.", true, a =>
        {
            var key = a.Text("asset");
            var shader = Assets.ReadShader(key);
            return new
            {
                parameters = shader.Layout.Definitions, shader.Unlit, boundsPadding = shader.BoundsPadding,
                webTwin = Assets.Has(ShaderAsset.WebTwin(key)) ? ShaderAsset.WebTwin(key) : null,
                errors = ShaderCook.Check(key, Assets).SelectMany(item => PlayProblems.ShaderErrors(item.Errors, LogLevel.Error, item.File))
                    .Select(problem => new { problem.File, problem.Line, problem.Message }).ToArray(),
            };
        }, [Value("asset", "Path relative to Assets, ending in .shader.glsl.")]),
        Sync("material_asset_revert", "Make a material instance follow its parent again.", false, a =>
        {
            using var locked = project.Lock();
            var properties = a.TryGetProperty("properties", out var names)
                ? names.Deserialize<string[]>()!.Aggregate(MaterialProperties.None, (all, name) => all | (ProjectAssets.MaterialFields.TryGetValue(name, out var property)
                    ? property : throw new ArgumentException($"Unknown material setting '{name}'.")))
                : MaterialProperties.All;
            return ProjectAssets.DescribeMaterial(Assets.RevertMaterial(a.Text("asset"), properties));
        }, [AssetPath(), new Parameter("properties", "array", "Names of the settings to revert. Omit for all.", Required: false, ElementType: "string")]),
        Change("material_asset_assign", "Assign a shared material to a node or clear the link.", (scene, a) =>
        {
            var node = SceneEditing.Find(scene, a.Id("nodeId"));
            Assets.AssignMaterial(node, a.TextOrNull("asset"));
            return SceneEditing.Describe(node);
        }, [NodeId(), Value("asset", "Material path relative to Assets. Omit to clear.", false)]),
        Change("prefab_create", "Save a subtree as a prefab. Saving a linked root creates a variant.", (scene, a) =>
            new { asset = project.Prefabs.Create(a.Text("asset"), SceneEditing.Find(scene, a.Id("nodeId"))) },
            [NodeId(), AssetPath()]),
        Change("prefab_instantiate", "Add a linked prefab instance with fresh node IDs.", (scene, a) =>
            SceneEditing.Describe(project.Prefabs.Instantiate(scene, a.Text("asset"), a.IdOrNull("parentId"))),
            [AssetPath(), Parent()]),
        Change("prefab_unpack", "Remove the outer prefab link and keep the current subtree.", (scene, a) =>
        {
            var node = SceneEditing.Find(scene, a.Id("nodeId"));
            node.Prefab = null;
            return SceneEditing.Describe(node);
        }, [NodeId()]),
        .. PrefabTools(),
    ];

    private static Parameter AssetPath() => Value("asset", "Path relative to Assets, including the extension.");

    private static TextureStreamingSettings? Streaming(JsonElement a, TextureStreamingSettings now)
    {
        var changed = new TextureStreamingSettings(Choice(a, "streaming", now.Mode), a.Index("streamingPriority") ?? now.Priority,
            a.Index("minimumMip") switch { null => now.MinimumMip, < 0 => null, var mip => mip });
        return changed == TextureStreamingSettings.Default ? null : changed;
    }
}
