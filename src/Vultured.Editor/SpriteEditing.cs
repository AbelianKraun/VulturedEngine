using System.Numerics;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

/// <summary>A sprite, or a layer of a tilemap, where the scene draws it.</summary>
/// <param name="LayerName">The sorting layer it draws with, which is Default for a name the project does not have.</param>
/// <param name="Min">Lower left corner of a sprite in its node's plane.</param>
/// <param name="Tiles">The tilemap layer, or null for a sprite or a sprite rig.</param>
internal readonly record struct DrawnSprite(Node Node, int Layer, string LayerName, short Order, Vector2 Min, Vector2 Size, TilemapLayer? Tiles);

/// <summary>What the editor and its tools know about the Sprite component: valid settings, the fields in use, the draw order and which sprite is under a ray.</summary>
internal static class SpriteEditing
{
    public static void Check(SpriteSettings settings, ProjectAssets assets)
    {
        settings.Validate();
        Image(settings.Texture);
        Image(settings.NormalMap);
        Image(settings.EmissionMap);

        // The file alone: a scene may hold thousands of sprites of one atlas, and Play checks each of them.
        void Image(string? key)
        {
            if (key is not { Length: > 0 }) return;
            if (!ProjectAssets.IsImage(key)) throw new ArgumentException("Choose a PNG, JPEG, TGA, BMP or KTX2 image or an atlas in Assets.");
            if (!File.Exists(assets.TextureFile(key))) throw new FileNotFoundException($"The sprite image '{key}' was not found.");
        }
    }

    /// <summary>Whether the current settings use the field.</summary>
    public static bool Shows(string name, JsonObject settings) => name switch
    {
        "normalMap" or "normalStrength" => settings["lit"]?.GetValue<bool>() == true,
        "size" or "borders" => settings["mode"]?.GetValue<string>() is not (null or nameof(SpriteDrawMode.Simple)),
        _ => true,
    };

    /// <summary>The rectangle a sprite was last drawn with, for a scene that has its textures. Null when it draws nothing.</summary>
    public static (Vector2 Min, Vector2 Size)? Rectangle(Scene scene, Node node) =>
        node.Runtime.Sprite is { } sprite && sprite.Refresh(scene.ResolveSceneTexture) ? (sprite.Min, sprite.Size) : null;

    /// <summary>
    /// The visible sprites and tilemap layers from back to front.
    /// </summary>
    /// <param name="rectangle">The rectangle of a node's sprite, or null to leave it out.</param>
    /// <param name="skip">Leaves out what draws in a sorting layer.</param>
    public static List<DrawnSprite> Drawn(Scene scene, Camera camera, Func<Node, (Vector2 Min, Vector2 Size)?> rectangle, Func<string, bool>? skip = null)
    {
        var found = new List<(DrawnSprite Item, ulong Key)>();
        Visit(scene.Root);
        // The sort is stable: equal keys keep the tree order they draw in, tiles before sprites.
        return found.OrderBy(entry => entry.Key).ThenBy(entry => entry.Item.Tiles is null).Select(entry => entry.Item).ToList();

        void Visit(Node node)
        {
            if (!node.Visible) return;
            if (node.Components?.Sprite is { Enabled: true } sprite && Layer(sprite.SortingLayer) is var (layer, name) && skip?.Invoke(name) != true && rectangle(node) is var (min, size))
                found.Add((new(node, layer, name, sprite.OrderInLayer, min, size, null),
                    SpriteBatcher.SortKey(layer, sprite.OrderInLayer, node.WorldMatrix.Translation, camera.Position, camera.Forward, scene.Rendering.SpriteSort)));
            if (node.Components?.SpriteRig is { Enabled: true } rig && Layer(rig.SortingLayer) is var (place, called) && skip?.Invoke(called) != true)
                found.Add((new(node, place, called, rig.OrderInLayer, default, default, null),
                    SpriteBatcher.SortKey(place, rig.OrderInLayer, node.WorldMatrix.Translation, camera.Position, camera.Forward, scene.Rendering.SpriteSort)));
            if (node.Components?.Tilemap is { Enabled: true } map)
                foreach (var tiles in map.Layers)
                    if (tiles is { Visible: true, Tint.W: > 0 } && Layer(tiles.SortingLayer) is var (index, title) && skip?.Invoke(title) != true)
                        found.Add((new(node, index, title, tiles.OrderInLayer, default, default, tiles), SpriteBatcher.SortKey(index, tiles.OrderInLayer)));
            foreach (var child in node.Children) Visit(child);
        }

        (int Index, string Name) Layer(string name) => (scene.SortingLayers.IndexOf(name), scene.SortingLayers.Contains(name) ? name : SortingLayers.Default);
    }

