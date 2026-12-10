using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] TerrainTools() =>
    [
        Sync("asset_import_heightmap", "Validate and copy a grayscale PNG or square little-endian 16-bit RAW heightmap.", false, a =>
        {
            using var locked = project.Lock();
            return new { asset = Assets.ImportHeightmap(a.Text("source"), a.TextOrNull("name")) };
        }, [Value("source", "Local path to a heightmap."), Value("name", "Asset name without extension.", false)]),
        Sync("terrain_defaults", "Read defaults for heightfields, chunk LOD, layers, vegetation and grass.", true, _ =>
            new { terrain = new LandscapeSettings(), erosion = new ErosionSettings(), grass = new GrassSettings(), layers = TerrainLayer.Defaults()
                .Select(layer => new LandscapeLayer(null, layer.Tiling, layer.Roughness)).ToArray() }),
        Change("terrain_set", "Create or patch the scene terrain. Use terrain_defaults to discover settings.", (scene, args) =>
        {
            var state = JsonSerializer.SerializeToNode(scene.Landscape ?? new LandscapeSettings(), Workspace.Json)!.AsObject();
            if (args.TryGetProperty("settings", out var settings) && settings.ValueKind != JsonValueKind.Null)
                Merge(state, JsonNode.Parse(settings.GetRawText())!.AsObject());
            var terrain = state.Deserialize<LandscapeSettings>(Workspace.Json)!;
            new LandscapeEditing(Assets).Validate(terrain);
            return scene.Landscape = terrain;
        }, [new Parameter("settings", "object", "Partial settings such as heightmap, size, height, erosion, snowLine, snowMaxSlopeDegrees, collision, grass, options or layers.", false)]),
        Change("terrain_paint", "Paint a layer on the terrain splat map at a world XZ position.", (scene, args) =>
        {
            var terrain = scene.Landscape ?? throw new InvalidOperationException("The scene has no terrain.");
            var center = args.Vector("center")!;
            if (center.Length != 2) throw new ArgumentException("center needs world X and Z.");
            var brush = new LandscapeBrush(args.Index("layer")!.Value, new Vector2(center[0], center[1]),
                args.Number("radius")!.Value, args.Number("strength") ?? 0.6f, args.Number("falloff") ?? 0.6f);
            LandscapeEditing.CheckBrush(brush);
            scene.Landscape = terrain with { Brushes = [.. terrain.Brushes ?? [], brush] };
            return new { brush, brushCount = scene.Landscape.Brushes!.Length };
        }, [new Parameter("layer", "integer", "Layer index from 0 to 3."), Vector("center", "World position [x,z].", length: 2),
            new Parameter("radius", "number", "Brush radius in metres."), Number("strength", "Strength from 0 to 1."),
            Number("falloff", "Falloff from 0 to 1.")]),
        Sync("terrain_sample", "Read terrain height and normal at a world XZ position.", true, args =>
        {
            var scene = project.Load(args.Text("scene")).Scene;
            var terrain = scene.Landscape ?? throw new InvalidOperationException("The scene has no terrain.");
            var field = new LandscapeEditing(Assets).Field(terrain);
            var x = args.Number("x")!.Value;
            var z = args.Number("z")!.Value;
            return new { x, z, height = field.GetHeight(x, z), normal = SceneEditing.Components(field.GetNormal(x, z)) };
        }, [Scene(), new Parameter("x", "number", "World X."), new Parameter("z", "number", "World Z.")]),
        Change("terrain_remove", "Remove the terrain, vegetation and painted strokes.", (scene, _) =>
        {
            scene.Landscape = null;
            return new { removed = true };
        }, [], destructive: true),
    ];

    private static void Merge(JsonObject state, JsonObject patch)
    {
        foreach (var (key, value) in patch)
        {
            if (!state.ContainsKey(key)) throw new ArgumentException($"Unknown terrain setting '{key}'.");
            if (state[key] is JsonObject nested && value is JsonObject fields) Merge(nested, fields);
            else state[key] = value?.DeepClone();
        }
    }
}
