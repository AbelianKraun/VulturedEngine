using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

/// <summary>What the editor and its tools know about the Sprite component: valid settings, the fields in use, and which sprite is under a ray.</summary>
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

    /// <summary>
    /// The node a click selects: the sprite or tilemap drawn on top under <paramref name="ray"/>, unless a mesh stands in
    /// front of it, or else the nearest mesh.
    /// </summary>
    public static Node? Pick(Scene scene, Camera camera, Ray ray, float limit)
    {
        var mesh = scene.Raycast(ray, out var hit, limit) ? hit.Node : null;
        if (mesh is not null) limit = hit.Distance;
        var items = new List<SpriteItem>();
        scene.CollectSprites(items);
        var (top, key) = ((Node?)null, 0ul);
        foreach (ref readonly var item in CollectionsMarshal.AsSpan(items))
        {
            if (!Hit(item, ray, limit)) continue;
            // Equal keys draw in tree order, so the later one is on top.
            var order = SpriteBatcher.SortKey(item, camera.Position, camera.Forward, scene.Rendering.SpriteSort);
            if (top is null || order >= key) (top, key) = (item.Sprite.Node, order);
        }
        var maps = new List<TilemapItem>();
        scene.CollectTilemaps(maps);
        foreach (ref readonly var item in CollectionsMarshal.AsSpan(maps))
        {
            var node = item.Map.Node;
            var order = SpriteBatcher.SortKey(item.Layer, item.Settings.OrderInLayer);
            if (top is not null && order < key) continue;
            if (TilemapEditing.CellAt(node, item.Map.Settings.CellSize, ray, limit * 1.0001f) is not { } cell || item.Settings.Tiles[cell] == 0) continue;
            (top, key) = (node, order);
        }
        return top ?? mesh;
    }

    private static bool Hit(in SpriteItem item, Ray ray, float limit)
    {
        if (!Matrix4x4.Invert(item.World, out var inverse)) return false;
        var origin = Vector3.Transform(ray.Origin, inverse);
        var direction = Vector3.TransformNormal(ray.Direction, inverse);
        var distance = -origin.Z / direction.Z;
        // A hair of tolerance: a sprite on the surface of a mesh is drawn over it.
        if (!(distance >= 0 && distance <= limit * 1.0001f)) return false;
        var box = item.Sprite.LocalBox;
        var point = origin + direction * distance;
        return point.X >= box.Min.X && point.X <= box.Max.X && point.Y >= box.Min.Y && point.Y <= box.Max.Y;
    }
}
