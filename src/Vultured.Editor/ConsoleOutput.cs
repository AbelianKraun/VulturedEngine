using System.Text;

namespace Vultured.Editor;

internal static class ConsoleOutput
{
    /// <summary>Without a byte order mark, which a program that reads the output would take for text.</summary>
    public static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Writes UTF-8 to whoever captures the output. A console keeps its own code page.</summary>
    public static void UseUtf8()
    {
        if (Console.IsOutputRedirected) Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush = true });
        if (Console.IsErrorRedirected) Console.SetError(new StreamWriter(Console.OpenStandardError(), Utf8) { AutoFlush = true });
    }
}
