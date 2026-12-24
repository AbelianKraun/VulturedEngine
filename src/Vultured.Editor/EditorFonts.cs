using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal static unsafe class EditorFonts
{
    // ImGui retains the range pointer for the lifetime of the atlas.
    private static readonly ushort[] IconRanges = CreateIconRanges();
    private static readonly ushort[] TextRanges = PinRanges([0x20, 0xff, 0x2013, 0x2026, 0x2190, 0x2193, 0x2212, 0x2212, 0]);
    /// <summary>What Inter has of the languages written in Latin, Greek and Cyrillic.</summary>
    private static readonly ushort[] BodyRanges = PinRanges(
        [0x20, 0x24f, 0x2b0, 0x52f, 0x1e00, 0x1fff, 0x2010, 0x2027, 0x2039, 0x203a, 0x20a0, 0x20bf, 0x2116, 0x2122, 0x2190, 0x2193, 0x2212, 0x2212, 0]);
    /// <summary>Characters of the project's texts that Inter lacks, by the font that has them. The atlas reads the fonts and ranges as long as it lives.</summary>
    private static readonly Dictionary<FontFace, SortedSet<ushort>> Extra = [];
    private static readonly HashSet<char> Asked = [];
    private static readonly List<ushort[]> ExtraRanges = [];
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
            Add("Inter-Regular.ttf", BodySize, mergeIcons: true, BodyRanges);
            AddExtra();
            Add("Inter-SemiBold.ttf", BodySize, mergeIcons: true);
            Add("JetBrainsMono-Regular.ttf", 13);
            Add("Inter-SemiBold.ttf", 24);
            fixed (ushort* ranges = IconRanges)
                LoadFile("lucide.ttf", 42, (IntPtr)ranges);
        }
        finally { ImGuiNative.ImFontConfig_destroy(config.NativePtr); }

        void AddExtra()
        {
            ExtraRanges.Clear();
            config.MergeMode = true;
            config.GlyphOffset = Vector2.Zero;
            config.FontDataOwnedByAtlas = false;
            foreach (var (face, characters) in Extra)
            {
                var ranges = PinRanges([.. characters.SelectMany(character => new[] { character, character }), 0]);
                ExtraRanges.Add(ranges);
                fixed (byte* data = face.Data)
                fixed (ushort* first = ranges)
                    atlas.AddFontFromMemoryTTF((IntPtr)data, face.Data.Length, BodySize, config, (IntPtr)first);
            }
            config.FontDataOwnedByAtlas = true;
        }

        void Add(string name, float size, bool mergeIcons = false, ushort[]? characters = null)
        {
            config.MergeMode = false;
            config.GlyphOffset = Vector2.Zero;
            fixed (ushort* ranges = characters ?? TextRanges)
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

    /// <summary>Notes the characters of a text that the body font does not have but another one does.</summary>
    /// <returns>Whether there are new ones, which <see cref="DebugUi.ReloadFonts"/> shows.</returns>
    internal static bool Include(string text)
    {
        var added = false;
        foreach (var character in text)
        {
            // The interface draws UTF-16 units one by one.
            if (character < 0x2b0 || char.IsSurrogate(character) || !Asked.Add(character) || InBody(character)) continue;
            if (FontFallbacks.Shared.Find(character) is not { } face) continue;
            if (!Extra.TryGetValue(face, out var characters)) Extra[face] = characters = [];
            added |= characters.Add(character);
        }
        return added;

        static bool InBody(char character)
        {
            for (var i = 0; BodyRanges[i] != 0; i += 2)
                if (character >= BodyRanges[i] && character <= BodyRanges[i + 1]) return true;
            return false;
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
