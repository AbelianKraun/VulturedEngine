using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Vultured.Editor;

/// <summary>
/// The web export's game.pack as gzip parts and a manifest. The page downloads the parts over a few connections, retries
/// and resumes each one on its own, checks it against its SHA-256 and inflates it into one pack, so a slow or flaky host
/// loses at most the bytes in flight and any static host can serve the export without content negotiation.
/// </summary>
internal static class WebPack
{
    public const string Manifest = "game.pack.json";
    public const int PartLength = 16 << 20;

    /// <param name="File">Name of the part next to the manifest.</param>
    /// <param name="Size">Bytes of the gzip file the page downloads.</param>
    /// <param name="Length">Pack bytes it inflates to.</param>
    /// <param name="Sha256">Lowercase hex SHA-256 of the gzip file.</param>
    internal sealed record Part(string File, long Size, int Length, string Sha256);

    /// <param name="Size">Bytes of the whole pack.</param>
    internal sealed record Index(long Size, Part[] Parts);

    /// <summary>Replaces <paramref name="pack"/> with its parts, each at most <paramref name="partLength"/> pack bytes, and the manifest.</summary>
    public static Index Split(string pack, CancellationToken token, int partLength = PartLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(partLength);
        var folder = Path.GetDirectoryName(Path.GetFullPath(pack))!;
        Index index;
        using (var source = File.OpenHandle(pack))
        {
            var size = RandomAccess.GetLength(source);
            var parts = new Part[(int)((size + partLength - 1) / partLength)];
            Parallel.For(0, parts.Length, new ParallelOptions { CancellationToken = token }, i =>
            {
                var offset = (long)i * partLength;
                var slice = new byte[Math.Min(partLength, size - offset)];
                for (var read = 0; read < slice.Length;)
                    read += RandomAccess.Read(source, slice.AsSpan(read), offset + read);
                using var compressed = new MemoryStream();
                using (var gzip = new GZipStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
                    gzip.Write(slice);
                var bytes = compressed.ToArray();
                var name = $"{Path.GetFileName(pack)}.{i:D3}";
                File.WriteAllBytes(Path.Combine(folder, name), bytes);
                parts[i] = new Part(name, bytes.Length, slice.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            });
            index = new Index(size, parts);
        }
        File.WriteAllText(Path.Combine(folder, Manifest), JsonSerializer.Serialize(index, Workspace.Json));
        File.Delete(pack);
        return index;
    }
}
