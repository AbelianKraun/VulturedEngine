using System.Numerics;
using StbImageSharp;

namespace Vultured.Editor;

/// <summary>Cuts images into regions and edits them, for the Sprite slicer and the tools. Regions are in pixels of the source image.</summary>
internal static class SpriteSlicer
{
    /// <summary>The pixels of an image file, before any import setting.</summary>
    public static ImageResult Source(ProjectAssets assets, string key)
    {
        if (!ProjectAssets.IsRasterImage(key)) throw new ArgumentException("Slicing needs a PNG, JPEG, TGA or BMP image.");
        using var stream = File.OpenRead(assets.TextureFile(key));
        return ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
    }

    /// <summary>
    /// The regions of an image in pixels of its file, whatever cuts it: a grid, regions or an Aseprite sheet. Those of an
    /// atlas are in pixels of its packed texture.
    /// </summary>
    public static SpriteRegion[] Regions(ProjectAssets assets, string key) => ProjectAssets.IsAtlas(key) ? [.. assets.ReadSprites(key)?.Regions ?? []]
        : Regions(assets, key, assets.ImportSettings(key).Sprites);

    /// <summary>The regions that slicing settings give an image, in pixels of its file. The settings need not be saved.</summary>
    public static SpriteRegion[] Regions(ProjectAssets assets, string key, SpriteImport? sprites) =>
        sprites is null ? [] : Regions(sprites, Source(assets, key), assets.TextureFile(key));

    public static SpriteRegion[] Regions(SpriteImport sprites, ImageResult image, string path = "") =>
        [.. (sprites with { Extrude = 0, Padding = 0, Clips = null }).Apply(image, path).Sheet.Regions];

    /// <summary>
    /// A region around each island of pixels more opaque than <paramref name="threshold"/>, named from the top left in rows.
    /// Islands whose rectangles overlap or come closer than <paramref name="gap"/> pixels are one region; smaller ones than
    /// <paramref name="minimum"/> pixels on both sides are left out.
    /// </summary>
    public static SpriteRegion[] Automatic(ImageResult image, string prefix = "", int threshold = 0, int minimum = 2, int gap = 0)
    {
        var (width, height) = (image.Width, image.Height);
        var seen = new bool[width * height];
        var boxes = new BoxJoiner(width, height, gap);
        var open = new Stack<int>();
        for (var start = 0; start < seen.Length; start++)
        {
            if (seen[start] || !Opaque(start)) continue;
            var (left, top, right, bottom) = (width, height, 0, 0);
            seen[start] = true;
            open.Push(start);
            while (open.TryPop(out var pixel))
            {
                var (x, y) = (pixel % width, pixel / width);
                (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x + 1), Math.Max(bottom, y + 1));
                for (var v = Math.Max(0, y - 1); v <= Math.Min(height - 1, y + 1); v++)
                    for (var u = Math.Max(0, x - 1); u <= Math.Min(width - 1, x + 1); u++)
                        if (v * width + u is var next && !seen[next] && Opaque(next))
                        {
                            seen[next] = true;
                            open.Push(next);
                        }
            }
            boxes.Add((left, top, right, bottom));
        }
        var ordered = Rows(boxes.All.Where(box => box.Right - box.Left >= minimum || box.Bottom - box.Top >= minimum)).ToArray();
        if (ordered.Length > SpriteSheet.MaxRegions) throw new ArgumentException($"The image falls into {ordered.Length} pieces, more than {SpriteSheet.MaxRegions}. Raise the smallest size or the alpha threshold.");
        return [.. ordered.Select((box, index) => new SpriteRegion(FormattableString.Invariant($"{prefix}{index}"), box.Left, box.Top, box.Right - box.Left, box.Bottom - box.Top))];

        bool Opaque(int pixel) => image.Data[pixel * 4 + 3] > threshold;

