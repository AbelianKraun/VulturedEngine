using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Vultured.Editor;

namespace Vultured.Tests;

public sealed class WebPackTests
{
    [Fact]
    public void WebExportReplacesThePackWithGzipPartsTheManifestDescribes()
    {
        var folder = Directory.CreateTempSubdirectory("vultured-web-pack-");
        try
        {
            // Half noise, half a repeating pattern: the parts must reassemble both, and the pattern must shrink.
            var original = new byte[25_000];
            new Random(7).NextBytes(original.AsSpan(0, 12_500));
            for (var i = 12_500; i < original.Length; i++) original[i] = (byte)(i % 13);
            var pack = Path.Combine(folder.FullName, "game.pack");
            File.WriteAllBytes(pack, original);

            WebPack.Split(pack, default, partLength: 10_000);

            Assert.False(File.Exists(pack));
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder.FullName, "game.pack.json")));
            Assert.Equal(original.Length, manifest.RootElement.GetProperty("size").GetInt64());
            var parts = manifest.RootElement.GetProperty("parts").EnumerateArray().ToArray();
            Assert.Equal(["game.pack.000", "game.pack.001", "game.pack.002"], parts.Select(part => part.GetProperty("file").GetString()));
            Assert.Equal([10_000, 10_000, 5_000], parts.Select(part => part.GetProperty("length").GetInt32()));

            using var assembled = new MemoryStream();
            foreach (var part in parts)
            {
                var bytes = File.ReadAllBytes(Path.Combine(folder.FullName, part.GetProperty("file").GetString()!));
                Assert.Equal(bytes.Length, part.GetProperty("size").GetInt64());
                Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), part.GetProperty("sha256").GetString());
                using var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
                gzip.CopyTo(assembled);
            }
            Assert.Equal(original, assembled.ToArray());
            Assert.True(parts[2].GetProperty("size").GetInt64() < 1_000, "The repeating tail compresses.");
        }
        finally { folder.Delete(recursive: true); }
    }
}
