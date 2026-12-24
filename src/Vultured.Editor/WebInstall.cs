using System.Text.Json;
using StbImageSharp;

namespace Vultured.Editor;

/// <summary>What a browser needs to install an exported game: a web app manifest and two icons beside the page.</summary>
internal static class WebInstall
{
    public const string Manifest = "manifest.webmanifest";
    /// <summary>The page's own background, so the start of an installed game does not flash.</summary>
    private const string Background = "#101623";
    private static readonly int[] IconSizes = [192, 512];
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <param name="icon">The project's icon, or null for a plain play sign.</param>
    public static void Write(string folder, string name, string? description, ScreenOrientation orientation, ImageResult? icon)
    {
        var icons = new BuildIcons(icon ?? PlaySign());
        foreach (var size in IconSizes) File.WriteAllBytes(Path.Combine(folder, IconFile(size)), icons.Png(size));
        // Paths are relative to the manifest, so the game installs from any folder of a site. Without an id the browser takes the
        // start address, which tells the games of one site apart; a relative id would count from the root of the site.
        var manifest = new Dictionary<string, object>
        {
            ["name"] = name, ["short_name"] = name, ["start_url"] = "./", ["scope"] = "./",
            ["display"] = "fullscreen", ["display_override"] = new[] { "fullscreen", "standalone" },
            ["orientation"] = orientation.ToString().ToLowerInvariant(),
            ["background_color"] = Background, ["theme_color"] = Background,
            ["icons"] = IconSizes.Select(size => new { src = IconFile(size), sizes = $"{size}x{size}", type = "image/png" }),
        };
        if (!string.IsNullOrWhiteSpace(description)) manifest["description"] = description;
        File.WriteAllText(Path.Combine(folder, Manifest), JsonSerializer.Serialize(manifest, Indented));
    }

    private static string IconFile(int size) => $"icon-{size}.png";

    private static ImageResult PlaySign()
    {
        const int size = 512;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var sign = x >= 180 && Math.Abs(y - size / 2) * 1.25f <= 372 - x;
            ReadOnlySpan<byte> color = sign ? [236, 240, 247, 255] : [28, 38, 58, 255];
            color.CopyTo(pixels.AsSpan((y * size + x) * 4));
        }
        return new() { Width = size, Height = size, Comp = ColorComponents.RedGreenBlueAlpha, SourceComp = ColorComponents.RedGreenBlueAlpha, Data = pixels };
    }
}
