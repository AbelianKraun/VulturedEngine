namespace Vultured;

/// <summary>
/// The joined shapes of Arabic letters, taken from the presentation forms of Unicode (U+FB50 to U+FEFC), which the fonts of
/// Windows, macOS and most free Arabic fonts have as characters. They cover Arabic, Persian and Urdu.
/// </summary>
internal static class ArabicJoining
{
    /// <summary>The shapes of a letter. One that only joins to the letter before it has no initial and medial shape.</summary>
    internal readonly record struct Forms(int Isolated, int Final, int Initial = 0, int Medial = 0)
    {
        public bool JoinsNext => Initial != 0;
    }

    internal const int Lam = 0x0644, Tatweel = 0x0640, ZeroWidthJoiner = 0x200D;

    private static readonly Dictionary<int, Forms> Letters = Create();

    internal static bool TryGet(int codePoint, out Forms forms) => Letters.TryGetValue(codePoint, out forms);

    /// <summary>The single shape of lam and the alef after it, which every Arabic text writes as one.</summary>
    internal static bool TryLamAlef(int alef, out Forms forms)
    {
        var first = alef switch { 0x0622 => 0xFEF5, 0x0623 => 0xFEF7, 0x0625 => 0xFEF9, 0x0627 => 0xFEFB, _ => 0 };
        forms = new(first, first + 1);
        return first != 0;
    }

    private static Dictionary<int, Forms> Create()
    {
        var letters = new Dictionary<int, Forms>();
        // Forms-B lists the letters of Arabic in order, each with its two or four shapes.
        var next = 0xFE81;
        foreach (var (first, last) in new[] { (0x0622, 0x063A), (0x0641, 0x064A) })
            for (var letter = first; letter <= last; letter++)
            {
                var joins = letter is not (0x0622 or 0x0623 or 0x0624 or 0x0625 or 0x0627 or 0x0629 or 0x062F or 0x0630 or 0x0631 or 0x0632 or 0x0648 or 0x0649);
                letters.Add(letter, joins ? Four(next) : Two(next));
                next += joins ? 4 : 2;
            }
        letters[0x0649] = new(0xFEEF, 0xFEF0, 0xFBE8, 0xFBE9);

        // Forms-A has the letters that other languages add.
        foreach (var (letter, shape) in new[]
        {
            (0x0679, 0xFB66), (0x067A, 0xFB5E), (0x067B, 0xFB52), (0x067E, 0xFB56), (0x067F, 0xFB62), (0x0680, 0xFB5A), (0x0683, 0xFB76),
            (0x0684, 0xFB72), (0x0686, 0xFB7A), (0x0687, 0xFB7E), (0x06A4, 0xFB6A), (0x06A6, 0xFB6E), (0x06A9, 0xFB8E), (0x06AD, 0xFBD3),
            (0x06AF, 0xFB92), (0x06B1, 0xFB9A), (0x06B3, 0xFB96), (0x06BB, 0xFBA0), (0x06BE, 0xFBAA), (0x06C1, 0xFBA6), (0x06CC, 0xFBFC), (0x06D0, 0xFBE4),
        }) letters.Add(letter, Four(shape));
        foreach (var (letter, shape) in new[]
        {
            (0x0671, 0xFB50), (0x0688, 0xFB88), (0x068C, 0xFB84), (0x068D, 0xFB82), (0x068E, 0xFB86), (0x0691, 0xFB8C), (0x0698, 0xFB8A),
            (0x06BA, 0xFB9E), (0x06C0, 0xFBA4), (0x06C5, 0xFBE0), (0x06C6, 0xFBD9), (0x06C7, 0xFBD7), (0x06C8, 0xFBDB), (0x06C9, 0xFBE2),
            (0x06CB, 0xFBDE), (0x06D2, 0xFBAE), (0x06D3, 0xFBB0),
        }) letters.Add(letter, Two(shape));
        return letters;

        static Forms Two(int first) => new(first, first + 1);
        static Forms Four(int first) => new(first, first + 1, first + 2, first + 3);
    }
}
