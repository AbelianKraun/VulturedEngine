using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured.Editor;

internal sealed class SceneRays(ProjectAssets assets)
{
    private readonly HashSet<string> _imported = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MeshData> _parts = new(StringComparer.Ordinal);
    private readonly Dictionary<MeshData, SceneQueries.RayGeometry> _bounds = [];

    public object Cast(Scene scene, Ray ray, RaycastPrecision precision, float limit, bool backFaces, bool all)
    {
        if (!float.IsFinite(ray.Direction.LengthSquared()) || ray.Direction.LengthSquared() < 1e-12f)
            throw new ArgumentException("The ray needs a nonzero, finite direction.");
        if (!float.IsFinite(limit) || limit <= 0) throw new ArgumentException("maxDistance must be finite and positive.");
        var hits = new List<SceneHit>();
        if (all) SceneQueries.RaycastAllWith(scene.Root, Geometry, ray, hits, limit, precision, backFaces);
        else if (SceneQueries.RaycastWith(scene.Root, Geometry, ray, out var hit, limit, precision, backFaces)) hits.Add(hit);
        var result = hits.Select(hit => new
        {
            nodeId = hit.Node.Id, hit.Node.Name, hit.Distance,
            point = SceneEditing.Components(hit.Point), normal = SceneEditing.Components(hit.Normal), hit.Triangle,
            texCoord = new[] { hit.TexCoord.X, hit.TexCoord.Y }, barycentric = SceneEditing.Components(hit.Barycentric), hit.BackFace,
        }).ToArray();
        return new { hits = result };
    }

    private SceneQueries.RayGeometry? Geometry(Node node)
    {
        if (node.Components?.Cable is not null) return CableGeometry(node);
        if (node.Runtime.WorldCanvas?.Quad is { Source: { } screen } quad && node.Components?.MeshRenderer is null) return new(quad.Bounds, quad.LocalBox, screen);
        if (!node.Transient && node.Components?.WorldCanvas is null && node.Components?.MeshRenderer?.Material is null && node.Components?.Path is not { Geometry: not PathGeometry.None }
            && node.Components?.Surface is null) return null;
        var mesh = MeshFor(node);
        if (mesh is null || mesh.Vertices.Count == 0) return null;
        if (_bounds.TryGetValue(mesh, out var value)) return value;
        var vertices = CollectionsMarshal.AsSpan(mesh.Vertices);
        return _bounds[mesh] = new(BoundingSphere.FromPoints(vertices), Aabb.FromVertices(vertices), mesh);
    }

    /// <summary>The tube of a cable as it hangs now, in the node's space.</summary>
    private static SceneQueries.RayGeometry? CableGeometry(Node node)
    {
        if (node.Components!.MeshRenderer is null || node.Runtime.Cable!.Draw(0)?.Source is not { } tube || !Matrix4x4.Invert(node.WorldMatrix, out var inverse)) return null;
        var local = new MeshData();
        local.Indices.AddRange(tube.Indices);
        foreach (var vertex in tube.Vertices)
            local.Vertices.Add(vertex with { Position = Vector3.Transform(vertex.Position, inverse), Normal = Vector3.TransformNormal(vertex.Normal, inverse) });
        var vertices = CollectionsMarshal.AsSpan(local.Vertices);
        return new(BoundingSphere.FromPoints(vertices), Aabb.FromVertices(vertices), local);
    }

    public MeshData? MeshFor(Node node) => node.Components?.Path is { Geometry: not PathGeometry.None } path ? PathEditing.BuildMesh(path, assets)
        : node.Components?.MeshRenderer?.Mesh is { } key ? ReadMesh(key) : null;

    private MeshData? ReadMesh(string key)
    {
        if (_parts.TryGetValue(key, out var mesh)) return mesh;
        if (key.StartsWith("builtin:", StringComparison.Ordinal)) return _parts[key] = SceneEditing.PrimitiveMesh(key);
        if (key.StartsWith("glb:", StringComparison.Ordinal) && key.IndexOf('#') is >= 4 and var separator)
        {
            var asset = key[4..separator];
            if (_imported.Add(asset)) ModelHierarchy.CreateHierarchy(assets.Read(asset), asset, (part, mesh) => _parts[part] = mesh.Data);
            return _parts.GetValueOrDefault(key);
        }
        return null;
    }
}
