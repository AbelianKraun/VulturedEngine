using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Vultured;

/// <summary>How a photometric file measures directions.</summary>
public enum PhotometricType
{
    /// <summary>Vertical angles from straight ahead, horizontal angles around the light. Nearly all lamp files use it.</summary>
    C = 1,
    /// <summary>Planes turn around the light's horizontal axis. Floodlights.</summary>
    B = 2,
    /// <summary>Planes turn around the light's vertical axis. Vehicle lamps and spotlights.</summary>
    A = 3,
}

/// <summary>The tables of the profiles in use, one after another in the layout the shaders read, for either renderer.</summary>
internal sealed class LightProfileTables
{
    /// <summary>Different profiles one view can show.</summary>
    public const int Slots = 16;

    private readonly LayerCache<LightProfile> _slots = new(Slots);
    private bool _warned;

    /// <summary>Every slot's table; empty until a light has a profile.</summary>
    public uint[] Words { get; private set; } = [];

    public void BeginFrame() => _slots.BeginFrame();

    /// <summary>The profile's slot, -1 for none; <paramref name="changed"/> when <see cref="Words"/> has to be uploaded again.</summary>
    public int Slot(LightProfile? profile, out bool changed)
    {
        changed = false;
        if (profile is null) return -1;
        var slot = _slots.Acquire(profile, out changed);
        if (slot < 0)
        {
            if (!_warned) Log.Warning($"More than {Slots} different light profiles in one view; the rest shine evenly.");
            _warned = true;
        }
        else if (changed)
        {
            if (Words.Length == 0) Words = new uint[Slots * LightProfile.TableWords];
            profile.Table.CopyTo(Words, slot * LightProfile.TableWords);
        }
        return slot;
    }
}

/// <summary>
/// The angular intensity of a real lamp, read from a photometric file (IES LM-63, <c>.ies</c>). A point or spot light
/// with a profile shines by it: straight ahead is the node's forward axis (local -Z), the horizontal angle 0 lies along
/// local +X and 90 along local +Y. Profiles do not change once made, so lights can share one.
/// </summary>
public sealed class LightProfile
{
    /// <summary>The file ending of a photometric file.</summary>
    public const string Extension = ".ies";

    /// <summary>Largest file <see cref="Load"/> accepts, in bytes.</summary>
    internal const int MaxFileBytes = 4 << 20;

    /// <summary>Directions of the table the shaders read: one row per degree from straight ahead, one column per 2.5 degrees around.</summary>
    internal const int TableRows = 181, TableColumns = 144;

    /// <summary>32-bit words of one table: two 16-bit values each.</summary>
    internal const int TableWords = TableRows * TableColumns / 2;

    private const int MaxAngles = 1024;

    private readonly float[] _vertical;
    private readonly float[] _horizontal;
    private readonly float[] _candela; // one run of vertical angles per horizontal angle
    private uint[]? _table;

    private LightProfile(PhotometricType type, float[] vertical, float[] horizontal, float[] candela,
        IReadOnlyDictionary<string, string> keywords)
    {
        (Type, _vertical, _horizontal, _candela, Keywords) = (type, vertical, horizontal, candela, keywords);
        CheckAngles(vertical, "vertical");
        CheckAngles(horizontal, "horizontal");
        CheckLayout();
        MaxCandela = candela.Max();
        if (!(MaxCandela > 0)) throw new InvalidDataException("The profile gives no light: every candela value is 0.");
        Lumens = Integrate();
        BeamAngle = AngleAbove(0.5f);
        FieldAngle = AngleAbove(0.1f);
    }

    private const string BuiltInPrefix = "builtin:";
    private static readonly string[] BuiltInNames = ["NarrowSpot", "WallWasher", "ShadedBulb"];
    private static readonly ConcurrentDictionary<string, LightProfile> BuiltIns = new(StringComparer.Ordinal);

    /// <summary>
    /// The keys of the profiles that come with the engine: a narrow spot, a wall washer that throws its light towards
    /// local +X, and a bulb in a shade open above and below. They work wherever a file's key does.
    /// </summary>
    public static IReadOnlyList<string> BuiltInKeys { get; } = [.. BuiltInNames.Select(name => BuiltInPrefix + name)];

    internal static bool IsBuiltIn(string key) => key.StartsWith(BuiltInPrefix, StringComparison.Ordinal);

