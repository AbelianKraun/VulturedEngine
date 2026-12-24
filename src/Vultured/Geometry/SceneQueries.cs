using System.Numerics;

namespace Vultured;

/// <summary>A ray hit on a triangle of a <see cref="MeshData"/>, all in the mesh's own space.</summary>
/// <param name="Triangle">Index of the triangle; its first vertex index is <c>3 * Triangle</c>.</param>
/// <param name="Barycentric">Weights of the triangle's three vertices, in index order, adding up to one.</param>
/// <param name="Normal">Vertex normals interpolated across the triangle and normalised.</param>
/// <param name="FaceNormal">Normal of the triangle's plane, pointing to its front (counter-clockwise) side.</param>
/// <param name="BackFace">The ray reached the back of the triangle.</param>
public readonly record struct MeshRayHit(
    float Distance, int Triangle, Vector3 Barycentric, Vector3 Point, Vector3 Normal, Vector3 FaceNormal, Vector2 TexCoord, bool BackFace);

/// <summary>How closely <see cref="SceneQueries.Raycast(Scene, Ray, out SceneHit, float, RaycastPrecision, bool)"/> follows a node's shape.</summary>
public enum RaycastPrecision
{
    /// <summary>The node's world bounding sphere. Cheapest.</summary>
    BoundingSphere,

    /// <summary>The mesh's box transformed into world space, so it is a box in the node's own axes.</summary>
    BoundingBox,

    /// <summary>The mesh's triangles, through a bounding volume hierarchy. Needs <see cref="Mesh.Source"/>; nodes without it fall back to <see cref="BoundingBox"/>.</summary>
    Triangles,
}

/// <summary>A ray hit on a scene node. Triangle fields are only filled for <see cref="RaycastPrecision.Triangles"/>.</summary>
/// <param name="Distance">Along the ray, in the units of its normalised direction.</param>
/// <param name="Normal">Interpolated surface normal in world space (the bound's face normal for the coarser precisions).</param>
/// <param name="FaceNormal">Flat normal of the triangle in world space.</param>
/// <param name="Triangle">Triangle index in the node's mesh, or -1.</param>
/// <param name="Barycentric">Weights of the triangle's vertices.</param>
/// <param name="TexCoord">Interpolated UV, for painting on the node's textures.</param>
public readonly record struct SceneHit(
    Node Node, float Distance, Vector3 Point, Vector3 Normal, Vector3 FaceNormal, int Triangle, Vector3 Barycentric, Vector2 TexCoord, bool BackFace);

/// <summary>Ray queries against CPU geometry, with no physics world: <c>scene.Raycast(ray, out var hit)</c>.</summary>
public static class SceneQueries
{
    /// <summary>Ray against one mesh in its own space; the hierarchy is built on the first call and cached with the data.</summary>
    /// <param name="maxDistance">In the units of the ray's direction.</param>
    public static bool Raycast(this MeshData data, in Ray localRay, float maxDistance, bool cullBackFaces, out MeshRayHit hit)
    {
        hit = default;
        var bvh = MeshBvh.For(data);
        if (!bvh.Raycast(localRay, maxDistance, cullBackFaces, out var triangle, out var t, out var u, out var v)) return false;

        var i0 = (int)data.Indices[3 * triangle];
        var i1 = (int)data.Indices[3 * triangle + 1];
        var i2 = (int)data.Indices[3 * triangle + 2];
        var v0 = data.Vertices[i0];
        var v1 = data.Vertices[i1];
        var v2 = data.Vertices[i2];
        var weights = new Vector3(1 - u - v, u, v);
        var faceNormal = Vector3.Normalize(Vector3.Cross(v1.Position - v0.Position, v2.Position - v0.Position));
        var interpolated = v0.Normal * weights.X + v1.Normal * weights.Y + v2.Normal * weights.Z;
        var normal = interpolated.LengthSquared() > 1e-12f ? Vector3.Normalize(interpolated) : faceNormal;
        var uv = v0.TexCoord * weights.X + v1.TexCoord * weights.Y + v2.TexCoord * weights.Z;
        hit = new MeshRayHit(t, triangle, weights, localRay.GetPoint(t), normal, faceNormal, uv,
            BackFace: Vector3.Dot(localRay.Direction, faceNormal) > 0);
        return true;
    }

#if !VULTURED_BROWSER
    /// <summary>Closest hit among the visible drawable nodes under <paramref name="scene"/>'s root.</summary>
    /// <param name="maxDistance">Hits further along the ray are ignored.</param>
    public static bool Raycast(this Scene scene, Ray ray, out SceneHit hit, float maxDistance = float.PositiveInfinity,
        RaycastPrecision precision = RaycastPrecision.Triangles, bool cullBackFaces = false) =>
        scene.Root.Raycast(ray, out hit, maxDistance, precision, cullBackFaces);

