using System.Numerics;

namespace Vultured.Physics;

/// <summary>The static bodies of a tilemap, one per chunk with solid tiles, kept up with the tiles while the scene runs.</summary>
internal sealed class TilemapBodies(Node node)
{
    /// <summary>What every collider is made from besides the tiles.</summary>
    private readonly record struct Build(Vector3 Scale, Vector2 CellSize, float Depth, float Friction, float Restitution, int Layer);

    private readonly TilemapShapes _shapes = new();
    private readonly Dictionary<TileCell, PhysicsBody> _bodies = [];
    private Matrix4x4? _world;
    /// <summary>The transform that cannot carry colliders, until it changes.</summary>
    private Matrix4x4? _refused;
    private bool _warned;
    private Build _build;

    public Node Node => node;
    public IEnumerable<PhysicsBody> Bodies => _bodies.Values;

    /// <param name="physics">Asked only when there is something solid, so a scene without collisions creates no world.</param>
    public void Sync(Scene scene, Func<PhysicsWorld> physics)
    {
        if (node.Runtime.Tilemap is not { } map)
        {
            Destroy();
            return;
        }
        _shapes.Update(map.Bind(scene));
        var settings = map.Settings;
        if (_world is { } last && _shapes.Changed.Count == 0 && last == node.WorldMatrix && _build == From(settings, _build.Scale)) return;
        if (!_shapes.Solid && _bodies.Count == 0 || _refused == node.WorldMatrix) return;
        // A map may scale through zero or turn under a stretched parent while it plays: it is solid again once the pose is.
        if (PhysicsAuthoring.TryPose(node, out var pose) is { } problem)
        {
            Destroy();
            _refused = node.WorldMatrix;
            if (!_warned) Log.Write(LogLevel.Warning, $"{problem} The tilemap has no colliders until then.", new(LogTopic.Game, node));
            _warned = true;
            return;
        }
        _refused = null;
        var (scale, rotation, position) = pose;
        var build = From(settings, scale);
        if (build != _build || _world is null)
        {
            Clear();
            _build = build;
            foreach (var chunk in _shapes.Chunks) Create(chunk);
        }
        else
        {
            foreach (var chunk in _shapes.Changed)
            {
                if (_bodies.Remove(chunk, out var old)) old.Destroy();
                Create(chunk);
            }
            if (_world != node.WorldMatrix)
                foreach (var body in _bodies.Values) body.SetPose(position, rotation);
        }
        _world = node.WorldMatrix;

        void Create(TileCell chunk)
        {
            var pieces = _shapes.Pieces(chunk);
            if (pieces.Count == 0) return;
            var world = physics();
            var materials = pieces.Select(piece => piece.Surface).Distinct().ToDictionary(surface => surface ?? "", surface =>
            {
                var made = world.CreateMaterial(build.Friction, build.Friction, build.Restitution);
                if (surface is not null) made.Surface = surface;
                return made;
            });
            PhysicsBody? body = null;
            var size = build.CellSize * new Vector2(scale.X, scale.Y);
            var depth = build.Depth * MathF.Abs(scale.Z);
            foreach (var piece in pieces)
            {
                var outline = piece.Outline(size);
                var (min, max) = (Vector2.Min(piece.Min * size, piece.Max * size), Vector2.Max(piece.Min * size, piece.Max * size));
                ColliderShape shape = piece.Polygon is null ? new ColliderShape.Box(new(max - min, depth)) : new ColliderShape.Convex(Prism(outline, depth));
                var offset = piece.Polygon is null ? new Vector3((min + max) / 2, 0) : Vector3.Zero;
                var material = materials[piece.Surface ?? ""];
                PhysicsCollider collider;
                if (body is null)
                {
                    body = world.CreateStatic(shape, position, rotation, material);
                    (body.OwnedMaterial, body.Tag, body.Layer) = (material, node, build.Layer);
                    body.ExtraMaterials = [.. materials.Values.Where(other => other != material)];
                    collider = body.Colliders[0];
                    collider.Offset = offset;
                }
                else collider = body.AddCollider(shape, offset, material: material);
                if (piece.OneWay) collider.OneWay = outline;
            }
            _bodies.Add(chunk, body!);
        }
    }

    public void Destroy()
    {
        Clear();
        _world = null;
    }

    private void Clear()
    {
        foreach (var body in _bodies.Values)
            if (!body.IsDestroyed) body.Destroy();
        _bodies.Clear();
    }

    private static Build From(TilemapSettings settings, Vector3 scale) =>
        new(scale, settings.CellSize, settings.CollisionDepth, settings.Friction, settings.Restitution, settings.CollisionLayer);

    private static MeshData Prism(Vector2[] outline, float depth)
    {
        var mesh = new MeshData();
        foreach (var corner in outline)
        {
            mesh.Vertices.Add(new Vertex(new(corner, depth / 2), Vector3.UnitZ, default, default));
            mesh.Vertices.Add(new Vertex(new(corner, -depth / 2), -Vector3.UnitZ, default, default));
        }
        for (uint index = 2; index < outline.Length; index++) mesh.Indices.AddRange([0, (index - 1) * 2, index * 2]);
        return mesh;
    }
}