    /// <summary>One of <see cref="BuiltInKeys"/>.</summary>
    /// <exception cref="FileNotFoundException">There is no built-in profile with that key.</exception>
    public static LightProfile BuiltIn(string key) => BuiltIns.GetOrAdd(key, static key =>
    {
        if (!BuiltInKeys.Contains(key)) throw new FileNotFoundException($"There is no built-in light profile '{key}'.", key);
        using var stream = typeof(LightProfile).Assembly.GetManifestResourceStream(key[BuiltInPrefix.Length..] + Extension)!;
        var profile = Load(stream);
        profile.Key = key;
        return profile;
    });

    /// <summary>The asset key it was loaded from, such as <c>Lights/Bollard.ies</c>; null for one a script made.</summary>
    public string? Key { get; internal set; }

    public PhotometricType Type { get; }

    /// <summary>The file's keywords, such as <c>MANUFAC</c> and <c>LUMINAIRE</c>, without their brackets.</summary>
    public IReadOnlyDictionary<string, string> Keywords { get; }

    /// <summary>The luminaire's description from the file, or its catalogue number, or an empty text.</summary>
    public string Luminaire => Keywords.GetValueOrDefault("LUMINAIRE") ?? Keywords.GetValueOrDefault("LUMCAT") ?? "";

    /// <summary>The strongest intensity in any direction, in candela.</summary>
    public float MaxCandela { get; }

    /// <summary>Light emitted in all directions together, in lumens, worked out from the candela values.</summary>
    public float Lumens { get; }

    /// <summary>Electrical power from the file, in watts; 0 when it does not say.</summary>
    public float Watts { get; private init; }

    /// <summary>Full angle in degrees inside which the light reaches half of <see cref="MaxCandela"/>.</summary>
    public float BeamAngle { get; }

    /// <summary>Full angle in degrees inside which the light reaches a tenth of <see cref="MaxCandela"/>.</summary>
    public float FieldAngle { get; }

    /// <summary>The measured vertical angles in degrees.</summary>
    public ReadOnlySpan<float> VerticalAngles => _vertical;

    /// <summary>The measured horizontal angles in degrees; one alone means the light is the same all around.</summary>
    public ReadOnlySpan<float> HorizontalAngles => _horizontal;

    /// <summary>
    /// Makes a type C profile from numbers, for a light shape a script works out. <paramref name="candela"/> holds every
    /// vertical angle for the first horizontal angle, then for the next. Horizontal angles may stop at 0, 90 or 180
    /// degrees, or run from 90 to 270, as in a photometric file; the rest mirrors them.
    /// </summary>
    public static LightProfile Create(ReadOnlySpan<float> verticalAngles, ReadOnlySpan<float> horizontalAngles, ReadOnlySpan<float> candela)
    {
        if (candela.Length != verticalAngles.Length * horizontalAngles.Length)
            throw new ArgumentException("A profile needs a candela value for each pair of angles.", nameof(candela));
        foreach (var value in candela)
            if (!float.IsFinite(value) || value < 0) throw new ArgumentException("Candela values must be 0 or more.", nameof(candela));
        return new LightProfile(PhotometricType.C, verticalAngles.ToArray(), horizontalAngles.ToArray(), candela.ToArray(),
            new Dictionary<string, string>());
    }

    /// <summary>Reads a photometric file from disk.</summary>
    /// <exception cref="InvalidDataException">The file is not a photometric file the engine can read.</exception>
    public static LightProfile Load(string path)
    {
        using var file = File.OpenRead(path);
        return Load(file);
    }

