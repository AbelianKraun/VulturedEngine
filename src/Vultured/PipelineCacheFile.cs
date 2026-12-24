using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Vultured;

/// <summary>
/// On-disk form of a VkPipelineCache blob: a SHA-256 of the payload followed by the payload. The drivers check
/// the payload header themselves, but a truncated or bit-rotted blob that still has a plausible header must
/// never reach them, so the checksum and the header identity are verified here first.
/// </summary>
internal static class PipelineCacheFile
{
    /// <summary>
    /// A larger file starts over. Pipelines of shaders that changed since stay in it for good, and at some size reading and
    /// writing all of them takes longer than building the ones a game needs, which are a few megabytes.
    /// </summary>
    public const long MaxBytes = 64 << 20;
    /// <summary>A temporary file this old belongs to a run that was stopped while it wrote.</summary>
    private static readonly TimeSpan Abandoned = TimeSpan.FromHours(1);
    private const int HashSize = 32;
    /// <summary>VkPipelineCacheHeaderVersionOne: size, version, vendor, device, 16-byte UUID.</summary>
    private const int HeaderSize = 32;

    public static string DefaultPath => Path.Combine(
        Environment.GetEnvironmentVariable("VULTURED_LOCAL_APP_DATA")
            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vultured", "pipeline-cache.bin");

    public static byte[] Wrap(ReadOnlySpan<byte> payload)
    {
        var file = new byte[HashSize + payload.Length];
        SHA256.HashData(payload, file);
        payload.CopyTo(file.AsSpan(HashSize));
        return file;
    }

    /// <summary>Returns the payload when the checksum and the header match this device, otherwise null.</summary>
    public static byte[]? TryUnwrap(ReadOnlySpan<byte> file, uint vendorId, uint deviceId, ReadOnlySpan<byte> uuid)
    {
        if (file.Length < HashSize + HeaderSize) return null;
        var payload = file[HashSize..];
        Span<byte> hash = stackalloc byte[HashSize];
        SHA256.HashData(payload, hash);
        if (!hash.SequenceEqual(file[..HashSize])) return null;
        return HeaderMatches(payload, vendorId, deviceId, uuid) ? payload.ToArray() : null;
    }

    public static bool HeaderMatches(ReadOnlySpan<byte> payload, uint vendorId, uint deviceId, ReadOnlySpan<byte> uuid)
    {
        if (payload.Length < HeaderSize) return false;
        return BinaryPrimitives.ReadUInt32LittleEndian(payload) == HeaderSize
            && BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]) == 1
            && BinaryPrimitives.ReadUInt32LittleEndian(payload[8..]) == vendorId
            && BinaryPrimitives.ReadUInt32LittleEndian(payload[12..]) == deviceId
            && payload.Slice(16, 16).SequenceEqual(uuid);
    }

    public static void Save(string path, ReadOnlySpan<byte> payload)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Write beside the target and rename, so a crash or a concurrent run never leaves a half-written file.
        var temp = $"{path}.{Environment.ProcessId}.tmp";
        File.WriteAllBytes(temp, Wrap(payload));
        File.Move(temp, path, overwrite: true);
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".*.tmp"))
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > Abandoned) File.Delete(file);
    }
}
