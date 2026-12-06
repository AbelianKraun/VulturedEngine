using System.Buffers.Binary;
using System.Numerics;

namespace Vultured;

/// <summary>
/// Pair kerning read from an OpenType font's GPOS table: the 'kern' feature of the Latin script (or the default
/// script), through pair adjustment lookups (type 2, formats 1 and 2, also behind extension lookups, type 9).
/// Most modern fonts have this and no legacy 'kern' table. Adjustments are in font units, cached per glyph pair.
/// Written from the OpenType specification, "GPOS - Glyph Positioning Table".
/// </summary>
public sealed class OpenTypeKerning
{
    private const ushort XAdvanceFlag = 0x0004;

    private readonly byte[] _data;
    private readonly int[] _lookups; // Offsets of the lookup tables, in application order.
    private readonly Dictionary<uint, int> _cache = [];

    private OpenTypeKerning(byte[] data, int[] lookups)
    {
        _data = data;
        _lookups = lookups;
    }

    /// <summary>The font has GPOS pair adjustments for 'kern'. When false every adjustment is zero.</summary>
    public bool HasPairs => _lookups.Length > 0;

    /// <summary>Reads the GPOS table of an sfnt font file. Malformed or missing data gives a font without pairs, never an exception.</summary>
    public static OpenTypeKerning Parse(byte[] font)
    {
        var none = new OpenTypeKerning(font, []);
        try
        {
            var gpos = FindTable(font, "GPOS"u8);
            if (gpos < 0) return none;
            var lookups = FindKernLookups(font, gpos);
            return lookups.Length == 0 ? none : new OpenTypeKerning(font, lookups);
        }
        catch (ArgumentOutOfRangeException)
        {
            return none;
        }
    }

    /// <summary>Horizontal adjustment in font units to add to the advance of <paramref name="left"/> when <paramref name="right"/> follows. Usually negative.</summary>
    public int GetAdjustment(int left, int right)
    {
        if (_lookups.Length == 0 || left <= 0 || right <= 0 || left > ushort.MaxValue || right > ushort.MaxValue) return 0;
        var key = (uint)left << 16 | (uint)right;
        if (_cache.TryGetValue(key, out var cached)) return cached;
        var total = 0;
        try
        {
            foreach (var lookup in _lookups) total += ApplyLookup(lookup, (ushort)left, (ushort)right);
        }
        catch (ArgumentOutOfRangeException)
        {
            total = 0; // A corrupt table: treat the pair as unkerned.
        }
        _cache[key] = total;
        return total;
    }

    private static int FindTable(byte[] font, ReadOnlySpan<byte> tag)
    {
        var tables = U16(font, 4);
        for (var i = 0; i < tables; i++)
        {
            var record = 12 + i * 16;
            if (font.AsSpan(record, 4).SequenceEqual(tag)) return (int)U32(font, record + 8);
        }
        return -1;
    }

    private static int[] FindKernLookups(byte[] d, int gpos)
    {
        var scriptList = gpos + U16(d, gpos + 4);
        var featureList = gpos + U16(d, gpos + 6);
        var lookupList = gpos + U16(d, gpos + 8);

        // Prefer the Latin script, then the default one; failing both, any script's features will do.
        var features = new SortedSet<int>();
        var script = FindRecord(d, scriptList, "latn"u8);
        if (script < 0) script = FindRecord(d, scriptList, "DFLT"u8);
        if (script >= 0)
        {
            var scriptTable = scriptList + script;
            var langSys = U16(d, scriptTable); // Default language system.
            if (langSys != 0) CollectFeatures(d, scriptTable + langSys, features);
        }
        else
        {
            for (var i = 0; i < U16(d, scriptList); i++)
            {
                var scriptTable = scriptList + U16(d, scriptList + 2 + i * 6 + 4);
                var langSys = U16(d, scriptTable);
                if (langSys != 0) CollectFeatures(d, scriptTable + langSys, features);
            }
        }

        var lookups = new SortedSet<int>();
        var featureCount = U16(d, featureList);
        foreach (var index in features)
        {
            if (index >= featureCount) continue;
            var record = featureList + 2 + index * 6;
            if (!d.AsSpan(record, 4).SequenceEqual("kern"u8)) continue;
            var featureTable = featureList + U16(d, record + 4);
            for (var i = 0; i < U16(d, featureTable + 2); i++) lookups.Add(U16(d, featureTable + 4 + i * 2));
        }

        var lookupCount = U16(d, lookupList);
        return [.. lookups.Where(l => l < lookupCount).Select(l => lookupList + U16(d, lookupList + 2 + l * 2))];
    }

    /// <summary>Offset of the table a tag record points to, relative to the list start, or -1. Records are tag then 16-bit offset.</summary>
    private static int FindRecord(byte[] d, int list, ReadOnlySpan<byte> tag)
    {
        var count = U16(d, list);
        for (var i = 0; i < count; i++)
        {
            var record = list + 2 + i * 6;
            if (d.AsSpan(record, 4).SequenceEqual(tag)) return U16(d, record + 4);
        }
        return -1;
    }