    /// <summary>
    /// The nodes under <paramref name="ray"/>, what is drawn on top first: the sprites and tilemaps, unless a mesh stands in
    /// front of them, and then the nearest mesh.
    /// </summary>
    public static List<Node> PickAll(Scene scene, Camera camera, Ray ray, float limit, Func<Node, (Vector2 Min, Vector2 Size)?>? rectangle = null, Func<string, bool>? skip = null)
    {
        var mesh = scene.Raycast(ray, out var hit, limit) ? hit.Node : null;
        if (mesh is not null) limit = hit.Distance;
        var nodes = new List<Node>();
        var drawn = Drawn(scene, camera, rectangle ?? (node => Rectangle(scene, node)), skip);
        for (var index = drawn.Count - 1; index >= 0; index--)
            if (!nodes.Contains(drawn[index].Node) && Hit(drawn[index], ray, limit)) nodes.Add(drawn[index].Node);
        if (mesh is not null) nodes.Add(mesh);
        return nodes;
    }

    /// <summary>The node a click selects: the first of <see cref="PickAll"/>.</summary>
    public static Node? Pick(Scene scene, Camera camera, Ray ray, float limit) => PickAll(scene, camera, ray, limit).FirstOrDefault();

    /// <summary>The one a repeated click selects: the next below <paramref name="current"/>, and the top one after the last.</summary>
    public static Guid? Below(IReadOnlyList<Guid> stack, Guid? current)
    {
        if (stack.Count == 0) return null;
        for (var index = 0; index < stack.Count; index++)
            if (stack[index] == current) return stack[(index + 1) % stack.Count];
        return stack[0];
    }

    /// <summary>Whether a rectangle of the plane lies all inside a drawn sprite: a backdrop, which a rectangle drawn over it does not mean.</summary>
    public static bool Surrounds(Node node, (Vector2 Min, Vector2 Size) box, Vector2 min, Vector2 max)
    {
        var item = new DrawnSprite(node, 0, "", 0, box.Min, box.Size, null);
        return Inside(min) && Inside(max) && Inside(new(min.X, max.Y)) && Inside(new(max.X, min.Y));

        bool Inside(Vector2 point) => Hit(item, new Ray(new(point, node.WorldMatrix.M43 + 1), -Vector3.UnitZ), float.MaxValue);
    }

    private static bool Hit(in DrawnSprite item, Ray ray, float limit)
    {
        // A hair of tolerance: a sprite on the surface of a mesh is drawn over it.
        limit *= 1.0001f;
        if (item.Tiles is { } tiles)
            return TilemapEditing.CellAt(item.Node, item.Node.Components!.Tilemap!.CellSize, ray, limit) is { } cell && tiles.Tiles[cell] != 0;
        // A rig is where its triangles are, as they were last drawn.
        if (item.Node.Components?.Sprite is null && item.Node.Runtime.SpriteRig is { } rig) return rig.Pick(ray, limit) >= 0;
        if (!Matrix4x4.Invert(item.Node.WorldMatrix, out var inverse)) return false;
        var origin = Vector3.Transform(ray.Origin, inverse);
        var direction = Vector3.TransformNormal(ray.Direction, inverse);
        var distance = -origin.Z / direction.Z;
        if (!(distance >= 0 && distance <= limit)) return false;
        var point = origin + direction * distance;
        return point.X >= item.Min.X && point.X <= item.Min.X + item.Size.X && point.Y >= item.Min.Y && point.Y <= item.Min.Y + item.Size.Y;
    }
}

