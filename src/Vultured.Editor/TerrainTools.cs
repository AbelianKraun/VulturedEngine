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
            state.TryAdd("heightmapSamples", null);
            state["options"]!.AsObject().TryAdd("layerResolution", 0);
            if (args.TryGetProperty("settings", out var settings) && settings.ValueKind != JsonValueKind.Null)
                Merge(state, JsonNode.Parse(settings.GetRawText())!.AsObject());
            var terrain = state.Deserialize<LandscapeSettings>(Workspace.Json)!;
            var editing = new LandscapeEditing(Assets);
            editing.Validate(terrain);
            scene.Landscape = editing.Fit(terrain);
            return TerrainInfo(scene.Landscape)!;
        }, [new Parameter("settings", "object", "Partial settings such as heightmap, size, height, erosion, snowLine, snowMaxSlopeDegrees, collision, grass, options, layers or holes. The sculpted heights stay, as differences over the new ground.", false)]),
        Change("terrain_paint", "Paint a layer on the terrain splat map at a world XZ position.", (scene, args) =>
        {
            var terrain = scene.Landscape ?? throw new InvalidOperationException("The scene has no terrain.");
            var center = args.Vector("center")!;
            if (center.Length != 2) throw new ArgumentException("center needs world X and Z.");
            var brush = new LandscapeBrush(args.Index("layer")!.Value, new Vector2(center[0], center[1]),
                args.Number("radius")!.Value, args.Number("strength") ?? 0.6f, args.Number("falloff") ?? 0.6f);
            LandscapeEditing.CheckBrush(brush, terrain.ActiveLayers.Count);
            var layer = EditLayer(args, terrain);
            scene.Landscape = TerrainPathEditing.Painted(terrain, layer, brush);
            return new { brush, brushCount = (layer is { } id ? scene.Landscape.EditLayers![TerrainEditLayers.Find(scene.Landscape.EditLayers, id)].Brushes : scene.Landscape.Brushes)!.Length };
        }, [new Parameter("layer", "integer", "Layer index from 0; terrain_layers lists them."), Vector("center", "World position [x,z].", length: 2),
            new Parameter("radius", "number", "Brush radius in metres."), Number("strength", "Strength from 0 to 1."),
            Number("falloff", "Falloff from 0 to 1."), OnEditLayer]),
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
        Change("terrain_sculpt", "Shape the ground with one touch of a brush. Objects placed with the scatter brush move with it.", (scene, args) =>
        {
            var (terrain, center) = (Terrain(scene), Point(args, "center")!.Value);
            var brush = new TerrainBrush(Choice(args, "mode", TerrainBrushMode.Raise), center, args.Number("radius")!.Value)
            {
                Strength = args.Number("strength") ?? 1, Falloff = args.Number("falloff") ?? 1, Curve = Choice(args, "curve", TerrainFalloff.Smooth),
                Amount = args.Number("amount") ?? 1, Height = args.Number("height"), End = Point(args, "end"), EndHeight = args.Number("endHeight"),
                Scale = args.Number("scale") ?? 8, Seed = args.Index("seed") ?? 0, Rotation = args.Number("rotation") ?? 0,
                Stamp = args.TextOrNull("stamp") is { } image ? Assets.ReadStamp(image) : null,
            };
            return Sculpt(scene, args, (field, layer) => field.Sculpted(brush, layer));
        }, [Value("mode", "Raise, Lower, Smooth, Flatten, SetHeight, Ramp, Noise, Sharpen or Stamp."), Vector("center", "World position [x,z]; one end of a ramp.", length: 2),
            new Parameter("radius", "number", "Radius in metres; half the width of a ramp, half the side of a stamp."), Number("strength", "0 to 1. Defaults to 1."),
            Number("falloff", "Share of the radius that fades out, 0 to 1. Defaults to 1."), Value("curve", "How it fades: Smooth, Linear, Dome or Peak.", false),
            Number("amount", "Metres that Raise, Lower, Noise and Stamp move the ground. Defaults to 1."),
            Number("height", "World height for SetHeight, and optionally for Flatten and the start of a Ramp."), Vector("end", "Other end of a Ramp [x,z].", false, 2),
            Number("endHeight", "World height of the other end. Defaults to the ground there."), Number("scale", "Metres between the hills of Noise. Defaults to 8."),
            new Parameter("seed", "integer", "Pattern of Noise.", false), Value("stamp", "Asset key of a square grey image for Stamp.", false), Number("rotation", "Turns a stamp, in degrees."), OnEditLayer]),
        Sync("terrain_heights_get", "Read the heights of a rectangle of samples in metres, row by row.", true, args =>
        {
            var scene = project.Load(args.Text("scene")).Scene;
            var field = new LandscapeEditing(Assets).Field(Terrain(scene), scene);
            var rect = Samples(args) ?? (Point(args, "center") is { } center && args.Number("radius") is { } radius
                ? field.SamplesIn(center - new Vector2(radius), center + new Vector2(radius)) : throw new ArgumentException("Give samples, or center and radius."));
            if ((long)rect.Width * rect.Height > MaxHeights) throw new ArgumentException($"Read at most {MaxHeights} heights at a time, or export the heightmap.");
            return new { samples = new[] { rect.X, rect.Y, rect.Width, rect.Height }, heights = field.ReadHeights(rect), field.CellSize, side = field.Samples,
                origin = new[] { field.Origin.X, field.Origin.Y }, min = field.MinHeight, max = field.MaxHeight };
        }, [Scene(), SampleRect(false), Vector("center", "Instead of samples: world position [x,z].", false, 2), Number("radius", "Metres around center.")]),
        Change("terrain_heights_set", "Give a rectangle of samples new heights in metres, row by row.", (scene, args) =>
        {
            var heights = args.Vector("heights")!;
            return Sculpt(scene, args, (field, layer) => field.Sculpted(Samples(args)!.Value, heights, layer));
        }, [SampleRect(true), new Parameter("heights", "array", "width x height world heights.", ElementType: "number"), OnEditLayer]),
        Change("terrain_heights_reset", "Take back everything that was sculpted on the base, or on an edit layer.", (scene, args) => Sculpt(scene, args, (_, _) => null), [OnEditLayer], destructive: true),
        Change("terrain_resize", "Change the samples per side, the size in metres, or both. Sculpting, painting and holes stay.", (scene, args) =>
        {
            var editing = new LandscapeEditing(Assets);
            var resized = editing.Resize(Terrain(scene), args.Index("samples"), args.Number("size"), args.Flag("keepGround") ?? false);
            editing.Validate(resized);
            scene.Landscape = resized;
            return Extent(editing.Field(resized, scene));
        }, [new Parameter("samples", "integer", "Per side: a multiple of chunkCells plus one, up to 2049.", false), Number("size", "Side in metres."),
            Flag("keepGround", "With a new size, leave the ground where it is and cut it off or carry its edge on. By default the landscape stretches.", false)]),
        Sync("terrain_heightmap_export", "Write the heights as a 16-bit grey image. With the reported baseHeight and height, asset_import_heightmap and terrain_set make the same ground from it.", false, args =>
        {
            var scene = project.Load(args.Text("scene")).Scene;
            var field = new LandscapeEditing(Assets).Field(Terrain(scene), scene);
            var path = Path.GetFullPath(Path.Combine(project.PathOnDisk, args.Text("path")));
            LandscapeEditing.Export(field, path, args.Flag("overwrite") ?? false);
            return new { path, samples = field.Samples, size = field.WorldSize, baseHeight = field.MinHeight, height = field.MaxHeight - field.MinHeight };
        }, [Scene(), Value("path", "File to write, ending in .png, .raw or .r16: a full path, or one relative to the project folder."), Flag("overwrite", "Replace a file that exists.", false)]),
        Sync("terrain_layers", "List the terrain's layers with their settings, the share of the ground each covers, and the holes.", true, args =>
        {
            var scene = project.Load(args.Text("scene")).Scene;
            var terrain = Terrain(scene);
            var field = new LandscapeEditing(Assets).Field(terrain, scene);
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
            var scene = project.Load(args.Text("scene")).Scene;
            var terrain = Terrain(scene);
            var field = new LandscapeEditing(Assets).Field(terrain, scene);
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

    private const int MaxHeights = 65536;

    private static Parameter SampleRect(bool required) => new("samples", "array", "Rectangle of samples [x,z,width,height], counted from the corner with the lowest X and Z.", required, 4, "integer");

    private static TexelRect? Samples(JsonElement args) => args.Vector("samples") is not { } rect ? null
        : rect.Length == 4 ? new((int)rect[0], (int)rect[1], (int)rect[2], (int)rect[3]) : throw new ArgumentException("samples needs x, z, width and height.");

    private static Vector2? Point(JsonElement args, string name) => args.Vector(name) is not { } point ? null
        : point.Length == 2 ? new(point[0], point[1]) : throw new ArgumentException($"{name} needs world X and Z.");

    private object Sculpt(Scene scene, JsonElement args, Func<Heightfield, Guid?, TerrainSculpt?> edit)
    {
        var terrain = Terrain(scene);
        var layer = EditLayer(args, terrain);
        var field = new LandscapeEditing(Assets).Field(terrain, scene);
        var moved = new TexelRect();
        field.HeightsChanged += change => moved = moved.Union(change.Rect);
        new TerrainStroke(scene, field, () => field.Compose(scene.Landscape!.Sculpt, scene.Landscape.EditLayers, scene, Assets.ReadStamp), layer).Apply(edit(field, layer));
        return new { samples = new[] { moved.X, moved.Y, moved.Width, moved.Height }, terrain = Extent(field), sculptedTiles = scene.Landscape!.SculptOf(layer ?? Guid.Empty)?.TileCount ?? 0 };
    }

    /// <summary>The settings without the sculpted heights, which may take megabytes; terrain_heights_get reads those.</summary>
    private static JsonObject? TerrainInfo(LandscapeSettings? terrain)
    {
        if (terrain is null) return null;
        var state = JsonSerializer.SerializeToNode(terrain.WithoutSculpts() with { EditLayers = null }, Workspace.Json)!.AsObject();
        state.Remove("sculpt");
        state["sculptedTiles"] = terrain.Sculpt?.TileCount ?? 0;
        if (terrain.EditLayers is { } layers) state["editLayers"] = new JsonArray([.. layers.Select(EditLayerInfo)]);
        return state;
    }

    private static object Extent(Heightfield field) => new { samples = field.Samples, size = field.WorldSize, min = field.MinHeight, max = field.MaxHeight };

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
