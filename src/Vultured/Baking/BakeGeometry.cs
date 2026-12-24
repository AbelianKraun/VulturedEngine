using System.Numerics;

namespace Vultured;

public sealed record NavigationBakeSettings(float CellSize = 0.3f, float AgentRadius = 0.3f,
    float AgentHeight = 1.8f, float MaxStep = 0.35f, float MaxSlope = 45f)
{
    /// <summary>
    /// Walks on the scene's landscape too, except over its holes. Off by default: a large terrain needs a coarse
    /// <see cref="CellSize"/> to stay under the limit of two million columns.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Terrain { get; init; }
}
public sealed record OcclusionBakeSettings(float CellSize = 2f);
public sealed record LightmapBakeSettings(int AtlasSize = 256, int TexelsPerMeter = 8, int Samples = 16);
public sealed record SceneBakeSettings
{
    public NavigationBakeSettings Navigation { get; init; } = new();
    public OcclusionBakeSettings Occlusion { get; init; } = new();
    public LightmapBakeSettings Lightmaps { get; init; } = new();
    public bool OcclusionEnabled { get; init; } = true;
    public bool LightmapsEnabled { get; init; } = true;
    public bool ShowNavigation { get; init; }
    public string? NavigationAsset { get; init; }
    public string? OcclusionAsset { get; init; }
    public string? LightmapAsset { get; init; }
    /// <summary>The pictures of the scene's Reflection probes.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ReflectionAsset { get; init; }
}

internal static class BakeIds
{
    /// <summary>The id bakes store a node under. A prefab's nodes get new ids each time it loads, so theirs comes from the instance and the path in it.</summary>
    internal static Guid Of(Node node)
    {
        Node? transient = null;
        for (var ancestor = node; ancestor is not null; ancestor = ancestor.Parent)
            if (ancestor.Transient) transient = ancestor;
        if (transient?.Parent is not { } owner) return node.Id;
        List<int> path = [];
        for (var child = node; child != transient; child = child.Parent!)
        {
            var siblings = child.Parent!.Children;
            var index = 0;
            while (siblings[index] != child) index++;
            path.Add(index);
        }
        var input = System.Text.Encoding.UTF8.GetBytes($"{owner.Id:N}/{string.Join('/', path)}");
        return new Guid(System.Security.Cryptography.SHA256.HashData(input).AsSpan(0, 16));
    }
}

public readonly record struct BakeTriangle(Vector3 A, Vector3 B, Vector3 C)
{
    public Vector3 Normal
    {
        get
        {
            var cross = Vector3.Cross(B - A, C - A);
            return cross.LengthSquared() > 1e-16f ? Vector3.Normalize(cross) : Vector3.Zero;
        }
    }

    internal Aabb Bounds => new(Vector3.Min(A, Vector3.Min(B, C)), Vector3.Max(A, Vector3.Max(B, C)));
}

public sealed record BakeMesh(Guid Id, Matrix4x4 Transform, Vertex[] Vertices, uint[] Indices,
    Vector2[]? LightmapUvs, Vector3 Albedo, Vector3 Emission, bool Occluder, ulong GeometryHash)
{
    /// <summary>Light channels of the mesh: which lights the bake lets shine on it and cast shadows from it.</summary>
    public uint LightChannels { get; init; } = Vultured.LightChannels.All;

    public IEnumerable<BakeTriangle> Triangles()
    {
        for (var i = 0; i + 2 < Indices.Length; i += 3)
            yield return new(Vector3.Transform(Vertices[Indices[i]].Position, Transform),
                Vector3.Transform(Vertices[Indices[i + 1]].Position, Transform),
                Vector3.Transform(Vertices[Indices[i + 2]].Position, Transform));
    }

    internal static ulong Hash(MeshData data)
    {
        // Stable across processes and cooked/uncooked loads.
        const ulong prime = 1099511628211;
        ulong hash = 14695981039346656037;
        foreach (var vertex in data.Vertices)
        {
            hash = (hash ^ BitConverter.SingleToUInt32Bits(vertex.Position.X)) * prime;
            hash = (hash ^ BitConverter.SingleToUInt32Bits(vertex.Position.Y)) * prime;
            hash = (hash ^ BitConverter.SingleToUInt32Bits(vertex.Position.Z)) * prime;
        }
        foreach (var index in data.Indices) hash = (hash ^ index) * prime;
        return hash;
    }
}

