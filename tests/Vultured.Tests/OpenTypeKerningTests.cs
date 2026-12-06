using System.Buffers.Binary;
using Vultured;

namespace Vultured.Tests;

public class OpenTypeKerningTests
{
    private sealed class Writer
    {
        public List<byte> Bytes { get; } = [];

        public Writer U16(params int[] values)
        {
            foreach (var v in values)
            {
                Bytes.Add((byte)(v >> 8));
                Bytes.Add((byte)v);
            }
            return this;
        }

        public Writer U32(uint value)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            Bytes.AddRange(bytes);
            return this;
        }

        public Writer Tag(string tag)
        {
            Bytes.AddRange(System.Text.Encoding.ASCII.GetBytes(tag));
            return this;
        }

        public Writer Append(Writer other)
        {
            Bytes.AddRange(other.Bytes);
            return this;
        }
    }

    /// <summary>Glyph 1 followed by 2 is -50 and by 7 is -10, as a format 1 subtable (4 = XAdvance only).</summary>
    private static Writer PairPosFormat1() => new Writer()
        .U16(1, 22, 4, 0, 1, 12)                  // format, coverage, valueFormat1, valueFormat2, pairSetCount, pairSet
        .U16(2, 2, -50, 7, -10)                   // pair set: count, (second, value)...
        .U16(1, 1, 1);                            // coverage format 1: glyph 1

    /// <summary>Glyphs 3 and 4 followed by glyph 5 are -30, as a class based format 2 subtable.</summary>
    private static Writer PairPosFormat2() => new Writer()
        .U16(2, 24, 4, 0, 34, 44, 2, 2)           // format, coverage, vf1, vf2, classDef1, classDef2, class counts
        .U16(0, 0, 0, -30)                        // class 1 x class 2 records
        .U16(2, 1, 3, 4, 0)                       // coverage format 2: range 3..4 starting at index 0
        .U16(2, 1, 3, 4, 1)                       // class def 1, format 2: glyphs 3..4 are class 1
        .U16(1, 5, 1, 1);                         // class def 2, format 1: glyph 5 is class 1

    private static byte[] BuildFont(bool extension, string script = "latn", string feature = "kern")
    {
        var gpos = new Writer();
        var lookup = new Writer();
        if (extension)
        {
            // Type 9: one extension subtable that points 8 bytes on, at the real subtable.
            lookup.U16(9, 0, 1, 8).U16(1, 2).U32(8).Append(PairPosFormat1());
        }
        else
        {
            lookup.U16(2, 0, 2, 10, 38).Append(PairPosFormat1()).Append(PairPosFormat2());
        }

        var scriptList = new Writer().U16(1).Tag(script).U16(8).U16(4, 0).U16(0, 0xFFFF, 1, 0);
        var featureList = new Writer().U16(1).Tag(feature).U16(8).U16(0, 1, 0);
        var lookupList = new Writer().U16(1, 4).Append(lookup);

        const int headerSize = 10;
        var scriptOffset = headerSize;
        var featureOffset = scriptOffset + scriptList.Bytes.Count;
        var lookupOffset = featureOffset + featureList.Bytes.Count;
        gpos.U16(1, 0, scriptOffset, featureOffset, lookupOffset)
            .Append(scriptList).Append(featureList).Append(lookupList);

        var font = new Writer().U32(0x00010000).U16(1, 16, 0, 0)
            .Tag("GPOS").U32(0).U32(28).U32((uint)gpos.Bytes.Count)
            .Append(gpos);
        return [.. font.Bytes];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reads_format_1_pairs(bool extension)
    {
        var kerning = OpenTypeKerning.Parse(BuildFont(extension));
        Assert.True(kerning.HasPairs);
        Assert.Equal(-50, kerning.GetAdjustment(1, 2));
        Assert.Equal(-10, kerning.GetAdjustment(1, 7));
        Assert.Equal(0, kerning.GetAdjustment(1, 3)); // Covered first glyph, but no such pair.
        Assert.Equal(0, kerning.GetAdjustment(2, 1)); // Pairs are ordered.
        Assert.Equal(-50, kerning.GetAdjustment(1, 2)); // From the cache this time.
    }

    [Fact]
    public void Reads_format_2_class_pairs()
    {
        var kerning = OpenTypeKerning.Parse(BuildFont(extension: false));
        Assert.Equal(-30, kerning.GetAdjustment(3, 5));
        Assert.Equal(-30, kerning.GetAdjustment(4, 5));
        Assert.Equal(0, kerning.GetAdjustment(3, 6)); // Second glyph in class 0.
        Assert.Equal(0, kerning.GetAdjustment(5, 5)); // First glyph not covered.
    }

    [Fact]
    public void Default_script_is_used_when_there_is_no_latin_one()
    {
        Assert.Equal(-50, OpenTypeKerning.Parse(BuildFont(false, script: "DFLT")).GetAdjustment(1, 2));
    }

    [Fact]
    public void Other_features_are_ignored()
    {
        Assert.False(OpenTypeKerning.Parse(BuildFont(false, feature: "liga")).HasPairs);
    }

    [Fact]
    public void Fonts_without_GPOS_or_with_damaged_data_have_no_pairs()
    {
        Assert.False(OpenTypeKerning.Parse([]).HasPairs);
        Assert.False(OpenTypeKerning.Parse(new byte[12]).HasPairs);

        var font = BuildFont(false);
        Assert.False(OpenTypeKerning.Parse(font[..60]).HasPairs);
        var broken = OpenTypeKerning.Parse(font[..(font.Length - 20)]);
        Assert.Equal(0, broken.GetAdjustment(3, 5)); // Format 2 data is cut off: no exception, no kerning.
    }

    [Fact]
    public void Segoe_UI_kerns_AV()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
        if (!File.Exists(path)) return; // Fonts are never bundled: nothing to test without it.

        var data = File.ReadAllBytes(path);
        Assert.True(OpenTypeKerning.Parse(data).HasPairs);
        var font = new BakedFont(data, [16]);
        Assert.True(font.Kerning('A', 'V') < 0f);
        Assert.True(font.Kerning('T', 'o') < 0f);
        Assert.Equal(0f, font.Kerning('A', 'B'));
        Assert.True(TextLayout.MeasureWidth(font, "AV", 16f) < (font.Advance('A') + font.Advance('V')) * 16f);
    }

    private sealed class KernedFont : IFontMetrics
    {
        public float Ascent => 0.8f;
        public float Descent => 0.2f;
        public float LineGap => 0f;
        public float Advance(char character) => 0.5f;
        public float Kerning(char left, char right) => left == 'A' && right == 'V' ? -0.1f : 0f;
    }

    [Fact]
    public void Layout_applies_kerning_between_neighbours_within_a_line()
    {
        var block = new TextBlock();
        TextLayout.Layout(block, new KernedFont(), "AVA", 10f);
        Assert.Equal(4f, block.Glyphs[1].X); // 5 for the first advance, minus 1 for the pair.
        Assert.Equal(9f, block.Glyphs[2].X); // V and A are not a kerned pair.
        Assert.Equal(14f, block.Width);

        TextLayout.Layout(block, new KernedFont(), "A\nV", 10f);
        Assert.Equal(5f, block.Width); // No kerning across lines.
    }
}
