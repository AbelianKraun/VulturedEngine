using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Splines;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] TerrainEditLayerTools() =>
    [
        Sync("terrain_edit_layers", "List the edits over the base of the terrain, from the first to the last: sculpted layers, noise, stamps, roads and rivers.", true, args =>
        {
            var terrain = Terrain(project.Load(args.Text("scene")).Scene);
            return new { layers = (terrain.EditLayers ?? []).Select(EditLayerInfo).ToArray(), maxLayers = TerrainEditLayers.Most };
        }, [Scene()]),
        Change("terrain_edit_layer_add", "Add an edit layer. Without noise, stamp or spline it is empty, for terrain_sculpt and terrain_paint with editLayer.", (scene, args) =>
        {
            var layer = ReadEditLayer(new(), args);
            return SetEditLayers(scene, TerrainEditLayers.Add(Terrain(scene).EditLayers, layer, args.Index("index")), layer.Id);
        }, [EditLayerSettings(false), new Parameter("index", "integer", "Place in the list. Omit to put it over the others.", false)]),
        Change("terrain_edit_layer_set", "Change settings of an edit layer: turn it off, weaken it, or change what it makes.", (scene, args) =>
        {
            var layers = Terrain(scene).EditLayers;
            var id = EditLayerId(args);
            return SetEditLayers(scene, TerrainEditLayers.Set(layers, ReadEditLayer((layers ?? [])[TerrainEditLayers.Find(layers, id)], args)), id);
        }, [EditLayerParameter, EditLayerSettings(true)]),
        Change("terrain_edit_layer_move", "Move an edit layer in the list. Later layers go over earlier ones.", (scene, args) =>
        {
            var id = EditLayerId(args);
            return SetEditLayers(scene, TerrainEditLayers.Move(Terrain(scene).EditLayers, id, args.Index("to")!.Value), id);
        }, [EditLayerParameter, new Parameter("to", "integer", "Place in the list from 0.")]),
        Change("terrain_edit_layer_remove", "Remove an edit layer with everything on it. The node of a road or river stays.", (scene, args) =>
            SetEditLayers(scene, TerrainEditLayers.Remove(Terrain(scene).EditLayers, EditLayerId(args)), null), [EditLayerParameter], destructive: true),
        Change("terrain_road_create", "Add a road: a node with a spline and its mesh, and the edit layer that levels the ground under it.", (scene, args) =>
            CreatePath(scene, args, TerrainSplineKind.Road), [PathName, PathPoints, Number("width", "Metres. Defaults to 6."), PathLayer]),
        Change("terrain_river_create", "Add a river: a node with a spline and flowing water, and the edit layer that carves its bed.", (scene, args) =>
            CreatePath(scene, args, TerrainSplineKind.River), [PathName, PathPoints, Number("width", "Metres. Defaults to 8."), Number("depth", "Metres of water in the middle. Defaults to 1.5."), PathLayer]),
        Change("spline_point_set", "Move a control point of a spline or change its width, roll or tangents. Roads and rivers of the terrain follow.", (scene, args) =>
        {
            var (node, path, index) = PathPoint(scene, args);
            return SetPath(node, TerrainPathEditing.Set(path, index, ReadPoint(node, path.Points[index], args)), index);
        }, [NodeId(), PointIndex, Vector("position", "World position.", false), .. PointFields]),
        Change("spline_point_add", "Add a control point to a spline.", (scene, args) =>
        {
            var (node, path) = PathOf(scene, args);
            var place = SceneEditing.Vector(args.Vector("position")!, "position");
            if (args.Index("index") is not { } index) (path, index) = TerrainPathEditing.Insert(path, ToNode(node, place));
            else
            {
                if (index < 0 || index > path.Points.Length) throw new ArgumentException($"index must be 0–{path.Points.Length}.");
                List<SplinePoint> points = [.. path.Points];
                points.Insert(index, new(ToNode(node, place)));
                path = path with { Points = [.. points] };
            }
            return SetPath(node, TerrainPathEditing.Set(path, index, ReadPoint(node, path.Points[index], args)), index);
        }, [NodeId(), Vector("position", "World position."), new Parameter("index", "integer", "Place among the points. Omit to put it between the two it lies nearest.", false), .. PointFields]),
        Change("spline_point_remove", "Remove a control point of a spline.", (scene, args) =>
        {
            var (node, path, index) = PathPoint(scene, args);
            return SetPath(node, TerrainPathEditing.Remove(path, index), null);
        }, [NodeId(), PointIndex], destructive: true),
    ];

    private static readonly Parameter OnEditLayer = new("editLayer", "string", "UUID of the edit layer to work on; terrain_edit_layers lists them. Omit for the base.", false);
    private static readonly Parameter EditLayerParameter = new("editLayer", "string", "UUID from terrain_edit_layers.");
    private static readonly Parameter PathName = new("name", "string", "Name of the node and the layer.", false);
    private static readonly Parameter PathPoints = new("points", "array", "Two or more world positions: [x,y,z], or [x,z] to lay the path on the ground there.", ElementType: "array");
    private static readonly Parameter PathLayer = new("layer", "integer", "Terrain material painted under it; terrain_layers lists them.", false);
    private static readonly Parameter PointIndex = new("index", "integer", "Control point from 0.");
    private static readonly Parameter[] PointFields =
    [
        Number("scale", "Multiplies the width of the path there."), Number("rollDegrees", "Turn about the direction of travel."),
        Vector("handleIn", "Incoming tangent of a Bezier spline, as an offset in the node's space.", false), Vector("handleOut", "Outgoing tangent.", false),
    ];

    private static Parameter EditLayerSettings(bool required) => new("settings", "object",
        "Partial settings: name, enabled, opacity, blend (Add, Max, Min or Replace), and one of noise {amount, scale, seed, level, center, radius, falloff}, "
        + "stamp {image, center, size, height, rotationDegrees, falloff, level} or spline {node, kind (Road or River), shoulder, falloff, depth, bank, layer, strength, paintMargin, clearFoliage, clearMargin}.", required);

    /// <summary>Whether a command changes the edit layers, or a node that the spline of one of them stands on.</summary>
    private static bool MovesGround(string command, Scene scene, JsonElement args)
    {
        if (scene.Landscape is not { } terrain) return false;
        if (command.StartsWith("terrain_edit_layer_", StringComparison.Ordinal) || command is "terrain_road_create" or "terrain_river_create") return true;
        if (terrain.EditLayers is not { } layers) return false;
        var ids = new HashSet<Guid>();
        if (args.TryGetProperty("nodeId", out var one)) Take(one);
        if (args.TryGetProperty("nodeIds", out var several) && several.ValueKind == JsonValueKind.Array) foreach (var each in several.EnumerateArray()) Take(each);
        return Vultured.Scene.AuthoredNodes(scene.Root).Where(node => layers.Any(layer => layer.Spline?.Node == node.Id)).Any(IsNamed);

        void Take(JsonElement text) { if (Guid.TryParse(text.ToString(), out var id)) ids.Add(id); }
        bool IsNamed(Node node) => ids.Contains(node.Id) || node.Parent is { } parent && IsNamed(parent);
    }

    private static Guid EditLayerId(JsonElement args) => args.Id("editLayer");

    /// <summary>The edit layer that a brush works on, or null for the base.</summary>
    private static Guid? EditLayer(JsonElement args, LandscapeSettings terrain)
    {
        if (args.TextOrNull("editLayer") is null) return null;
        var id = args.Id("editLayer");
        TerrainEditLayers.Find(terrain.EditLayers, id);
        return id;
    }

    private static JsonNode EditLayerInfo(TerrainEditLayer layer)
    {
        var state = JsonSerializer.SerializeToNode(layer with { Sculpt = null, Brushes = null }, Workspace.Json)!.AsObject();
        state["kind"] = layer.Kind.ToString();
        if (layer.Kind == TerrainLayerKind.Sculpt) (state["sculptedTiles"], state["brushCount"]) = (layer.Sculpt?.TileCount ?? 0, layer.Brushes?.Length ?? 0);
        return state;
    }

    private static TerrainEditLayer ReadEditLayer(TerrainEditLayer layer, JsonElement args)
    {
        if (!args.TryGetProperty("settings", out var settings) || settings.ValueKind == JsonValueKind.Null) return layer;
        var patch = JsonNode.Parse(settings.GetRawText())!.AsObject();
        // Every setting, so that a misspelt one is refused and a new source starts from its defaults.
        var state = JsonSerializer.SerializeToNode(layer with
        {
            Sculpt = null, Brushes = null, Noise = layer.Noise ?? new(), Stamp = layer.Stamp ?? new(""), Spline = layer.Spline ?? new(Guid.Empty),
        }, Workspace.Json)!.AsObject();
        state["noise"]!.AsObject().TryAdd("radius", null);
        state["spline"]!.AsObject().TryAdd("layer", null);
        foreach (var key in new[] { "id", "sculpt", "brushes" }) state.Remove(key);
        foreach (var (key, held) in new[] { ("noise", layer.Noise is not null), ("stamp", layer.Stamp is not null), ("spline", layer.Spline is not null) })
            if (!held && patch[key] is null) state[key] = null;
        foreach (var key in new[] { "noise", "stamp", "spline" })
            if (patch.ContainsKey(key) && patch[key] is null) state[key] = null;
        Merge(state, patch);
        return state.Deserialize<TerrainEditLayer>(Workspace.Json)! with { Id = layer.Id, Sculpt = layer.Sculpt, Brushes = layer.Brushes };
    }

    private object SetEditLayers(Scene scene, TerrainEditLayer[]? layers, Guid? changed)
    {
        var terrain = Terrain(scene) with { EditLayers = layers };
        var editing = new LandscapeEditing(Assets);
        editing.Validate(terrain);
        if (changed is { } id && layers![TerrainEditLayers.Find(layers, id)].Spline is { } spline && SceneEditing.Find(scene, spline.Node).Components?.Path is null)
            throw new ArgumentException("spline.node has to be a node with a Spline path component.");
        scene.Landscape = terrain;
        return new { editLayer = changed, layers = (layers ?? []).Select(EditLayerInfo).ToArray(), terrain = Extent(editing.Field(terrain, scene)) };
    }

    private object CreatePath(Scene scene, JsonElement args, TerrainSplineKind kind)
    {
        var editing = new LandscapeEditing(Assets);
        var points = args.GetProperty("points").Deserialize<float[][]>() is { Length: >= 2 } given && given.All(point => point is { Length: 2 or 3 } && point.All(float.IsFinite)) ? given
            : throw new ArgumentException("points needs two or more positions of the form [x,y,z] or [x,z].");
        if (points.Any(point => point.Length != points[0].Length)) throw new ArgumentException("Give every point as [x,y,z], or every point as [x,z].");
        var places = points[0].Length == 3 ? points.Select(point => new Vector3(point[0], point[1], point[2])).ToArray()
            : TerrainPathEditing.Drape(editing.Field(Terrain(scene), scene), points.Select(point => new Vector2(point[0], point[1])), kind);
        var (node, layer) = TerrainPathEditing.Create(scene, kind, args.TextOrNull("name") ?? kind.ToString(), places,
            args.Number("width") ?? (kind == TerrainSplineKind.Road ? 6 : 8), args.Number("depth") ?? 1.5f, args.Index("layer"));
        editing.Validate(scene.Landscape!);
        return new { nodeId = node.Id, editLayer = layer.Id, length = ScenePaths.Curve(node.Components!.Path!).Length, points = places.Select(SceneEditing.Components).ToArray() };
    }

    private static (Node Node, PathSettings Path) PathOf(Scene scene, JsonElement args)
    {
        var node = SceneEditing.Find(scene, args.Id("nodeId"));
        return (node, node.Components?.Path ?? throw new ArgumentException("The selected node has no spline."));
    }

    private static (Node Node, PathSettings Path, int Index) PathPoint(Scene scene, JsonElement args)
    {
        var (node, path) = PathOf(scene, args);
        return args.Index("index") is { } index && index >= 0 && index < path.Points.Length ? (node, path, index)
            : throw new ArgumentException($"index must be 0–{path.Points.Length - 1}.");
    }

    private static Vector3 ToNode(Node node, Vector3 place) => Matrix4x4.Invert(node.WorldMatrix, out var inverse) ? Vector3.Transform(place, inverse)
        : throw new ArgumentException("The node has no size in some direction.");

    private static SplinePoint ReadPoint(Node node, SplinePoint point, JsonElement args) => point with
    {
        Position = Place(args, "position") is { } place ? ToNode(node, place) : point.Position,
        Scale = args.Number("scale") ?? point.Scale, Roll = args.Number("rollDegrees") is { } roll ? float.DegreesToRadians(roll) : point.Roll,
        HandleIn = Place(args, "handleIn") ?? point.HandleIn, HandleOut = Place(args, "handleOut") ?? point.HandleOut,
    };

    private object SetPath(Node node, PathSettings path, int? index)
    {
        PathEditing.Validate(path, Assets);
        node.Components = node.Components! with { Path = path };
        return new
        {
            index, length = ScenePaths.Curve(path).Length,
            points = path.Points.Select(point => new
            {
                position = SceneEditing.Components(Vector3.Transform(point.Position, node.WorldMatrix)), point.Scale, rollDegrees = float.RadiansToDegrees(point.Roll),
            }).ToArray(),
        };
    }
}