        // A box belongs to the row whose first box it starts beside.
        static IEnumerable<(int Left, int Top, int Right, int Bottom)> Rows(IEnumerable<(int Left, int Top, int Right, int Bottom)> all)
        {
            var row = new List<(int Left, int Top, int Right, int Bottom)>();
            foreach (var box in all.OrderBy(box => box.Top).ThenBy(box => box.Left))
            {
                if (row.Count > 0 && box.Top >= row[0].Bottom)
                {
                    foreach (var item in row.OrderBy(item => item.Left)) yield return item;
                    row.Clear();
                }
                row.Add(box);
            }
            foreach (var item in row.OrderBy(item => item.Left)) yield return item;
        }
    }

    /// <summary>
    /// Rectangles of which no two overlap or come closer than a gap: one that would is joined with those it meets. A grid of
    /// cells finds them, since an image with noise in its alpha has hundreds of thousands of islands.
    /// </summary>
    private sealed class BoxJoiner(int width, int height, int gap)
    {
        private const int Cell = 32;
        private readonly int _columns = width / Cell + 1;
        private readonly List<int>?[] _cells = new List<int>?[(width / Cell + 1) * (height / Cell + 1)];
        private readonly List<(int Left, int Top, int Right, int Bottom)?> _boxes = [];

        public IEnumerable<(int Left, int Top, int Right, int Bottom)> All => _boxes.OfType<(int, int, int, int)>();

        public void Add((int Left, int Top, int Right, int Bottom) box)
        {
            // A box that grows can reach others, so it goes on until none is left to join.
            while (Meeting(box) is { } index)
            {
                var other = _boxes[index]!.Value;
                var joined = (Math.Min(box.Left, other.Left), Math.Min(box.Top, other.Top), Math.Max(box.Right, other.Right), Math.Max(box.Bottom, other.Bottom));
                if (joined == other) return;
                box = joined;
                _boxes[index] = null;
            }
            foreach (var cell in Cells(box, 0)) (_cells[cell] ??= []).Add(_boxes.Count);
            _boxes.Add(box);
        }

        private int? Meeting((int Left, int Top, int Right, int Bottom) box)
        {
            foreach (var cell in Cells(box, gap))
            {
                if (_cells[cell] is not { } inside) continue;
                inside.RemoveAll(index => _boxes[index] is null);
                foreach (var index in inside)
                    if (_boxes[index] is { } other && box.Left < other.Right + gap && other.Left < box.Right + gap && box.Top < other.Bottom + gap && other.Top < box.Bottom + gap) return index;
            }
            return null;
        }

        private IEnumerable<int> Cells((int Left, int Top, int Right, int Bottom) box, int reach)
        {
            var (last, end) = (Math.Min(width - 1, box.Right + reach - 1) / Cell, Math.Min(height - 1, box.Bottom + reach - 1) / Cell);
            for (var y = Math.Max(0, box.Top - reach) / Cell; y <= end; y++)
                for (var x = Math.Max(0, box.Left - reach) / Cell; x <= last; x++) yield return y * _columns + x;
        }
    }

    /// <summary>A name that no region has yet: <paramref name="prefix"/> and the next free number.</summary>
    public static string FreeName(IEnumerable<SpriteRegion> regions, string prefix = "")
    {
        var names = regions.Select(region => region.Name).ToHashSet(StringComparer.Ordinal);
        for (var number = 0; ; number++)
            if (FormattableString.Invariant($"{prefix}{number}") is var name && !names.Contains(name)) return name;
    }

    /// <summary>The region moved and cut so that it lies in the image, with borders that still fit.</summary>
    public static SpriteRegion Fit(SpriteRegion region, int width, int height)
    {
        var (w, h) = (Math.Clamp(region.Width, 1, width), Math.Clamp(region.Height, 1, height));
        var borders = Vector4.Max(region.Borders, Vector4.Zero);
        if (borders.X + borders.Z > w) (borders.X, borders.Z) = (MathF.Min(borders.X, w), MathF.Max(0, w - MathF.Min(borders.X, w)));
        if (borders.Y + borders.W > h) (borders.Y, borders.W) = (MathF.Min(borders.Y, h), MathF.Max(0, h - MathF.Min(borders.Y, h)));
        return region with { X = Math.Clamp(region.X, 0, width - w), Y = Math.Clamp(region.Y, 0, height - h), Width = w, Height = h, Borders = borders };
    }

    /// <summary>
    /// Drags a side or corner of a region to a pixel edge: <paramref name="a"/> is -1 for the left side and 1 for the right,
    /// <paramref name="b"/> -1 for the top and 1 for the bottom. (0, 0) moves the whole region by <paramref name="to"/>.
    /// </summary>
    public static SpriteRegion Drag(SpriteRegion region, int a, int b, (int X, int Y) to, int width, int height)
    {
        if (a == 0 && b == 0) return Fit(region with { X = region.X + to.X, Y = region.Y + to.Y }, width, height);
        var (left, top, right, bottom) = (region.X, region.Y, region.X + region.Width, region.Y + region.Height);
        var (x, y) = (Math.Clamp(to.X, 0, width), Math.Clamp(to.Y, 0, height));
        if (a < 0) left = Math.Min(x, right - 1);
        if (a > 0) right = Math.Max(x, left + 1);
        if (b < 0) top = Math.Min(y, bottom - 1);
        if (b > 0) bottom = Math.Max(y, top + 1);
        return Fit(region with { X = left, Y = top, Width = right - left, Height = bottom - top }, width, height);
    }

    /// <summary>
    /// Writes the regions of an image, or the pivots and borders of an atlas, and imports it again. Clips keep the names they
    /// use; <paramref name="renamed"/> maps old names to new ones for them.
    /// </summary>
    public static void Save(ProjectAssets assets, string key, IReadOnlyList<SpriteRegion> regions, IReadOnlyDictionary<string, string>? renamed = null)
    {
        if (ProjectAssets.IsAtlas(key))
        {
            var atlas = assets.ReadAtlas(key);
            var sprites = regions.Where(region => region.Pivot != atlas.Pivot || region.Borders != Vector4.Zero)
                .ToDictionary(region => region.Name, region => new AtlasSprite { Pivot = region.Pivot, Borders = region.Borders });
            foreach (var region in regions) SpriteSheet.Validate(region);
            assets.WriteAtlas(key, atlas with { Sprites = sprites.Count == 0 ? null : sprites }, overwrite: true);
            return;
        }
        var settings = assets.ImportSettings(key);
        var old = settings.Sprites ?? new();
        if (old.Aseprite is not null) throw new InvalidOperationException("The Aseprite sheet gives the regions of this image. Change them there, or slice the image another way first.");
        assets.SetImportSettings(key, settings with { Sprites = WithRegions(old, regions, renamed) });
    }

    /// <summary>Slicing settings that cut these regions, with clips that follow the <paramref name="renamed"/> ones.</summary>
    public static SpriteImport WithRegions(SpriteImport sprites, IReadOnlyList<SpriteRegion> regions, IReadOnlyDictionary<string, string>? renamed = null) => sprites with
    {
        Regions = [.. regions], Aseprite = null,
        Clips = renamed is not { Count: > 0 } ? sprites.Clips
            : sprites.Clips?.Select(clip => clip with { Frames = [.. clip.Frames.Select(frame => frame with { Region = renamed.GetValueOrDefault(frame.Region, frame.Region) })] }).ToArray(),
    };

    /// <summary><paramref name="own"/> with the components that an edit of the region on show changed from <paramref name="shown"/> to <paramref name="value"/>.</summary>
    public static Vector4 Edited(Vector4 own, Vector4 shown, Vector4 value)
    {
        for (var each = 0; each < 4; each++)
            if (value[each] != shown[each]) own[each] = value[each];
        return own;
    }

    /// <inheritdoc cref="Edited(Vector4, Vector4, Vector4)"/>
    public static Vector2 Edited(Vector2 own, Vector2 shown, Vector2 value) => new(value.X != shown.X ? value.X : own.X, value.Y != shown.Y ? value.Y : own.Y);
}
