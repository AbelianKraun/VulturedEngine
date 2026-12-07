using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured.Editor;

internal sealed class SceneRays(ProjectAssets assets)
{
    private readonly Dictionary<string, ImportedModel> _imported = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MeshData> _parts = new(StringComparer.Ordinal);
    private readonly Dictionary<Node, Node> _owners = [];
    private readonly Dictionary<MeshData, SceneQueries.RayGeometry> _bounds = [];

    public object Cast(Scene scene, Ray ray, RaycastPrecision precision, float limit, bool backFaces, bool all)
    {
        if (!float.IsFinite(ray.Direction.LengthSquared()) || ray.Direction.LengthSquared() < 1e-12f)
            throw new ArgumentException("The ray needs a nonzero, finite direction.");
        if (!float.IsFinite(limit) || limit <= 0) throw new ArgumentException("maxDistance must be finite and positive.");
        foreach (var node in SceneEditing.Traverse(scene.Root).ToArray())
            if (node.Components?.Model?.Asset is { } asset)
            {
                var proxy = LoadModel(asset);
                foreach (var descendant in SceneEditing.Traverse(proxy)) _owners[descendant] = node;
                node.Add(proxy);
            }
        var hits = new List<SceneHit>();
        if (all) SceneQueries.RaycastAllWith(scene.Root, Geometry, ray, hits, limit, precision, backFaces);
        else if (SceneQueries.RaycastWith(scene.Root, Geometry, ray, out var hit, limit, precision, backFaces)) hits.Add(hit);
        var result = hits.Select(hit => new
        {
            nodeId = _owners.GetValueOrDefault(hit.Node, hit.Node).Id, hit.Node.Name, hit.Distance,
            point = SceneEditing.Components(hit.Point), normal = SceneEditing.Components(hit.Normal), hit.Triangle,
            texCoord = new[] { hit.TexCoord.X, hit.TexCoord.Y }, barycentric = SceneEditing.Components(hit.Barycentric), hit.BackFace,
        }).ToArray();
        return new { hits = result };
    }

    private SceneQueries.RayGeometry? Geometry(Node node)
    {
        if (!node.Transient && node.Components?.MeshRenderer?.Material is null && node.Components?.Path is not { Geometry: not PathGeometry.None }
            && node.Components?.Surface is null) return null;
        var mesh = MeshFor(node);
        if (mesh is null || mesh.Vertices.Count == 0) return null;
        if (_bounds.TryGetValue(mesh, out var value)) return value;
        var vertices = CollectionsMarshal.AsSpan(mesh.Vertices);
        return _bounds[mesh] = new(BoundingSphere.FromPoints(vertices), Aabb.FromVertices(vertices), mesh);
    }

    public MeshData? MeshFor(Node node) => node.Components?.Path is { Geometry: not PathGeometry.None } path ? PathEditing.BuildMesh(path, assets)
        : node.Components?.MeshRenderer?.Mesh is { } key ? ReadMesh(key) : null;

    private MeshData? ReadMesh(string key)
    {
        if (_parts.TryGetValue(key, out var mesh)) return mesh;
        if (key.StartsWith("builtin:", StringComparison.Ordinal)) return _parts[key] = SceneEditing.PrimitiveMesh(key);
        if (key.StartsWith("glb:", StringComparison.Ordinal) && key.IndexOf('#') is >= 4 and var separator)
        {
            LoadModel(key[4..separator]);
            return _parts.GetValueOrDefault(key);
        }
        return null;
    }

    private Node LoadModel(string asset)
    {
        if (!_imported.TryGetValue(asset, out var model)) _imported[asset] = model = assets.Read(asset);
        return ProjectAssets.CreateHierarchy(model, asset, (key, mesh) => _parts[key] = mesh);
    }
}
