using System.IO.Compression;

namespace Vultured.Player;

/// <summary>A ZIP central directory indexes stored entries. Reads keep independent entry positions.</summary>
internal sealed class AssetPack : IDisposable
{
    private readonly ZipArchive _archive;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public AssetPack(string file) : this(ZipFile.OpenRead(file)) { }

    public AssetPack(Stream stream) : this(new ZipArchive(stream, ZipArchiveMode.Read)) { }

    private AssetPack(ZipArchive archive)
    {
        _archive = archive;
        try
        {
            foreach (var entry in _archive.Entries)
                if (!_entries.TryAdd(entry.FullName, entry))
                    throw new InvalidDataException($"Duplicate pack entry '{entry.FullName}'.");
        }
        catch
        {
            _archive.Dispose();
            throw;
        }
    }

    public bool Contains(string key) => _entries.ContainsKey(key);

    public Stream Open(string key)
    {
        if (!_entries.TryGetValue(key, out var entry)) throw new FileNotFoundException($"Pack entry '{key}' does not exist.");
        lock (_gate) return new EntryStream(entry.Open(), _gate);
    }

    public void Dispose()
    {
        lock (_gate) _archive.Dispose();
    }

    public static void Write(string file, IEnumerable<KeyValuePair<string, string>> entries, CancellationToken token)
    {
        using var archive = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (key, source) in entries.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var entry = archive.CreateEntry(key, CompressionLevel.NoCompression);
            entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var input = File.OpenRead(source);
            using var output = entry.Open();
            input.CopyTo(output);
        }
    }

    private sealed class EntryStream(Stream data, object gate) : Stream
    {
        public override bool CanRead => data.CanRead;
        public override bool CanSeek => data.CanSeek;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position
        {
            get { lock (gate) return data.Position; }
            set { lock (gate) data.Position = value; }
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            lock (gate) return data.Read(buffer);
        }
        public override long Seek(long offset, SeekOrigin origin)
        {
            lock (gate) return data.Seek(offset, origin);
        }
        public override void Flush() => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                lock (gate) data.Dispose();
            base.Dispose(disposing);
        }
    }
}
