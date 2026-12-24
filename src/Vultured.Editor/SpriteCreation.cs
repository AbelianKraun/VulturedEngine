using System.Numerics;
using System.Text.RegularExpressions;

namespace Vultured.Editor;

/// <summary>Makes sprites and animated sprites from images dragged into the scene, or named to <c>sprite_create</c>.</summary>
internal static partial class SpriteCreation
{
    /// <summary>The frames of an animation: regions of one texture.</summary>
    internal readonly record struct Frames(string Texture, string[] Regions);

    /// <summary>
    /// The images as regions of one atlas, which is made beside them, in the order of the numbers in their names. An atlas
    /// there that already packs them is used again.
    /// </summary>
    public static Frames FramesOf(ProjectAssets assets, IEnumerable<string> images)
    {
        var keys = images.Distinct(StringComparer.Ordinal).OrderBy(key => key, NaturalOrder).ToArray();
        if (keys.Length < 2) throw new ArgumentException("An animation needs at least two images.");
        foreach (var key in keys)
            if (!ProjectAssets.IsRasterImage(key) || !File.Exists(assets.TextureFile(key))) throw new ArgumentException($"'{key}' is not a PNG, JPEG, TGA or BMP image in Assets.");
        var folder = CommonFolder(keys);
        var names = keys.Select(key => Path.ChangeExtension(folder.Length == 0 ? key : key[(folder.Length + 1)..], null)).ToArray();
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Length) throw new ArgumentException("Two of the images have the same name with another extension.");
        var name = ClipName(keys[0]);
        for (var number = 1; ; number++)
        {
            var atlas = ProjectAssets.InFolder(folder, (number == 1 ? name : FormattableString.Invariant($"{name}-{number}")) + SpriteAtlas.Extension);
            if (File.Exists(assets.TextureFile(atlas)))
            {
                var known = assets.ReadSprites(atlas);
                if (names.All(frame => known?.Find(frame) is not null)) return new(atlas, names);
                continue;
            }
            assets.WriteAtlas(atlas, new() { Images = names }, overwrite: false);
            // The frames keep the look they were imported with.
            var first = assets.ImportSettings(keys[0]);
            assets.SetImportSettings(atlas, assets.ImportSettings(atlas) with { Filter = first.Filter, Mipmaps = first.Mipmaps, Srgb = first.Srgb, Lossless = first.Lossless || first.Filter == TextureFilter.Point });
            return new(atlas, names);
        }
    }

    /// <summary>
    /// A new node showing an image or one region of it. Without <paramref name="region"/>, an image cut into regions shows its
    /// first one, and plays its first clip when it has any.
    /// </summary>
    public static Node Sprite(Scene scene, ProjectAssets assets, Node? parent, string texture, string? region, Vector2 position, float pixelsPerUnit, string? name = null)
    {
        if (!ProjectAssets.IsImage(texture)) throw new ArgumentException($"'{texture}' is not an image or an atlas.");
        var sheet = assets.ReadSprites(texture);
        if (region is not null && sheet?.Find(region) is null) throw new ArgumentException($"'{texture}' has no region '{region}'.");
        var node = Place(scene, parent, name ?? (region is { Length: > 0 } ? region.Split('/')[^1] : Path.GetFileNameWithoutExtension(texture)), position);
        node.Components = new()
        {
            Sprite = new() { Texture = texture, Region = region ?? sheet?.Clips.FirstOrDefault()?.Frames.FirstOrDefault()?.Region ?? sheet?.Regions.FirstOrDefault()?.Name, PixelsPerUnit = pixelsPerUnit },
            SpriteAnimator = region is null && sheet is { Clips.Count: > 0 } ? new() : null,
        };
        return node;
    }

    /// <summary>A new node that plays the frames as a clip of its Sprite animator.</summary>
    public static Node Animated(Scene scene, ProjectAssets assets, Node? parent, Frames frames, Vector2 position, float pixelsPerUnit, float framesPerSecond = 10,
        SpriteLoop loop = SpriteLoop.Loop, string? name = null)
    {
        var sheet = assets.ReadSprites(frames.Texture) ?? throw new ArgumentException($"'{frames.Texture}' has no regions.");
        if (frames.Regions.Length == 0) throw new ArgumentException("An animation needs frames.");
        if (Array.Find(frames.Regions, region => sheet.Find(region) is null) is { } missing) throw new ArgumentException($"'{frames.Texture}' has no region '{missing}'.");
        var clip = SpriteClip.Create(name ?? ClipName(frames.Regions[0], Path.GetFileNameWithoutExtension(frames.Texture)), frames.Regions, framesPerSecond, loop);
        var node = Place(scene, parent, clip.Name, position);
        node.Components = new()
        {
            Sprite = new() { Texture = frames.Texture, Region = frames.Regions[0], PixelsPerUnit = pixelsPerUnit },
            SpriteAnimator = new() { Clips = [clip] },
        };
        return node;
    }

    private static Node Place(Scene scene, Node? parent, string name, Vector2 position)
    {
        var node = (parent ?? scene.Root).Add(new Node(name));
        var world = new Vector3(position, node.Parent!.WorldMatrix.M43);
        node.Transform.Position = Matrix4x4.Invert(node.Parent.WorldMatrix, out var inverse) ? Vector3.Transform(world, inverse) : world;
        return node;
    }

    /// <summary>The name of a file or region without its folder and number: <c>hero/run_03.png</c> is <c>run</c>.</summary>
    internal static string ClipName(string frame, string fallback = "Clip") =>
        Path.GetFileNameWithoutExtension(frame.Split('/')[^1]).TrimEnd([.. "0123456789"]).TrimEnd('_', '-', ' ', '.') is { Length: > 0 } name ? name : fallback;

    private static string CommonFolder(string[] keys)
    {
        var parts = keys[0].Split('/')[..^1];
        foreach (var key in keys)
        {
            var other = key.Split('/')[..^1];
            var same = 0;
            while (same < Math.Min(parts.Length, other.Length) && parts[same] == other[same]) same++;
            parts = parts[..same];
        }
        return string.Join('/', parts);
    }

    /// <summary>Text order, with the numbers in it by value: <c>run2</c> comes before <c>run10</c>.</summary>
    internal static readonly IComparer<string> NaturalOrder = Comparer<string>.Create((a, b) =>
    {
        var (left, right) = (Pieces().Matches(a), Pieces().Matches(b));
        for (var index = 0; index < Math.Min(left.Count, right.Count); index++)
        {
            var (x, y) = (left[index].Value, right[index].Value);
            var (p, q) = (x.TrimStart('0'), y.TrimStart('0'));
            var order = char.IsAsciiDigit(x[0]) && char.IsAsciiDigit(y[0]) ? p.Length != q.Length ? p.Length.CompareTo(q.Length) : string.CompareOrdinal(p, q)
                : string.CompareOrdinal(x, y);
            if (order != 0) return order;
        }
        return left.Count != right.Count ? left.Count.CompareTo(right.Count) : string.CompareOrdinal(a, b);
    });

    [GeneratedRegex("[0-9]+|[^0-9]+")]
    private static partial Regex Pieces();
}
