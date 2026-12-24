namespace Vultured;

/// <summary>Finds a TrueType file among the fonts the operating system ships.</summary>
public static class SystemFonts
{
    /// <summary>File names tried in order, in the system font folder.</summary>
    public static readonly string[] Preferred = ["segoeui.ttf", "arial.ttf", "tahoma.ttf", "verdana.ttf", "calibri.ttf"];

    /// <summary>
    /// Fonts for the characters the first one lacks, by script: other European and Middle Eastern ones, Japanese, Chinese,
    /// Korean and symbols. Japanese comes before Chinese, so shared characters take their Japanese shape unless the game
    /// adds a Chinese font of its own.
    /// </summary>
    private static readonly string[] FallbackNames =
    [
        "segoeui.ttf", "tahoma.ttf", "YuGothM.ttc", "meiryo.ttc", "msgothic.ttc", "msyh.ttc", "simsun.ttc", "msjh.ttc", "malgun.ttf", "gulim.ttc",
        "seguisym.ttf", "Nirmala.ttf", "Nirmala.ttc", "LeelawUI.ttf",
    ];

    private static readonly string[] UnixFallbacks =
    [
        "/System/Library/Fonts/Supplemental/Arial Unicode.ttf",
        "/System/Library/Fonts/Hiragino Sans GB.ttc",
        "/System/Library/Fonts/AppleSDGothicNeo.ttc",
        "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
        "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf",
        "/usr/share/fonts/TTF/DejaVuSans.ttf",
        "/usr/share/fonts/truetype/noto/NotoSansArabic-Regular.ttf",
        "/usr/share/fonts/truetype/noto/NotoSansHebrew-Regular.ttf",
        "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc",
        "/usr/share/fonts/noto-cjk/NotoSansCJK-Regular.ttc",
        "/usr/share/fonts/google-noto-cjk/NotoSansCJK-Regular.ttc",
        "/usr/share/fonts/truetype/droid/DroidSansFallbackFull.ttf",
        "/system/fonts/Roboto-Regular.ttf",
        "/system/fonts/NotoNaskhArabic-Regular.ttf",
        "/system/fonts/NotoSansHebrew-Regular.ttf",
        "/system/fonts/NotoSansCJK-Regular.ttc",
    ];

    private static readonly Lazy<string[]> Installed = new(static () =>
        [.. Folders().SelectMany(folder => FallbackNames.Select(name => Path.Combine(folder, name))).Concat(UnixFallbacks).Where(File.Exists)]);

    /// <summary>The installed fonts that stand in for missing characters, in the order they are asked.</summary>
    internal static IReadOnlyList<string> Fallbacks() => Installed.Value;

    private static IEnumerable<string> Folders()
    {
        var folders = new List<string>();
        var system = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (system.Length > 0) folders.Add(system);
        folders.Add(@"C:\Windows\Fonts");
        return folders.Distinct();
    }

    /// <exception cref="FileNotFoundException">None of the fonts exists.</exception>
    public static string FindDefault()
    {
        string[] unix =
        [
            "/System/Library/Fonts/Supplemental/Arial.ttf",
            "/System/Library/Fonts/Supplemental/Arial Unicode.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf",
            "/usr/share/fonts/truetype/liberation2/LiberationSans-Regular.ttf",
            "/usr/share/fonts/TTF/DejaVuSans.ttf",
        ];
        var candidates = Folders().SelectMany(folder => Preferred.Select(name => Path.Combine(folder, name))).Concat(unix);
        if (Environment.GetEnvironmentVariable("VULTURED_FONT_PATH") is { Length: > 0 } custom)
            return File.Exists(custom) ? custom : throw new FileNotFoundException("VULTURED_FONT_PATH does not point to a font.", custom);
        return candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("Install a system TrueType font or set VULTURED_FONT_PATH to a .ttf file.");
    }
}