    /// <summary>Closest hit among <paramref name="root"/> and its descendants. Invisible nodes and their children are skipped, like the renderer does.</summary>
    public static bool Raycast(this Node root, Ray ray, out SceneHit hit, float maxDistance = float.PositiveInfinity,
        RaycastPrecision precision = RaycastPrecision.Triangles, bool cullBackFaces = false) =>
        RaycastWith(root, MeshGeometry, ray, out hit, maxDistance, precision, cullBackFaces);
#endif

    internal static bool RaycastWith(Node root, Func<Node, RayGeometry?> geometryOf, Ray ray, out SceneHit hit, float maxDistance,
        RaycastPrecision precision, bool cullBackFaces)
    {
        var best = float.PositiveInfinity;
        var closest = default(SceneHit);
        var found = false;
        Visit(root, geometryOf, Normalised(ray), maxDistance, precision, cullBackFaces, (in SceneHit h) =>
        {
            if (h.Distance >= best) return;
            best = h.Distance;
            closest = h;
            found = true;
        });
        hit = closest;
        return found;
    }

#if !VULTURED_BROWSER
    /// <summary>Every hit along the ray, nearest first, written to <paramref name="results"/> (cleared first). Returns the count.</summary>
    public static int RaycastAll(this Scene scene, Ray ray, List<SceneHit> results, float maxDistance = float.PositiveInfinity,
        RaycastPrecision precision = RaycastPrecision.Triangles, bool cullBackFaces = false) =>
        scene.Root.RaycastAll(ray, results, maxDistance, precision, cullBackFaces);

    public static int RaycastAll(this Node root, Ray ray, List<SceneHit> results, float maxDistance = float.PositiveInfinity,
        RaycastPrecision precision = RaycastPrecision.Triangles, bool cullBackFaces = false) =>
        RaycastAllWith(root, MeshGeometry, ray, results, maxDistance, precision, cullBackFaces);
#endif

    internal static int RaycastAllWith(Node root, Func<Node, RayGeometry?> geometryOf, Ray ray, List<SceneHit> results, float maxDistance,
        RaycastPrecision precision, bool cullBackFaces)
    {
        results.Clear();
        Visit(root, geometryOf, Normalised(ray), maxDistance, precision, cullBackFaces, (in SceneHit h) => results.Add(h));
        results.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        return results.Count;
    }

    private delegate void HitSink(in SceneHit hit);

    /// <summary>What a ray needs to know about a node's shape, in the node's own space.</summary>
    internal readonly record struct RayGeometry(BoundingSphere Sphere, Aabb Box, MeshData? Source)
    {
#if !VULTURED_BROWSER
        /// <summary>The mesh in the pose of its skin, whose space the sphere and the box are then in.</summary>
        public PosedMesh? Posed { get; init; }

        public RayGeometry(in PosedMesh posed) : this(new BoundingSphere(posed.Box.Center, posed.Box.Extents.Length()), posed.Box, posed.Data) => Posed = posed;
#endif
    }

#if !VULTURED_BROWSER
    private static readonly Func<Node, RayGeometry?> MeshGeometry = static node =>
        node.MeshRenderer is not { Mesh: { } mesh } renderer ? null
            : PosedMesh.Of(node, renderer, mesh) is { } posed ? new RayGeometry(posed) : new RayGeometry(mesh.Bounds, mesh.LocalBox, mesh.Source);
#endif

    private static Ray Normalised(Ray ray)
    {
        var length = ray.Direction.Length();
        if (length < 1e-12f) throw new ArgumentException("The ray has no direction.", nameof(ray));
        return new Ray(ray.Origin, ray.Direction / length);
    }