public sealed record BakeGeometry(BakeTriangle[] Navigation, BakeMesh[] Meshes, Lighting Lighting, DirectionalLight Sun,
    PointLight[] PointLights, SpotLight[] SpotLights, RectLight[] RectLights)
{
    /// <summary>The triangles of a heightfield, split like the drawn ones, without its holes.</summary>
    internal static IEnumerable<BakeTriangle> Ground(Heightfield field) => Ground(field, new(0, 0, field.Samples - 1, field.Samples - 1));

    private static IEnumerable<BakeTriangle> Ground(Heightfield field, TexelRect cells)
    {
        for (var z = cells.Y; z < cells.Y + cells.Height; z++)
        for (var x = cells.X; x < cells.X + cells.Width; x++)
        {
            if (field.Holes[x, z]) continue;
            var (a, b, c, d) = (At(x, z), At(x, z + 1), At(x + 1, z), At(x + 1, z + 1));
            yield return new(a, b, c);
            yield return new(c, b, d);
        }

        Vector3 At(int x, int z) => new(field.Origin.X + x * field.CellSize, field.Heights[z * field.Samples + x], field.Origin.Y + z * field.CellSize);
    }

#if VULTURED_BROWSER
    // The player bakes only navigation, around ground that a script sculpts.
    private static bool Skinned(Mesh mesh) => mesh.SkinBounds is not null;
    private static (Vector3 Scale, Quaternion Rotation, Vector3 Position) Pose(Node node) =>
        Matrix4x4.Decompose(node.WorldMatrix, out var scale, out var rotation, out var position) ? (scale, rotation, position)
            : (Vector3.One, Quaternion.Identity, node.WorldMatrix.Translation);
#else
    private static bool Skinned(Mesh mesh) => mesh.Skin is not null;
    private static (Vector3 Scale, Quaternion Rotation, Vector3 Position) Pose(Node node) => Physics.PhysicsAuthoring.Pose(node);
#endif

    internal static bool IsStatic(Node node)
    {
        if (node.Components is { BakeStatic: true } or { Body: { Motion: BodyMotion.Static, IsTrigger: false } }) return true;
        for (Node? ancestor = node; ancestor is not null; ancestor = ancestor.Parent)
            if (ancestor.Transient && ancestor.Parent?.Components?.BakeStatic == true) return true;
        return false;
    }

    /// <summary>Take a CPU snapshot on the scene thread before starting a background job.</summary>
    /// <param name="terrain">The ground of the scene's landscape, used when <see cref="NavigationBakeSettings.Terrain"/> is on.</param>
    public static BakeGeometry Capture(Scene scene, Heightfield? terrain = null)
    {
        List<BakeTriangle> navigation = [];
        List<BakeMesh> meshes = [];
        if (terrain is not null && scene.Baking.Navigation.Terrain) navigation.AddRange(Ground(terrain));
        Visit(scene, navigation, meshes, _ => true);
        var lights = new LightGather();
        lights.Add(scene, sun: true);
        return new([.. navigation], [.. meshes], scene.Lighting, lights.Sun ?? DirectionalLight.None,
            [.. lights.Points], [.. lights.Spots], [.. lights.Rects]);
    }

    /// <summary>The triangles agents walk on whose bounds can touch a rectangle of the world, given as its minimum and maximum X and Z.</summary>
    internal static List<BakeTriangle> Navigable(Scene scene, Heightfield terrain, Vector2 min, Vector2 max)
    {
        // One cell more, so that both triangles beside the rectangle's edge are in.
        var cells = terrain.SamplesIn(min - new Vector2(terrain.CellSize), max);
        List<BakeTriangle> navigation = [.. Ground(terrain, cells.Clamp(terrain.Samples - 1, terrain.Samples - 1))];
        Visit(scene, navigation, null, box => box.Max.X >= min.X && box.Min.X <= max.X && box.Max.Z >= min.Y && box.Min.Z <= max.Y);
        return navigation;
    }

    private static void Visit(Scene scene, List<BakeTriangle> navigation, List<BakeMesh>? meshes, Func<Aabb, bool> within)
    {
        Visit(scene.Root, false);

        void Visit(Node node, bool inheritedStatic)
        {
            if (!node.Visible) return;
            var components = node.Components;
            var bakeStatic = inheritedStatic || components?.BakeStatic == true;
            var world = node.WorldMatrix;
            var body = components?.Body;
            var staticCollider = body is { Motion: BodyMotion.Static, IsTrigger: false };
            if (node.MeshRenderer is { Mesh: { Source: { } source, IsDynamic: false } drawn, DrivenBy: null } renderer && !Skinned(drawn)
                && (bakeStatic || staticCollider) && (meshes is not null || within(BoundsOf(source, world))))
            {
                var material = renderer.Material;
                var values = renderer.Values ?? default;
                var mesh = new BakeMesh(BakeIds.Of(node), world, [.. source.Vertices], [.. source.Indices],
                    source.LightmapUvs?.ToArray(), material is null ? Vector3.One :
                    new Vector3(values.BaseColor.X, values.BaseColor.Y, values.BaseColor.Z) * (1 - values.Metallic),
                    values.EmissiveColor, components?.BakeOccluder == true, meshes is null ? 0 : BakeMesh.Hash(source))
                {
                    LightChannels = LightChannels.Of(node),
                };
                if (bakeStatic || !staticCollider) navigation.AddRange(mesh.Triangles());
#if !VULTURED_BROWSER
                if (material is { AlphaMode: AlphaMode.Opaque, ShadingModel: ShadingModel.Lit }
                    && material.Root is not CustomMaterial && !material.Layers.Refracts)
                    meshes?.Add(mesh);
#endif
            }
            if (body is { Motion: BodyMotion.Static })
                foreach (var part in Physics.CompoundShapes.Of(node))
                    if (part.Settings is { Enabled: true, IsTrigger: false }) AddCollider(part.Node, part.Settings);

            foreach (var child in node.Children) Visit(child, (inheritedStatic || child.Transient) && bakeStatic);
        }

        static Aabb BoundsOf(MeshData data, Matrix4x4 transform)
        {
            var box = Aabb.Empty;
            foreach (var vertex in data.Vertices)
            {
                var point = Vector3.Transform(vertex.Position, transform);
                box = new(Vector3.Min(box.Min, point), Vector3.Max(box.Max, point));
            }
            return box;
        }

        void AddCollider(Node node, ColliderSettings shape)
        {
            var (scale, rotation, position) = Pose(node);
            var extent = Vector3.Abs(scale);
            var radius = shape.Radius * Physics.ColliderFit.RadiusScale(shape.Shape, extent);
            var (data, size) = shape.Shape switch
            {
                BodyShape.Box => (MeshData.Cube(), shape.BoxSize * extent),
                BodyShape.Sphere => (MeshData.Sphere(radius: radius), Vector3.One),
                BodyShape.Capsule => (MeshData.Capsule(radius: radius, height: MathF.Max(2 * radius, shape.Height * extent.Y)), Vector3.One),
                _ => (node.MeshRenderer?.Mesh?.Source, scale),
            };
            if (data is null) return;
            var transform = Matrix4x4.CreateScale(size) * Matrix4x4.CreateFromQuaternion(shape.OffsetRotation)
                * Matrix4x4.CreateTranslation(shape.Offset * scale) * Matrix4x4.CreateFromQuaternion(rotation)
                * Matrix4x4.CreateTranslation(position);
            if (meshes is null && !within(BoundsOf(data, transform))) return;
            navigation.AddRange(new BakeMesh(node.Id, transform, [.. data.Vertices], [.. data.Indices],
                null, Vector3.One, Vector3.Zero, false, 0).Triangles());
        }
    }
}