    private static void CollectFeatures(byte[] d, int langSys, SortedSet<int> features)
    {
        var count = U16(d, langSys + 4);
        for (var i = 0; i < count; i++) features.Add(U16(d, langSys + 6 + i * 2));
    }

    private int ApplyLookup(int lookup, ushort left, ushort right)
    {
        var type = U16(_data, lookup);
        var subtableCount = U16(_data, lookup + 4);
        for (var i = 0; i < subtableCount; i++)
        {
            var subtable = lookup + U16(_data, lookup + 6 + i * 2);
            var subtableType = type;
            if (type == 9)
            {
                // Extension: format 1, the real type, then a 32-bit offset from this subtable.
                subtableType = U16(_data, subtable + 2);
                subtable += (int)U32(_data, subtable + 4);
            }
            if (subtableType != 2) continue;
            if (TryPairPos(subtable, left, right, out var adjustment)) return adjustment;
        }
        return 0;
    }

    /// <summary>Returns true when the subtable decides this pair, which stops the lookup at its first match.</summary>
    private bool TryPairPos(int table, ushort left, ushort right, out int adjustment)
    {
        adjustment = 0;
        var format = U16(_data, table);
        var coverage = CoverageIndex(table + U16(_data, table + 2), left);
        if (coverage < 0) return false;
        var format1 = U16(_data, table + 4);
        var format2 = U16(_data, table + 6);
        var size1 = ValueSize(format1);
        var size2 = ValueSize(format2);

        if (format == 1)
        {
            var pairSet = table + U16(_data, table + 10 + coverage * 2);
            var count = U16(_data, pairSet);
            var recordSize = 2 + size1 + size2;
            // Records are sorted by second glyph.
            int lo = 0, hi = count - 1;
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                var record = pairSet + 2 + mid * recordSize;
                var second = U16(_data, record);
                if (second == right)
                {
                    adjustment = XAdvance(format1, record + 2);
                    return true;
                }
                if (second < right) lo = mid + 1; else hi = mid - 1;
            }
            return false;
        }

        if (format == 2)
        {
            var class1 = GlyphClass(table + U16(_data, table + 8), left);
            var class2 = GlyphClass(table + U16(_data, table + 10), right);
            var class1Count = U16(_data, table + 12);
            var class2Count = U16(_data, table + 14);
            if (class1 >= class1Count || class2 >= class2Count) return true;
            var recordSize = size1 + size2;
            var record = table + 16 + (class1 * class2Count + class2) * recordSize;
            adjustment = XAdvance(format1, record);
            return true;
        }
        return false;
    }

    /// <summary>Position of the glyph in the coverage table, or -1 when it is not covered.</summary>
    private int CoverageIndex(int coverage, ushort glyph)
    {
        var format = U16(_data, coverage);
        var count = U16(_data, coverage + 2);
        if (format == 1)
        {
            int lo = 0, hi = count - 1;
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                var candidate = U16(_data, coverage + 4 + mid * 2);
                if (candidate == glyph) return mid;
                if (candidate < glyph) lo = mid + 1; else hi = mid - 1;
            }
        }
        else if (format == 2)
        {
            // Ranges of (first glyph, last glyph, coverage index of the first).
            int lo = 0, hi = count - 1;
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                var range = coverage + 4 + mid * 6;
                if (glyph < U16(_data, range)) hi = mid - 1;
                else if (glyph > U16(_data, range + 2)) lo = mid + 1;
                else return U16(_data, range + 4) + glyph - U16(_data, range);
            }
        }
        return -1;
    }

    /// <summary>Class of the glyph, 0 for glyphs the table does not list.</summary>
    private int GlyphClass(int classDef, ushort glyph)
    {
        var format = U16(_data, classDef);
        if (format == 1)
        {
            var start = U16(_data, classDef + 2);
            var count = U16(_data, classDef + 4);
            return glyph >= start && glyph - start < count ? U16(_data, classDef + 6 + (glyph - start) * 2) : 0;
        }
        if (format == 2)
        {
            var count = U16(_data, classDef + 2);
            int lo = 0, hi = count - 1;
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                var range = classDef + 4 + mid * 6;
                if (glyph < U16(_data, range)) hi = mid - 1;
                else if (glyph > U16(_data, range + 2)) lo = mid + 1;
                else return U16(_data, range + 4);
            }
        }
        return 0;
    }

    private static int ValueSize(int valueFormat) => BitOperations.PopCount((uint)valueFormat) * 2;

    /// <summary>The XAdvance field of a value record, which follows XPlacement and YPlacement when present.</summary>
    private int XAdvance(int valueFormat, int record)
    {
        if ((valueFormat & XAdvanceFlag) == 0) return 0;
        var skipped = BitOperations.PopCount((uint)(valueFormat & (XAdvanceFlag - 1)));
        return BinaryPrimitives.ReadInt16BigEndian(_data.AsSpan(record + skipped * 2, 2));
    }

    private static int U16(byte[] d, int offset) => BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(offset, 2));
    private static uint U32(byte[] d, int offset) => BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(offset, 4));
}
