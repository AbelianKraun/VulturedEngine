using System.Numerics;
using System.Text.Json;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] PlacementTools() =>
    [
        Change("nodes_settle", "Let objects fall under gravity onto the colliders of the scene, which stands still, and keep the poses they come to rest in. An object without a collider falls as the convex pieces of its meshes; one that finds nothing below it stays where it was.", (scene, args) =>
        {
            var ids = args.Strings("nodeIds")!.Select(Guid.Parse).Distinct().ToArray();
            if (ids.Length == 0) throw new ArgumentException("Name at least one node.");
            return Settle(scene, [.. ids.Select(id => SceneEditing.Find(scene, id))], args);
        }, [new Parameter("nodeIds", "array", "The objects that fall, each with everything below it.", ElementType: "string"), .. PlacementParameters()]),
        Change("nodes_scatter", "Add copies of a prefab or model above a circle, let them fall onto the scene and keep them where they come to rest.", (scene, args) =>
        {
            var asset = args.Text("asset");
            if (AssetDrop.Kind(asset) is not (AssetDropKind.Prefab or AssetDropKind.Model)) throw new ArgumentException("asset is a prefab or a model under Assets.");
            var geometry = new SceneRays(Assets).MeshFor;
            var copies = PhysicsPlacement.Scatter(scene, () => AssetDrop.Instantiate(project, Assets, scene, asset), Place(args, "center") ?? Vector3.Zero,
                args.Number("radius") ?? 1, args.Index("count") ?? 10, Assets, geometry, args.Index("seed") ?? 1);
            return Settle(scene, copies, args, remove: true);
        }, [Value("asset", "Path of the prefab or model under Assets."), Vector("center", "World centre of the circle, on the surface.", false),
            Number("radius", "Radius of the circle in metres. Defaults to 1."), new Parameter("count", "integer", $"How many copies, 1 to {PhysicsPlacement.MaxCopies}. Defaults to 10.", false), .. PlacementParameters()]),
        Change("node_snap_surface", "Put an object on the first drawn surface or terrain along a ray, resting on its lowest point and turned to the surface's normal. Without a ray it goes straight down.", (scene, args) =>
        {
            var node = SceneEditing.Find(scene, args.Id("nodeId"));
            if (node.Parent is null) throw new ArgumentException("Choose an object, not the scene root.");
            var rays = new SceneRays(Assets);
            var origin = Place(args, "origin");
            var direction = Place(args, "direction") ?? -Vector3.UnitY;
            if (direction.LengthSquared() < 1e-8f) throw new ArgumentException("The ray needs a direction.");
            var hit = SurfaceSnap.Find(scene, new(origin ?? SurfaceSnap.Bounds(node, rays.MeshFor).Center, direction), SceneEditing.Traverse(node).ToHashSet(), rays.Geometry,
                scene.Landscape is { } landscape ? new LandscapeEditing(Assets).Field(landscape, scene) : null) ?? throw new ArgumentException("The ray hits no surface.");
            SurfaceSnap.Place(node, hit.Point, hit.Normal, args.Flag("align") ?? true, rays.MeshFor);
            return new { node = SceneEditing.Describe(node), point = SceneEditing.Components(hit.Point), normal = SceneEditing.Components(hit.Normal), surfaceId = hit.Node?.Id };
        }, [NodeId(), Vector("origin", "World origin of the ray. Defaults to the middle of the object.", false), Vector("direction", "World direction of the ray. Defaults to straight down.", false),
            Flag("align", "Turn the object's up axis to the normal. Defaults to true.", false)]),
    ];

    private static Parameter[] PlacementParameters() =>
    [
        Number("seconds", "Longest simulated time, 0.1 to 60. Defaults to 6. Scattered copies that are still in the air above something get up to 60."), Number("spin", "Fastest random turn the objects start with, in degrees per second. Defaults to 0."),
        new Parameter("seed", "integer", "Picks another random result. Defaults to 1.", false), Flag("meshes", "Also land on drawn meshes and terrain that have no collider.", false),
    ];

    private object Settle(Scene scene, Node[] nodes, JsonElement args, bool remove = false)
    {
        var defaults = new PlacementOptions();
        using var placement = new PhysicsPlacement(scene, nodes, Assets, new SceneRays(Assets).MeshFor, new()
        {
            Seconds = args.Number("seconds") ?? defaults.Seconds, Spin = args.Number("spin") ?? defaults.Spin, Seed = args.Index("seed") ?? defaults.Seed,
            Meshes = args.Flag("meshes") ?? defaults.Meshes, WaitForLanding = remove,
        });
        placement.Complete();
        var results = placement.Keep();
        if (remove)
            foreach (var (node, outcome) in results)
                if (outcome == PlacementOutcome.Fell) node.Parent?.Remove(node);
        return new
        {
            seconds = MathF.Round(placement.Elapsed, 2),
            nodes = results.Select(result => new
            {
                nodeId = result.Node.Id, result.Node.Name, outcome = result.Outcome.ToString(),
                position = SceneEditing.Components(result.Node.WorldMatrix.Translation), rotation = result.Node.Transform.Rotation is var turn ? new[] { turn.X, turn.Y, turn.Z, turn.W } : [],
            }).ToArray(),
        };
    }
}
