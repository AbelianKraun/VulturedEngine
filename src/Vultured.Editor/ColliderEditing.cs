using System.Diagnostics;
using System.Numerics;
using Vultured.Physics;

namespace Vultured.Editor;

internal static class ColliderEditing
{
    /// <summary>
    /// <paramref name="settings"/> sized to the mesh of its node or, when that draws none, to the meshes of the nodes below it
    /// that have no body of their own.
    /// </summary>
    public static ColliderSettings Fit(Node node, ColliderSettings settings, Func<Node, MeshData?> geometry)
    {
        if (settings.Shape is not (BodyShape.Box or BodyShape.Sphere or BodyShape.Capsule)) throw new ArgumentException("Only a box, a sphere or a capsule is fitted: the mesh shapes follow the mesh.");
        var mesh = geometry(node) ?? Below(node, geometry) ?? throw new ArgumentException($"'{node.Name}' and the nodes below it have no mesh.");
        return ColliderFit.ToMesh(settings, mesh, Matrix4x4.Decompose(node.WorldMatrix, out var scale, out _, out _) ? scale : null);
    }

    private static MeshData? Below(Node node, Func<Node, MeshData?> geometry)
    {
        var merged = new MeshData();
        Add(node);
        return merged.Vertices.Count == 0 ? null : merged;

        void Add(Node parent)
        {
            foreach (var child in parent.Children)
            {
                if (child.Transient || child.Components?.Body is not null) continue;
                if (geometry(child) is { } mesh)
                {
                    var place = CompoundShapes.ToBody(child, node);
                    foreach (var vertex in mesh.Vertices) merged.Vertices.Add(vertex with { Position = Vector3.Transform(vertex.Position, place) });
                }
                Add(child);
            }
        }
    }
}

internal sealed partial class EditorTools
{
    private Operation[] ColliderTools() =>
    [
        Sync("collider_list", "List the shapes that make up the body a node belongs to: their node, index in its Colliders component (-1 for the shape of the Physics body component), name and settings.", true, args =>
        {
            var node = SceneEditing.Find(project.Load(args.Text("scene")).Scene, args.Id("nodeId"));
            var body = CompoundShapes.BodyOf(node) ?? throw new ArgumentException($"'{node.Name}' has no Physics body on it or above it.");
            return new
            {
                bodyId = body.Id, body.Name,
                shapes = CompoundShapes.Of(body).Select(part => new { nodeId = part.Node.Id, index = part.Index, name = part.Name, settings = part.Settings }).ToArray(),
            };
        }, [Scene(), NodeId()]),
        Change("collider_fit", "Size a box, sphere or capsule collider to the mesh of its node, or to the meshes below it when it draws none.", (scene, args) =>
        {
            var node = SceneEditing.Find(scene, args.Id("nodeId"));
            var index = Index(args.Number("index"));
            var fitted = ColliderEditing.Fit(node, Collider(node, index), new SceneRays(Assets).MeshFor);
            if (index < 0) node.Components = node.Components! with { Body = fitted.To(node.Components.Body!) };
            else
            {
                var shapes = node.Components!.Colliders!.Shapes.ToArray();
                shapes[index] = fitted;
                node.Components = node.Components with { Colliders = new() { Shapes = shapes } };
            }
            return new { nodeId = node.Id, index, settings = fitted };
        }, [NodeId(), Number("index", "Place in the Colliders component, or -1 for the shape of the Physics body component (the default).")]),
        Sync("collider_split", "Split the mesh of a ConvexPieces collider into hulls, keep them in the Library, and return their size and the time it took.", true, args =>
        {
            var node = SceneEditing.Find(project.Load(args.Text("scene")).Scene, args.Id("nodeId"));
            var settings = Collider(node, Index(args.Number("index")));
            if (settings.Shape != BodyShape.ConvexPieces) throw new ArgumentException("The shape of the collider is not ConvexPieces.");
            var mesh = new SceneRays(Assets).MeshFor(node) ?? throw new ArgumentException($"'{node.Name}' has no mesh.");
            var clock = Stopwatch.StartNew();
            var hulls = Assets.SplitConvex(mesh, settings.Decomposition);
            return new
            {
                triangles = mesh.Indices.Count / 3, milliseconds = Math.Round(clock.Elapsed.TotalMilliseconds, 1),
                hulls = hulls.Select(hull => new { vertices = hull.Vertices.Select(vertex => vertex.Position).Distinct().Count(), volume = ConvexDecomposition.Volume(hull) }).ToArray(),
            };
        }, [Scene(), NodeId(), Number("index", "Place in the Colliders component, or -1 for the shape of the Physics body component (the default).")]),
    ];

    private static int Index(float? value) => value is not { } index ? -1 : index == MathF.Floor(index) ? (int)index : throw new ArgumentException("index is a whole number.");

    private static ColliderSettings Collider(Node node, int index) =>
        index < 0 ? node.Components?.Body is { } body ? ColliderSettings.Of(body) : throw new ArgumentException($"'{node.Name}' has no Physics body.")
        : node.Components?.Colliders?.Shapes is { } shapes && index < shapes.Length ? shapes[index]
        : throw new ArgumentException($"'{node.Name}' has no collider {index}.");
}
