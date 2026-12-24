using System.Buffers.Binary;
using Vultured;

namespace Vultured.Tests;

public class PipelineCacheFileTests
{
    private static readonly byte[] Uuid = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();

    private static byte[] Payload(uint vendor = 0x10DE, uint device = 0x2684, int extra = 64)
    {
        var data = new byte[32 + extra];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 32);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), vendor);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), device);
        Uuid.CopyTo(data, 16);
        for (var i = 32; i < data.Length; i++) data[i] = (byte)i;
        return data;
    }

    [Fact]
    public void RoundTrip_ReturnsThePayload()
    {
        var payload = Payload();
        var file = PipelineCacheFile.Wrap(payload);
        Assert.Equal(payload, PipelineCacheFile.TryUnwrap(file, 0x10DE, 0x2684, Uuid));
    }

    [Fact]
    public void CorruptedByte_IsRejected()
    {
        var file = PipelineCacheFile.Wrap(Payload());
        file[^1] ^= 0xFF;
        Assert.Null(PipelineCacheFile.TryUnwrap(file, 0x10DE, 0x2684, Uuid));
    }

    [Fact]
    public void Truncated_IsRejected()
    {
        var file = PipelineCacheFile.Wrap(Payload());
        Assert.Null(PipelineCacheFile.TryUnwrap(file.AsSpan(0, file.Length - 10), 0x10DE, 0x2684, Uuid));
        Assert.Null(PipelineCacheFile.TryUnwrap([], 0x10DE, 0x2684, Uuid));
    }

    [Fact]
    public void OtherDevice_IsRejected()
    {
        var file = PipelineCacheFile.Wrap(Payload());
        Assert.Null(PipelineCacheFile.TryUnwrap(file, 0x1002, 0x2684, Uuid));
        Assert.Null(PipelineCacheFile.TryUnwrap(file, 0x10DE, 0x1111, Uuid));
        Assert.Null(PipelineCacheFile.TryUnwrap(file, 0x10DE, 0x2684, new byte[16]));
    }

    [Fact]
    public void Save_ReplacesTheFileAtomically()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vultured-pcf-" + Guid.NewGuid());
        var path = Path.Combine(dir, "sub", "cache.bin");
        try
        {
            PipelineCacheFile.Save(path, Payload(extra: 8));
            PipelineCacheFile.Save(path, Payload(extra: 16));
            Assert.Equal(Payload(extra: 16), PipelineCacheFile.TryUnwrap(File.ReadAllBytes(path), 0x10DE, 0x2684, Uuid));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));

            // What a run left that was stopped while it wrote goes, and what one writes now stays.
            foreach (var (id, age) in new[] { (1, 3), (2, 0) })
            {
                File.WriteAllBytes($"{path}.{id}.tmp", [0]);
                File.SetLastWriteTimeUtc($"{path}.{id}.tmp", DateTime.UtcNow.AddHours(-age));
            }
            PipelineCacheFile.Save(path, Payload(extra: 16));
            Assert.Equal(["cache.bin", "cache.bin.2.tmp"], Directory.GetFiles(Path.GetDirectoryName(path)!).Select(Path.GetFileName).Order());
        }
        finally { Directory.Delete(dir, true); }
    }
}
