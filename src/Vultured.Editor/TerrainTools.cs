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
            // Left out of a scene while they are unset.
            state.TryAdd("holes", null);
            state["options"]!.AsObject().TryAdd("layerResolution", 0);
            if (args.TryGetProperty("settings", out var settings) && settings.ValueKind != JsonValueKind.Null)
                Merge(state, JsonNode.Parse(settings.GetRawText())!.AsObject());
            var terrain = state.Deserialize<LandscapeSettings>(Workspace.Json)!;
            new LandscapeEditing(Assets).Validate(terrain);
            return scene.Landscape = terrain;
        }, [new Parameter("settings", "object", "Partial settings such as heightmap, size, height, erosion, snowLine, snowMaxSlopeDegrees, collision, grass, options, layers or holes.", false)]),
        Change("terrain_paint", "Paint a layer on the terrain splat map at a world XZ position.", (scene, args) =>
        {
            var terrain = scene.Landscape ?? throw new InvalidOperationException("The scene has no terrain.");
            var center = args.Vector("center")!;
            if (center.Length != 2) throw new ArgumentException("center needs world X and Z.");
            var brush = new LandscapeBrush(args.Index("layer")!.Value, new Vector2(center[0], center[1]),
                args.Number("radius")!.Value, args.Number("strength") ?? 0.6f, args.Number("falloff") ?? 0.6f);
            LandscapeEditing.CheckBrush(brush, terrain.ActiveLayers.Count);
            scene.Landscape = terrain with { Brushes = [.. terrain.Brushes ?? [], brush] };
            return new { brush, brushCount = scene.Landscape.Brushes!.Length };
        }, [new Parameter("layer", "integer", "Layer index from 0; terrain_layers lists them."), Vector("center", "World position [x,z].", length: 2),
            new Parameter("radius", "number", "Brush radius in metres."), Number("strength", "Strength from 0 to 1."),
            Number("falloff", "Falloff from 0 to 1.")]),
        Change("terrain_hole", "Cut a hole in the terrain at a world XZ position, or fill it. Drawing, shadows, physics, navigation and plants leave it out.", (scene, args) =>
        {
            var terrain = Terrain(scene);
            var center = args.Vector("center")!;
            if (center.Length != 2) throw new ArgumentException("center needs world X and Z.");
            var hole = new LandscapeHole(new(center[0], center[1]), args.Number("radius")!.Value, args.Flag("fill") ?? false, args.Flag("square") ?? false);
            LandscapeEditing.CheckHole(hole);
            scene.Landscape = terrain with { Holes = [.. terrain.Holes ?? [], hole] };
            var holes = new LandscapeEditing(Assets).Field(scene.Landscape).Holes;
            return new { hole, cells = holes.Count, area = holes.Count * holes.CellSize * holes.CellSize };
        }, [Vector("center", "World position [x,z].", length: 2), new Parameter("radius", "number", "Radius in metres, or half the side of a square."),
            Flag("fill", "Give the ground back instead.", false), Flag("square", "A square instead of a circle.", false)]),
        Sync("terrain_layers", "List the terrain's layers with their settings, the share of the ground each covers, and the holes.", true, args =>
        {
            var terrain = Terrain(project.Load(args.Text("scene")).Scene);
            var field = new LandscapeEditing(Assets).Field(terrain);
            var splat = terrain.BuildSplat(field);
            return new
            {
                layers = terrain.ActiveLayers.Select((layer, index) => new { index, name = layer.LabelAt(index), role = layer.RoleAt(index), coverage = splat.Coverage(index), layer }).ToArray(),
                maxLayers = SplatMap.MaxLayers, holeCells = field.Holes.Count,
            };
        }, [Scene()]),
        Change("terrain_layer_add", "Add a material to the terrain's layers. Paint it with terrain_paint.", (scene, args) =>
            Arrange(scene, Terrain(scene).AddLayer(ReadLayer(args))), [LayerParameter]),
        Change("terrain_layer_replace", "Put another material in a layer's place. The ground it covers stays.", (scene, args) =>
            Arrange(scene, Terrain(scene).ReplaceLayer(args.Index("index")!.Value, ReadLayer(args))), [LayerIndex("index"), LayerParameter]),
        Change("terrain_layer_move", "Move a layer in the list. Its strokes and the grass follow, and the terrain looks the same.", (scene, args) =>
            Arrange(scene, Terrain(scene).MoveLayer(args.Index("index")!.Value, args.Index("to")!.Value)), [LayerIndex("index"), LayerIndex("to")]),
        Change("terrain_layer_remove", "Remove a layer and its brush strokes.", (scene, args) =>
            Arrange(scene, Terrain(scene).RemoveLayer(args.Index("index")!.Value)), [LayerIndex("index")], destructive: true),
        Sync("terrain_sample", "Read terrain height, normal, layer weights and whether there is ground at a world XZ position.", true, args =>
        {
            var terrain = Terrain(project.Load(args.Text("scene")).Scene);
            var field = new LandscapeEditing(Assets).Field(terrain);
            var x = args.Number("x")!.Value;
            var z = args.Number("z")!.Value;
            var weights = terrain.BuildSplat(field).Sample(x, z);
            return new
            {
                x, z, height = field.GetHeight(x, z), normal = SceneEditing.Components(field.GetNormal(x, z)), ground = field.HasGround(x, z),
                weights = Enumerable.Range(0, terrain.ActiveLayers.Count).Where(layer => weights[layer] > 0)
                    .Select(layer => new { layer, name = terrain.ActiveLayers[layer].LabelAt(layer), weight = weights[layer] }).ToArray(),
            };
        }, [Scene(), new Parameter("x", "number", "World X."), new Parameter("z", "number", "World Z.")]),
        Change("terrain_remove", "Remove the terrain, vegetation and painted strokes.", (scene, _) =>
        {
            scene.Landscape = null;
            return new { removed = true };
        }, [], destructive: true),
    ];

    private static readonly Parameter LayerParameter = new("layer", "object",
        "Settings of the material: name, texture, normalMap, roughnessMap, occlusionMap, heightMap, tint, tiling, roughness, normalScale, triplanar, role or surface.");

    private static Parameter LayerIndex(string name) => new(name, "integer", "Layer index from 0; terrain_layers lists them.");

    private static LandscapeSettings Terrain(Scene scene) => scene.Landscape ?? throw new InvalidOperationException("The scene has no terrain.");

    private static LandscapeLayer ReadLayer(JsonElement args)
    {
        // Every setting, so that a misspelt one is refused.
        var state = JsonSerializer.SerializeToNode(new LandscapeLayer("", 0.25f, 0.9f)
        {
            Name = "", NormalMap = "", RoughnessMap = "", OcclusionMap = "", HeightMap = "", Tint = Vector3.One, NormalScale = 1,
            Triplanar = false, Role = TerrainLayerRole.None, Surface = "",
        }, Workspace.Json)!.AsObject();
        foreach (var key in state.Select(entry => entry.Key).ToArray())
            if (key is not ("tiling" or "roughness")) state[key] = null;
        Merge(state, JsonNode.Parse(args.GetProperty("layer").GetRawText())!.AsObject());
        return state.Deserialize<LandscapeLayer>(Workspace.Json)!;
    }

    private object Arrange(Scene scene, LandscapeSettings arranged)
    {
        new LandscapeEditing(Assets).Validate(arranged);
        scene.Landscape = arranged;
        return new { layers = arranged.ActiveLayers.Select((layer, index) => new { index, name = layer.LabelAt(index), role = layer.RoleAt(index) }).ToArray() };
    }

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
