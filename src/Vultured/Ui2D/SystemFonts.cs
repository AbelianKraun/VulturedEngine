namespace Vultured;

/// <summary>Finds a TrueType file among the fonts the operating system ships.</summary>
public static class SystemFonts
{
    /// <summary>File names tried in order, in the system font folder.</summary>
    public static readonly string[] Preferred = ["segoeui.ttf", "arial.ttf", "tahoma.ttf", "verdana.ttf", "calibri.ttf"];

    /// <exception cref="FileNotFoundException">None of the fonts exists.</exception>
    public static string FindDefault()
    {
        var folders = new List<string>();
        var system = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (system.Length > 0) folders.Add(system);
        folders.Add(@"C:\Windows\Fonts");
        string[] unix =
        [
            "/System/Library/Fonts/Supplemental/Arial.ttf",
            "/System/Library/Fonts/Supplemental/Arial Unicode.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf",
            "/usr/share/fonts/truetype/liberation2/LiberationSans-Regular.ttf",
            "/usr/share/fonts/TTF/DejaVuSans.ttf",
        ];
        var candidates = folders.Distinct().SelectMany(folder => Preferred.Select(name => Path.Combine(folder, name))).Concat(unix);
        if (Environment.GetEnvironmentVariable("VULTURED_FONT_PATH") is { Length: > 0 } custom)
            return File.Exists(custom) ? custom : throw new FileNotFoundException("VULTURED_FONT_PATH does not point to a font.", custom);
        return candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("Install a system TrueType font or set VULTURED_FONT_PATH to a .ttf file.");
    }
}
