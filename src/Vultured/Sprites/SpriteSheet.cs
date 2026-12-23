using System.Globalization;
using System.Numerics;
using System.Text;

namespace Vultured;

/// <summary>A named rectangle of a texture, in pixels from its top left corner.</summary>
public sealed record SpriteRegion(string Name, int X, int Y, int Width, int Height)
{
    /// <summary>The point that sits on the node: (0, 0) is the bottom left of the region and (1, 1) its top right.</summary>
    public Vector2 Pivot { get; init; } = new(0.5f);

    /// <summary>Nine-slice borders in pixels: left, top, right, bottom.</summary>
    public Vector4 Borders { get; init; }
}

/// <summary>
/// The named regions of a texture and the clips made of them. An import setting or an atlas writes it (<see cref="Texture.Sprites"/>), and a script can
/// slice a texture of its own by assigning one.
/// </summary>
public sealed class SpriteSheet
{
    /// <summary>The most regions one texture holds.</summary>
    public const int MaxRegions = 16384;

    private readonly Dictionary<string, SpriteRegion> _byName;
    private readonly SpriteRegion[] _regions;

    /// <param name="width">Width of the texture the regions are measured in.</param>
    /// <param name="clips">Animations a <see cref="SpriteAnimator"/> plays by name.</param>
    /// <exception cref="ArgumentException">A region leaves the texture, repeats a name or has an invalid pivot or border, or a clip is not valid.</exception>
    public SpriteSheet(int width, int height, IEnumerable<SpriteRegion> regions, IEnumerable<SpriteClip>? clips = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        (Width, Height, _regions) = (width, height, regions.ToArray());
        if (_regions.Length > MaxRegions) throw new ArgumentException($"A texture holds at most {MaxRegions} sprite regions.");
        _byName = new(_regions.Length, StringComparer.Ordinal);
        foreach (var region in _regions)
        {
            Validate(region);
            if (region.X < 0 || region.Y < 0 || region.Width < 1 || region.Height < 1
                || (long)region.X + region.Width > width || (long)region.Y + region.Height > height)
                throw new ArgumentException($"Sprite region '{region.Name}' leaves the {width}x{height} texture.");
            if (!_byName.TryAdd(region.Name, region)) throw new ArgumentException($"Two sprite regions are named '{region.Name}'.");
        }
        Clips = [.. clips ?? []];
        SpriteClip.Validate(Clips);
    }

    /// <summary>Size in pixels of the texture as it was imported. A web export may store the texture smaller; regions keep these units.</summary>
    public int Width { get; }
    public int Height { get; }
    public IReadOnlyList<SpriteRegion> Regions => _regions;
    /// <summary>The animations that came with the image, such as the tags of an Aseprite sheet.</summary>
    public IReadOnlyList<SpriteClip> Clips { get; }

    /// <summary>The region called <paramref name="name"/>, or null.</summary>
    public SpriteRegion? Find(string name) => _byName.GetValueOrDefault(name);

    /// <summary>
    /// Cuts a texture into equal cells, left to right and top to bottom, named <paramref name="prefix"/> followed by the
    /// cell's number from 0. Cells that do not fit whole are left out.
    /// </summary>
    public static SpriteSheet Grid(int width, int height, int cellWidth, int cellHeight, string prefix = "", int offsetX = 0, int offsetY = 0,
        int spacingX = 0, int spacingY = 0)
    {
        if (cellWidth < 1 || cellHeight < 1 || offsetX < 0 || offsetY < 0 || spacingX < 0 || spacingY < 0)
            throw new ArgumentException("A sprite grid needs cells of at least one pixel and no negative offset or spacing.");
        var columns = Math.Max(0, (width - offsetX + spacingX) / (cellWidth + spacingX));
        var rows = Math.Max(0, (height - offsetY + spacingY) / (cellHeight + spacingY));
        if ((long)columns * rows > MaxRegions) throw new ArgumentException($"The sprite grid makes more than {MaxRegions} cells.");
        var regions = new SpriteRegion[columns * rows];
        for (var index = 0; index < regions.Length; index++)
            regions[index] = new(prefix + index.ToString(CultureInfo.InvariantCulture), offsetX + index % columns * (cellWidth + spacingX),
                offsetY + index / columns * (cellHeight + spacingY), cellWidth, cellHeight);
        return new(width, height, regions);
    }

    internal static void Validate(SpriteRegion region)
    {
        if (string.IsNullOrWhiteSpace(region.Name) || region.Name.Length > 200 || region.Name.Any(char.IsControl))
            throw new ArgumentException("A sprite region needs a name of up to 200 printable characters.");
        if (!float.IsFinite(region.Pivot.X) || !float.IsFinite(region.Pivot.Y))
            throw new ArgumentException($"The pivot of sprite region '{region.Name}' must be finite.");
        var borders = region.Borders;
        if (!(borders.X >= 0 && borders.Y >= 0 && borders.Z >= 0 && borders.W >= 0
              && borders.X + borders.Z <= region.Width && borders.Y + borders.W <= region.Height))
            throw new ArgumentException($"The borders of sprite region '{region.Name}' do not fit in it.");
    }

    /// <summary>One line for the size, then one per region and one per clip, as cooked textures store it. A clip's line starts with a tab.</summary>
    internal byte[] Write()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{Width}\t{Height}");
        foreach (var region in _regions)
            text.Append(CultureInfo.InvariantCulture,
                $"\n{region.Name}\t{region.X}\t{region.Y}\t{region.Width}\t{region.Height}\t{region.Pivot.X:R}\t{region.Pivot.Y:R}\t{region.Borders.X:R}\t{region.Borders.Y:R}\t{region.Borders.Z:R}\t{region.Borders.W:R}");
        foreach (var clip in Clips)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n\t{clip.Name}\t{(int)clip.Loop}");
            foreach (var frame in clip.Frames) text.Append(CultureInfo.InvariantCulture, $"\t{frame.Region}\t{frame.Duration:R}\t{frame.Event}");
        }
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    internal static SpriteSheet Read(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var lines = Encoding.UTF8.GetString(bytes).Split('\n');
            var size = lines[0].Split('\t');
            return new(Integer(size[0]), Integer(size[1]), lines.Skip(1).Where(line => line[0] != '\t').Select(line =>
            {
                var part = line.Split('\t');
                return new SpriteRegion(part[0], Integer(part[1]), Integer(part[2]), Integer(part[3]), Integer(part[4]))
                {
                    Pivot = new(Number(part[5]), Number(part[6])),
                    Borders = new(Number(part[7]), Number(part[8]), Number(part[9]), Number(part[10])),
                };
            }), lines.Skip(1).Where(line => line[0] == '\t').Select(line =>
            {
                var part = line.Split('\t');
                return new SpriteClip
                {
                    Name = part[1], Loop = (SpriteLoop)Integer(part[2]),
                    Frames = [.. part.Skip(3).Chunk(3).Select(frame => new SpriteFrame { Region = frame[0], Duration = Number(frame[1]), Event = frame[2] is { Length: > 0 } name ? name : null })],
                };
            }));
        }
        catch (Exception error) when (error is FormatException or OverflowException or IndexOutOfRangeException or ArgumentException)
        {
            throw new InvalidDataException("Invalid sprite regions in a cooked texture.", error);
        }

        static int Integer(string text) => int.Parse(text, CultureInfo.InvariantCulture);
        static float Number(string text) => float.Parse(text, CultureInfo.InvariantCulture);
    }
}
