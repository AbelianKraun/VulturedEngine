using System.Text.RegularExpressions;

namespace Vultured.Editor;

/// <summary>A place in a source file that a compiler message, shader message or stack frame names.</summary>
internal readonly partial record struct SourceLink(string File, int Line, int Column = 0)
{
    /// <summary>The first absolute path with a line in <paramref name="text"/>, in the format of C#, GLSL or a stack trace.</summary>
    public static SourceLink? Find(string text)
    {
        var match = Place().Match(text);
        if (!match.Success || !int.TryParse(match.Groups["line"].Value, out var line)) return null;
        return new(match.Groups["file"].Value, line, int.TryParse(match.Groups["column"].Value, out var column) ? column : 0);
    }

    // C:\Game\Assets\Door.cs(12,5)   C:\Game\Assets\Door.cs:line 12   C:\Game\Assets\glow.glsl:12:
    [GeneratedRegex(@"(?<![\w.\\/])(?<file>(?:[A-Za-z]:[\\/]|/)[^:*?""<>|\r\n]*?\.\w+)(?:\((?<line>\d+)(?:,(?<column>\d+))?[\d,]*\)|:line (?<line>\d+)|:(?<line>\d+):)", RegexOptions.CultureInvariant)]
    private static partial Regex Place();
}
