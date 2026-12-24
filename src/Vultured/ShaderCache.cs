using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Silk.NET.Shaderc;

namespace Vultured;

/// <summary>
/// Compiled custom shaders by the hash of what the compiler reads, so text that did not change is not compiled again.
/// An exported game finds them in its package; the editor and Play keep them on disk with the project's other caches.
/// </summary>
internal static class ShaderCache
{
    /// <summary>Change it with the Silk.NET.Shaderc package or the options of <see cref="ShaderCompiler.CompileSource"/>.</summary>
    private const string Compiler = "shaderc 2.23.0, vulkan 1.0";
    private const uint SpirvMagic = 0x07230203;

    /// <summary>Reads a shader the export cooked, by its key.</summary>
    public static Func<string, byte[]?>? Packed { get; set; }
    /// <summary>Folder the compiled shaders are kept in; null keeps none.</summary>
    public static string? Directory { get; set; }

    public static string Key(string glsl, ShaderKind kind) =>
        Convert.ToHexStringLower(SHA256.HashData(Input(glsl, kind)));

    /// <summary>What the compiler reads, for a cache that hashes its input itself.</summary>
    internal static byte[] Input(string glsl, ShaderKind kind) => Encoding.UTF8.GetBytes($"{Compiler}\n{kind}\n{glsl}");

    public static byte[]? Find(string key)
    {
        if (Packed?.Invoke(key) is { } packed) return packed;
        if (Directory is not { } folder) return null;
        try
        {
            var file = File.ReadAllBytes(PathOf(folder, key));
            return IsSpirv(file) ? file : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void Store(string key, byte[] spirv)
    {
        // Read once: another thread may open or close a project meanwhile.
        if (Directory is not { } folder) return;
        var path = PathOf(folder, key);
        var pending = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            System.IO.Directory.CreateDirectory(folder);
            File.WriteAllBytes(pending, spirv);
            File.Move(pending, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The shader works; the next run compiles it again.
            try { File.Delete(pending); }
            catch (Exception left) when (left is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static bool IsSpirv(ReadOnlySpan<byte> file) =>
        file.Length >= 20 && file.Length % 4 == 0 && BinaryPrimitives.ReadUInt32LittleEndian(file) == SpirvMagic;

    private static string PathOf(string folder, string key) => Path.Combine(folder, key + ".spv");
}