    private static void Visit(Node node, Func<Node, RayGeometry?> geometryOf, in Ray ray, float maxDistance, RaycastPrecision precision, bool cullBackFaces, HitSink sink)
    {
        if (!node.Visible) return;
        if (geometryOf(node) is { } geometry && TestNode(node, geometry, ray, maxDistance, precision, cullBackFaces, out var hit)) sink(hit);
        foreach (var child in node.Children) Visit(child, geometryOf, ray, maxDistance, precision, cullBackFaces, sink);
    }

    private static bool TestNode(Node node, in RayGeometry geometry, in Ray ray, float maxDistance, RaycastPrecision precision, bool cullBackFaces, out SceneHit hit)
    {
        hit = default;
#if VULTURED_BROWSER
        var world = node.WorldMatrix;
#else
        var world = geometry.Posed?.World ?? node.WorldMatrix;
#endif
        var sphere = geometry.Sphere.Transform(world);
        var useBox = precision == RaycastPrecision.BoundingBox || (precision == RaycastPrecision.Triangles && geometry.Source is null);
        var sphereT = 0f;
        // The sphere encloses the vertices but not the corners of their box, so it can only reject for the sphere and triangle tests.
        if (!useBox && (!ray.Intersects(sphere, out sphereT) || sphereT > maxDistance)) return false;
        if (precision == RaycastPrecision.BoundingSphere)
        {
            var point = ray.GetPoint(sphereT);
            var outward = point - sphere.Center;
            var normal = outward.LengthSquared() > 1e-12f ? Vector3.Normalize(outward) : -ray.Direction;
            hit = new SceneHit(node, sphereT, point, normal, normal, -1, default, default, false);
            return true;
        }

        if (!Matrix4x4.Invert(world, out var inverse)) return false;
        var local = ray.Transform(inverse);
        if (useBox)
        {
            if (!local.Intersects(geometry.Box, out var boxT, out _) || boxT > maxDistance) return false;
            var localPoint = local.GetPoint(boxT);
            var localNormal = BoxFaceNormal(geometry.Box, localPoint);
            var worldNormal = Vector3.Normalize(Vector3.TransformNormal(localNormal, Matrix4x4.Transpose(inverse)));
            hit = new SceneHit(node, boxT, ray.GetPoint(boxT), worldNormal, worldNormal, -1, default, default, false);
            return true;
        }

        // The direction was not renormalised in local space, so the distance is the same there as in the world.
#if VULTURED_BROWSER
        if (geometry.Source is not { } source || !source.Raycast(local, maxDistance, cullBackFaces, out var meshHit)) return false;
#else
        MeshRayHit meshHit;
        if (geometry.Posed is { } posed ? !posed.Raycast(local, maxDistance, cullBackFaces, out meshHit)
            : !geometry.Source!.Raycast(local, maxDistance, cullBackFaces, out meshHit)) return false;
#endif
        var normalMatrix = Matrix4x4.Transpose(inverse);
        hit = new SceneHit(node, meshHit.Distance, ray.GetPoint(meshHit.Distance),
            SafeNormalize(Vector3.TransformNormal(meshHit.Normal, normalMatrix), meshHit.FaceNormal),
            SafeNormalize(Vector3.TransformNormal(meshHit.FaceNormal, normalMatrix), meshHit.FaceNormal),
            meshHit.Triangle, meshHit.Barycentric, meshHit.TexCoord, meshHit.BackFace);
        return true;
    }

    private static Vector3 SafeNormalize(Vector3 v, Vector3 fallback) =>
        v.LengthSquared() > 1e-20f ? Vector3.Normalize(v) : fallback;

    /// <summary>Outward normal of the face of the box that <paramref name="point"/> lies on (or nearest to).</summary>
    private static Vector3 BoxFaceNormal(in Aabb box, Vector3 point)
    {
        var offset = point - box.Center;
        var extents = Vector3.Max(box.Extents, new Vector3(1e-9f));
        var scaled = new Vector3(MathF.Abs(offset.X) / extents.X, MathF.Abs(offset.Y) / extents.Y, MathF.Abs(offset.Z) / extents.Z);
        if (scaled.X >= scaled.Y && scaled.X >= scaled.Z) return new Vector3((offset.X >= 0 ? 1f : -1f), 0, 0);
        return scaled.Y >= scaled.Z ? new Vector3(0, (offset.Y >= 0 ? 1f : -1f), 0) : new Vector3(0, 0, (offset.Z >= 0 ? 1f : -1f));
    }
}
