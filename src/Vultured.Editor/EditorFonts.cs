using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal static unsafe class EditorFonts
{
    // ImGui retains the range pointer for the lifetime of the atlas.
    private static readonly ushort[] IconRanges = CreateIconRanges();
    private static readonly ushort[] TextRanges = PinRanges([0x20, 0xff, 0x2013, 0x2026, 0x2190, 0x2193, 0x2212, 0x2212, 0]);
    internal static ImFontPtr Semibold => ImGui.GetIO().Fonts.Fonts[1];
    internal static ImFontPtr Mono => ImGui.GetIO().Fonts.Fonts[2];
    internal static ImFontPtr Heading => ImGui.GetIO().Fonts.Fonts[3];
    internal static ImFontPtr LargeIcon => ImGui.GetIO().Fonts.Fonts[4];
    internal const float BodySize = 14;

    internal static void Load(ImFontAtlasPtr atlas, float scale)
    {
        var config = new ImFontConfigPtr(ImGuiNative.ImFontConfig_ImFontConfig());
        try
        {
            config.RasterizerDensity = scale;
            Add("Inter-Regular.ttf", BodySize, mergeIcons: true);
            Add("Inter-SemiBold.ttf", BodySize, mergeIcons: true);
            Add("JetBrainsMono-Regular.ttf", 13);
            Add("Inter-SemiBold.ttf", 24);
            fixed (ushort* ranges = IconRanges)
                LoadFile("lucide.ttf", 42, (IntPtr)ranges);
        }
        finally { ImGuiNative.ImFontConfig_destroy(config.NativePtr); }

        void Add(string name, float size, bool mergeIcons = false)
        {
            config.MergeMode = false;
            config.GlyphOffset = Vector2.Zero;
            fixed (ushort* ranges = TextRanges)
                LoadFile(name, size, (IntPtr)ranges);
            if (!mergeIcons) return;
            config.MergeMode = true;
            config.GlyphOffset = new Vector2(0, 3);
            fixed (ushort* ranges = IconRanges)
                LoadFile("lucide.ttf", 15, (IntPtr)ranges);
        }

        void LoadFile(string name, float size, IntPtr ranges)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Fonts", name);
            if (!File.Exists(path)) throw new FileNotFoundException("Missing editor font.", path);
            if (atlas.AddFontFromFileTTF(path, size, config, ranges).NativePtr == null)
                throw new InvalidDataException($"Could not load editor font {name}.");
        }
    }

    private static ushort[] CreateIconRanges()
    {
        var glyphs = Enum.GetValues<EditorIcon>();
        var ranges = GC.AllocateArray<ushort>(glyphs.Length * 2 + 1, pinned: true);
        for (var i = 0; i < glyphs.Length; i++)
            ranges[i * 2] = ranges[i * 2 + 1] = (ushort)glyphs[i];
        return ranges;
    }

    private static ushort[] PinRanges(ReadOnlySpan<ushort> source)
    {
        var ranges = GC.AllocateArray<ushort>(source.Length, pinned: true);
        source.CopyTo(ranges);
        return ranges;
    }
}