    /// <summary>Reads a photometric file from <paramref name="stream"/>.</summary>
    /// <exception cref="InvalidDataException">The data is not a photometric file the engine can read.</exception>
    public static LightProfile Load(Stream stream)
    {
        using var data = new MemoryStream();
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 14);
        try
        {
            while (stream.Read(buffer) is var read and > 0)
            {
                data.Write(buffer, 0, read);
                if (data.Length > MaxFileBytes) throw new InvalidDataException("The photometric file is larger than 4 MB.");
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        // The standard is ASCII; makers write names in their own code page, which must not stop the file from loading.
        return Parse(Encoding.Latin1.GetString(data.GetBuffer(), 0, (int)data.Length));
    }

    /// <summary>Loads profiles by asset key through <paramref name="open"/>, each once.</summary>
    internal static Func<string, LightProfile> Cached(Func<string, Stream> open)
    {
        var loaded = new Dictionary<string, LightProfile>(StringComparer.Ordinal);
        return key =>
        {
            if (IsBuiltIn(key)) return BuiltIn(key);
            if (loaded.TryGetValue(key, out var profile)) return profile;
            using var stream = open(key);
            profile = Load(stream);
            profile.Key = key;
            return loaded[key] = profile;
        };
    }

    /// <summary>
    /// Reads the text of an LM-63 file: the 1986, 1991, 1995, 2002 and 2019 forms, photometric types A, B and C, and
    /// every horizontal symmetry. The table of a tilted lamp (<c>TILT=</c>) is skipped.
    /// </summary>
    /// <exception cref="InvalidDataException">The text is not a photometric file the engine can read.</exception>
    public static LightProfile Parse(string text)
    {
        var keywords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var position = text.Length > 0 && text[0] == '\uFEFF' ? 1 : 0;
        var first = true;
        // The 1986 and 1991 forms scale by the ballast-lamp factor. Later forms keep other data in its place.
        var ballastLampFactor = true;
        string? tilt = null;
        string? last = null;
        while (tilt is null)
        {
            if (position >= text.Length) throw new InvalidDataException("This is not a photometric file: it has no TILT= line.");
            var end = text.AsSpan(position).IndexOfAny('\r', '\n');
            var line = (end < 0 ? text[position..] : text.Substring(position, end)).Trim();
            position = end < 0 ? text.Length : position + end + 1;
            if (first && line.Length > 0)
            {
                first = false;
                if (line.StartsWith("IES", StringComparison.OrdinalIgnoreCase))
                {
                    ballastLampFactor = line.Contains("91", StringComparison.Ordinal) || line.EndsWith("86", StringComparison.Ordinal);
                    continue;
                }
            }
            if (line.StartsWith("TILT", StringComparison.OrdinalIgnoreCase) && line.IndexOf('=') is var equals and > 0)
                tilt = line[(equals + 1)..].Trim();
            else if (line.StartsWith('[') && line.IndexOf(']') is var close and > 1)
            {
                var name = line[1..close].Trim();
                var value = line[(close + 1)..].Trim();
                if (name.Equals("MORE", StringComparison.OrdinalIgnoreCase) && last is not null) keywords[last] += "\n" + value;
                else keywords[last = name] = value;
            }
        }

        var numbers = new NumberReader(text, position);
        if (tilt.Equals("INCLUDE", StringComparison.OrdinalIgnoreCase))
        {
            numbers.Next("lamp to luminaire geometry");
            var pairs = numbers.Count("tilt angles", 0);
            for (var i = 0; i < pairs * 2; i++) numbers.Next("tilt table");
        }
        numbers.Next("number of lamps");
        numbers.Next("lumens per lamp");
        var multiplier = numbers.Next("candela multiplier");
        var verticalCount = numbers.Count("vertical angles", 1);
        var horizontalCount = numbers.Count("horizontal angles", 1);
        var type = numbers.Next("photometric type");
        if (type is not (1 or 2 or 3)) throw new InvalidDataException($"The photometric type is {type:0.##}; expected 1 (C), 2 (B) or 3 (A).");
        for (var i = 0; i < 4; i++) numbers.Next("luminaire dimensions");
        var ballast = numbers.Next("ballast factor");
        var ballastLamp = numbers.Next("ballast-lamp factor");
        var watts = numbers.Next("input watts");
        var scale = multiplier * ballast * (ballastLampFactor ? ballastLamp : 1);
        if (!float.IsFinite(scale) || scale <= 0) throw new InvalidDataException("The candela multiplier and the ballast factors must be above 0.");

        var vertical = new float[verticalCount];
        for (var i = 0; i < vertical.Length; i++) vertical[i] = numbers.Next("vertical angles");
        var horizontal = new float[horizontalCount];
        for (var i = 0; i < horizontal.Length; i++) horizontal[i] = numbers.Next("horizontal angles");
        var candela = new float[verticalCount * horizontalCount];
        for (var i = 0; i < candela.Length; i++)
        {
            candela[i] = Math.Max(0, numbers.Next("candela values") * scale);
            if (!float.IsFinite(candela[i])) throw new InvalidDataException("A candela value is out of range.");
        }
        return new LightProfile((PhotometricType)(int)type, vertical, horizontal, candela, keywords) { Watts = Math.Max(0, watts) };
    }

    /// <summary>
    /// Intensity in candela at <paramref name="vertical"/> degrees from straight ahead (0 to 180) and
    /// <paramref name="horizontal"/> degrees around the light.
    /// </summary>
    public float Candela(float vertical, float horizontal)
    {
        if (Type != PhotometricType.C)
        {
            var (sin, cos) = MathF.SinCos(vertical * MathF.PI / 180);
            var (y, x) = MathF.SinCos(horizontal * MathF.PI / 180);
            return Candela(new Vector3(sin * x, sin * y, -cos));
        }
        if (vertical < _vertical[0] - 0.01f || vertical > _vertical[^1] + 0.01f) return 0;
        horizontal -= MathF.Floor(horizontal / 360) * 360;
        var (first, last) = (_horizontal[0], _horizontal[^1]);
        if (_horizontal.Length == 1) return Sample(0, 0, 0, vertical);
        if (first == 90 && last == 270)
        {
            // Mirrored across the plane through 90 and 270.
            if (horizontal < 90) horizontal = 180 - horizontal;
            else if (horizontal > 270) horizontal = 540 - horizontal;
        }
        else if (last <= 180)
        {
            if (horizontal > 180) horizontal = 360 - horizontal;
            if (last == 90 && horizontal > 90) horizontal = 180 - horizontal;
        }
        else if (horizontal > last || horizontal < first)
        {
            // A file may leave out 360, or start past 0: the last plane then meets the first one.
            var gap = first + 360 - last;
            var past = horizontal > last ? horizontal - last : horizontal + 360 - last;
            return Sample(_horizontal.Length - 1, 0, gap > 0 ? past / gap : 0, vertical);
        }
        var (low, high, between) = Find(_horizontal, horizontal);
        return Sample(low, high, between, vertical);
    }

    /// <summary>Intensity in candela along <paramref name="direction"/>, in the space of the light's node.</summary>
    public float Candela(Vector3 direction)
    {
        const float degrees = 180 / MathF.PI;
        if (direction.LengthSquared() < 1e-12f) return 0;
        direction = Vector3.Normalize(direction);
        if (Type == PhotometricType.C)
        {
            var around = new Vector2(direction.X, direction.Y).Length();
            return Candela(MathF.Atan2(around, -direction.Z) * degrees,
                around > 1e-6f ? MathF.Atan2(direction.Y, direction.X) * degrees : 0);
        }
        var (vertical, horizontal) = Type == PhotometricType.A
            ? (MathF.Asin(Math.Clamp(direction.Y, -1, 1)), MathF.Atan2(direction.X, -direction.Z))
            : (MathF.Atan2(direction.Y, -direction.Z), MathF.Asin(Math.Clamp(direction.X, -1, 1)));
        return Inside(_vertical, vertical * degrees) is { } v && Inside(_horizontal, horizontal * degrees) is { } h
            ? Sample(h.Low, h.High, h.Between, v.Angle) : 0;

        // Angles that start at 0 describe both sides.
        static (int Low, int High, float Between, float Angle)? Inside(float[] angles, float angle)
        {
            if (angles[0] >= 0) angle = Math.Abs(angle);
            if (angles.Length > 1 && (angle < angles[0] - 0.01f || angle > angles[^1] + 0.01f)) return null;
            var (low, high, between) = Find(angles, angle);
            return (low, high, between, angle);
        }
    }

    /// <summary>
    /// The table the shaders read, relative to <see cref="MaxCandela"/>: <see cref="TableRows"/> rows of
    /// <see cref="TableColumns"/> 16-bit values, two in each word with the first in the low half.
    /// </summary>
    internal uint[] Table
    {
        get
        {
            if (_table is { } made) return made;
            var table = new uint[TableWords];
            for (var row = 0; row < TableRows; row++)
            for (var column = 0; column < TableColumns; column++)
            {
                var value = (uint)MathF.Round(Math.Clamp(Candela(row, column * (360f / TableColumns)) / MaxCandela, 0, 1) * ushort.MaxValue);
                var index = row * TableColumns + column;
                table[index >> 1] |= value << ((index & 1) * 16);
            }
            return _table = table;
        }
    }

    /// <summary>Share of <see cref="MaxCandela"/> along <paramref name="direction"/> as the shaders work it out from <see cref="Table"/>.</summary>
    internal float Relative(Vector3 direction, Vector3 forward, Vector3 axis)
    {
        var up = Vector3.Cross(axis, forward);
        var planar = new Vector2(Vector3.Dot(direction, axis), Vector3.Dot(direction, up));
        var around = planar.Length();
        var row = MathF.Atan2(around, Vector3.Dot(direction, forward)) * (180 / MathF.PI);
        var turn = around > 1e-6f ? MathF.Atan2(planar.Y, planar.X) / MathF.Tau : 0;
        var column = (turn - MathF.Floor(turn)) * TableColumns;
        int top = Math.Min((int)row, TableRows - 2), left = Math.Min((int)column, TableColumns - 1);
        var right = (left + 1) % TableColumns;
        float across = column - left, down = row - top;
        return float.Lerp(float.Lerp(Texel(top, left), Texel(top, right), across),
            float.Lerp(Texel(top + 1, left), Texel(top + 1, right), across), down);

        float Texel(int y, int x)
        {
            var index = y * TableColumns + x;
            return ((Table[index >> 1] >> ((index & 1) * 16)) & 0xffff) / (float)ushort.MaxValue;
        }
    }

    private float Sample(int plane, int nextPlane, float between, float vertical)
    {
        var (low, high, down) = Find(_vertical, vertical);
        return float.Lerp(Along(plane), Along(nextPlane), between);

        float Along(int index)
        {
            var start = index * _vertical.Length;
            return float.Lerp(_candela[start + low], _candela[start + high], down);
        }
    }

    private static (int Low, int High, float Between) Find(float[] angles, float angle)
    {
        var index = Array.BinarySearch(angles, angle);
        if (index >= 0) return (index, index, 0);
        index = ~index;
        if (index == 0) return (0, 0, 0);
        if (index == angles.Length) return (index - 1, index - 1, 0);
        return (index - 1, index, (angle - angles[index - 1]) / (angles[index] - angles[index - 1]));
    }

    private static void CheckAngles(float[] angles, string name)
    {
        if (angles.Length is 0 or > MaxAngles) throw new InvalidDataException($"The file has {angles.Length} {name} angles; expected 1 to {MaxAngles}.");
        for (var i = 0; i < angles.Length; i++)
            if (!float.IsFinite(angles[i]) || i > 0 && angles[i] <= angles[i - 1])
                throw new InvalidDataException($"The {name} angles must increase.");
    }

    private void CheckLayout()
    {
        var (first, last) = (_horizontal[0], _horizontal[^1]);
        if (Type != PhotometricType.C)
        {
            if (_vertical[0] < -90 || _vertical[^1] > 90 || first < -180 || last > 180)
                throw new InvalidDataException($"The angles are outside the range of a type {Type} file.");
            return;
        }
        if (_vertical[0] < 0 || _vertical[^1] > 180) throw new InvalidDataException("Vertical angles must lie between 0 and 180 degrees.");
        if (first < 0 || last > 360) throw new InvalidDataException("Horizontal angles must lie between 0 and 360 degrees.");
        if (_horizontal.Length > 1 && last <= 180 && (first != 0 || last is not (90 or 180)))
            throw new InvalidDataException($"Horizontal angles run from {first:0.##} to {last:0.##} degrees; expected 0 alone, 0 to 90, 0 to 180, 90 to 270 or 0 to 360.");
    }

    private float Integrate()
    {
        var sum = 0.0;
        for (var row = 0; row < 180; row++)
        {
            var ring = 0.0;
            for (var column = 0; column < TableColumns; column++) ring += Candela(row + 0.5f, column * (360f / TableColumns));
            sum += ring / TableColumns * Math.Tau * (Math.Cos(row * Math.PI / 180) - Math.Cos((row + 1) * Math.PI / 180));
        }
        return (float)sum;
    }

    private float AngleAbove(float share)
    {
        for (var vertical = 180f; vertical > 0; vertical -= 0.5f)
        for (var column = 0; column < TableColumns; column++)
            if (Candela(vertical, column * (360f / TableColumns)) >= MaxCandela * share) return Math.Min(360, vertical * 2);
        return 0;
    }

    /// <summary>The numbers after the TILT line. The standard lets them break across lines anywhere.</summary>
    private struct NumberReader(string text, int position)
    {
        private int _position = position;

        public float Next(string what)
        {
            while (_position < text.Length && IsSeparator(text[_position])) _position++;
            var start = _position;
            while (_position < text.Length && !IsSeparator(text[_position])) _position++;
            if (start == _position) throw new InvalidDataException($"The photometric file ends before its {what}.");
            var word = text.AsSpan(start, _position - start);
            return float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value
                : throw new InvalidDataException($"Expected a number for the {what}, found '{word[..Math.Min(word.Length, 24)]}'.");
        }

        public int Count(string what, int least)
        {
            var value = Next($"number of {what}");
            return value == MathF.Floor(value) && value >= least && value <= MaxAngles ? (int)value
                : throw new InvalidDataException($"The file gives {value:0.##} {what}; expected {least} to {MaxAngles}.");
        }

        private static bool IsSeparator(char c) => char.IsWhiteSpace(c) || c is ',' or '\0' or '\u001a';
    }
}