/// <summary>Where <see cref="SpriteOrder.Move"/> takes sprites within their sorting layer.</summary>
internal enum SpriteOrderMove
{
    /// <summary>In front of the next one above.</summary>
    Forward,
    /// <summary>Behind the next one below.</summary>
    Backward,
    /// <summary>In front of everything in the layer.</summary>
    Front,
    /// <summary>Behind everything in the layer.</summary>
    Back,
}

/// <summary>Changes the order of sprites within their sorting layers.</summary>
internal static class SpriteOrder
{
    /// <summary>The nodes with a Sprite or a Sprite rig among <paramref name="nodes"/>; a node without one stands for those below it.</summary>
    public static Node[] Targets(IEnumerable<Node> nodes) =>
        nodes.SelectMany(node => Sorts(node) ? [node] : SceneEditing.Traverse(node).Where(Sorts)).Distinct().ToArray();

    private static bool Sorts(Node node) => node.Components is { Sprite: not null } or { SpriteRig: not null };

    /// <summary>The sorting layer and the order that a node with a Sprite or a Sprite rig draws with.</summary>
    public static (string Layer, short Order) Of(Node node) => node.Components switch
    {
        { Sprite: { } sprite } => (sprite.SortingLayer, sprite.OrderInLayer),
        { SpriteRig: { } rig } => (rig.SortingLayer, rig.OrderInLayer),
        _ => throw new ArgumentException($"'{node.Name}' has no Sprite."),
    };

    /// <summary>
    /// Moves the sprites past others of their sorting layer. Those of one layer move together and keep their order among
    /// themselves. Returns the nodes that changed.
    /// </summary>
    /// <exception cref="ArgumentException">An order would leave its range.</exception>
    public static Node[] Move(Scene scene, IReadOnlyCollection<Node> nodes, SpriteOrderMove move)
    {
        var camera = new Camera { Position = new(0, 0, 1000) };
        camera.LookAt(Vector3.Zero);
        var drawn = SpriteEditing.Drawn(scene, camera, _ => (Vector2.Zero, Vector2.Zero));
        var moving = nodes.ToHashSet();
        var changes = new List<(Node Node, short Order)>();
        foreach (var layer in drawn.GroupBy(item => item.Layer))
        {
            var items = layer.ToArray();
            var own = Enumerable.Range(0, items.Length).Where(index => IsMoving(items[index])).ToArray();
            if (own.Length == 0) continue;
            var others = items.Where(item => !IsMoving(item)).ToArray();
            var (first, last) = (items[own[0]], items[own[^1]]);
            int? shift = move switch
            {
                SpriteOrderMove.Forward => items.Skip(own[^1] + 1).Select(item => (int?)(item.Order + 1 - last.Order)).FirstOrDefault(),
                SpriteOrderMove.Backward => items.Take(own[0]).Select(item => (int?)(item.Order - 1 - first.Order)).LastOrDefault(),
                SpriteOrderMove.Front when items.Skip(own[0]).Any(item => !IsMoving(item)) => others[^1].Order + 1 - first.Order,
                SpriteOrderMove.Back when items.Take(own[^1]).Any(item => !IsMoving(item)) => others[0].Order - 1 - last.Order,
                _ => null,
            };
            if (shift is not { } by) continue;
            foreach (var index in own)
            {
                var order = items[index].Order + by;
                if (order is < short.MinValue or > short.MaxValue)
                    throw new ArgumentException($"The order in the layer goes from {short.MinValue} to {short.MaxValue}. Spread the sprites over more sorting layers.");
                changes.Add((items[index].Node, (short)order));
            }
        }
        foreach (var (node, order) in changes) Set(node, null, order);
        return [.. changes.Select(change => change.Node)];

        bool IsMoving(DrawnSprite item) => item.Tiles is null && moving.Contains(item.Node);
    }

    public static void Set(Node node, string? layer, short? order)
    {
        var components = node.Components!;
        node.Components = components with
        {
            Sprite = components.Sprite is { } sprite ? sprite with { SortingLayer = layer ?? sprite.SortingLayer, OrderInLayer = order ?? sprite.OrderInLayer } : null,
            SpriteRig = components.SpriteRig is { } rig ? rig with { SortingLayer = layer ?? rig.SortingLayer, OrderInLayer = order ?? rig.OrderInLayer } : null,
        };
    }
}
