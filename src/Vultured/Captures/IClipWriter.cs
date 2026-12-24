using System.Buffers.Binary;
using System.IO.Compression;

namespace Vultured;

/// <summary>Where the frames of a clip go. The recorder's thread uses it.</summary>
internal interface IClipWriter : IDisposable
{
    string Name { get; }
    /// <param name="rgba">Tightly packed rows, the top one first.</param>
    /// <param name="index">When it shows, in frames of the clip's rate. It grows from call to call.</param>
    void Video(ReadOnlySpan<byte> rgba, long index);
    void Audio(float[] stereo);
    /// <summary>Fills a gap in the sound.</summary>
    /// <param name="samples">Length per channel.</param>
    void Silence(long samples) => Fill(this, samples);

    static void Fill(IClipWriter writer, long samples)
    {
        for (var block = new float[AudioRenderer.SampleRate * 2]; samples > 0; samples -= block.Length / 2)
            writer.Audio(samples * 2 < block.Length ? new float[samples * 2] : block);
    }
    /// <summary>Completes a recording and returns its path and size in bytes.</summary>
    (string Path, long Bytes) Finish();
}

/// <summary>Writes an encoded video file while it is recorded.</summary>
internal sealed class ClipFileWriter : IClipWriter
{
    private readonly ClipEncoder _encoder;
    private readonly ClipFile _file;
    private readonly string _path;

    public ClipFileWriter(ClipSettings settings, int width, int height, string directory, string name)
    {
        ClipFile? file = null;
        _encoder = new(settings.Format, width, height, settings.FrameRate, settings.BitsPerSecond(width, height), settings.Audio, packet => file!.Write(packet));
        try
        {
            _path = CaptureFiles.Free(directory, name, "." + _encoder.Container);
            _file = file = _encoder.Create(_path);
        }
        catch
        {
            _encoder.Dispose();
            throw;
        }
    }

    public string Name => _encoder.Name;
    public void Video(ReadOnlySpan<byte> rgba, long index) => _encoder.Video(rgba, index);
    public void Audio(float[] stereo) => _encoder.Audio(stereo);

    public (string Path, long Bytes) Finish()
    {
        _encoder.Finish();
        return (_path, _file.Finish());
    }

    public void Dispose()
    {
        _file.Dispose();
        _encoder.Dispose();
    }
}

/// <summary>Holds the last seconds of encoded video in memory.</summary>
internal sealed class ClipKeeper : IClipWriter
{
    private readonly ClipEncoder _encoder;
    private readonly double _seconds;
    private readonly Queue<ClipPacket> _packets = [];
    private double _end;

    public ClipKeeper(ClipSettings settings, int width, int height, double seconds)
    {
        _seconds = seconds;
        _encoder = new(settings.Format, width, height, settings.FrameRate, settings.BitsPerSecond(width, height), settings.Audio, Keep);
    }

    public string Name => _encoder.Name;
    public void Video(ReadOnlySpan<byte> rgba, long index) => _encoder.Video(rgba, index);
    public void Audio(float[] stereo) => _encoder.Audio(stereo);

    public void Silence(long samples)
    {
        // Of a long gap only the end can still be saved.
        var kept = (long)((_seconds + 2) * AudioRenderer.SampleRate);
        if (samples > kept) samples -= _encoder.SkipSound(samples - kept);
        IClipWriter.Fill(this, samples);
    }

    private void Keep(ClipPacket packet)
    {
        _packets.Enqueue(packet);
        if (packet.Audio) return;
        _end = _encoder.Seconds(packet) + 1.0 / _encoder.FrameRate;
        if (!packet.Key) return;
        // A file starts at a key frame, so what goes ends where the last key frame before the wanted seconds begins.
        var start = 0.0;
        var found = false;
        foreach (var kept in _packets)
            if (!kept.Audio && kept.Key && _encoder.Seconds(kept) <= _end - _seconds) (start, found) = (_encoder.Seconds(kept), true);
        while (found && _packets.TryPeek(out var first) && _encoder.Seconds(first) < start) _packets.Dequeue();
    }

    /// <summary>Writes what it holds to a file and goes on.</summary>
    public (string Path, long Bytes, double Seconds, int Frames) Save(string directory, string name)
    {
        var started = false;
        double start = 0;
        var frames = 0;
        var path = CaptureFiles.Free(directory, name, "." + _encoder.Container);
        using var file = _encoder.Create(path);
        // The last key frame at which the wanted seconds still fit, or the first there is.
        foreach (var packet in _packets)
            if (packet is { Audio: false, Key: true } && (!started || _encoder.Seconds(packet) <= _end - _seconds + 1e-6)) (start, started) = (_encoder.Seconds(packet), true);
        if (!started) throw new InvalidOperationException("Nothing has been recorded yet.");
        foreach (var packet in _packets)
        {
            if (_encoder.Seconds(packet) < start - 1e-6) continue;
            if (!packet.Audio) frames++;
            file.Write(packet, start);
        }
        return (path, file.Finish(), _end - start, frames);
    }

    public (string Path, long Bytes) Finish() => throw new NotSupportedException();
    public void Dispose() => _encoder.Dispose();
}

/// <summary>Writes a PNG per frame and the sound as a WAV file, for a computer without a video encoder.</summary>
internal sealed class ClipImageWriter(int width, int height, string directory, string name, bool audio) : IClipWriter
{
    private readonly string _folder = CaptureFiles.Free(directory, name, "");
    private readonly List<Task> _writing = [];
    private readonly SemaphoreSlim _room = new(Math.Clamp(Environment.ProcessorCount / 2, 1, 8));
    private FileStream? _sound;
    private int _frames;

    public string Name => "png";

    public void Video(ReadOnlySpan<byte> rgba, long index)
    {
        Directory.CreateDirectory(_folder);
        var pixels = rgba.ToArray();
        var path = Path.Combine(_folder, $"frame-{++_frames:D5}.png");
        // Several frames compress side by side; the recorder drops frames when even that is too slow.
        _room.Wait();
        _writing.RemoveAll(static task => task.IsCompletedSuccessfully);
        _writing.Add(Task.Run(() =>
        {
            try { PngEncoder.Save(path, width, height, pixels, CompressionLevel.Fastest); }
            finally { _room.Release(); }
        }));
    }

    public void Audio(float[] stereo)
    {
        if (!audio || stereo.Length == 0) return;
        if (_sound is null)
        {
            Directory.CreateDirectory(_folder);
            _sound = File.Create(Path.Combine(_folder, "audio.wav"));
            _sound.Write(new byte[44]);
        }
        var bytes = new byte[stereo.Length * 2];
        for (var index = 0; index < stereo.Length; index++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(index * 2), (short)(Math.Clamp(stereo[index], -1, 1) * short.MaxValue));
        _sound.Write(bytes);
    }

    public (string Path, long Bytes) Finish()
    {
        Task.WaitAll([.. _writing]);
        if (_sound is { } sound)
        {
            var length = (int)Math.Min(int.MaxValue, sound.Length - 44);
            var header = new byte[44];
            "RIFF"u8.CopyTo(header);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), length + 36);
            "WAVEfmt "u8.CopyTo(header.AsSpan(8));
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 16);
            BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(20), 1);
            BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(22), 2);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), AudioRenderer.SampleRate);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), AudioRenderer.SampleRate * 4);
            BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(32), 4);
            BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(34), 16);
            "data"u8.CopyTo(header.AsSpan(36));
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(40), length);
            sound.Position = 0;
            sound.Write(header);
            sound.Dispose();
        }
        return (_folder, Directory.EnumerateFiles(_folder).Sum(file => new FileInfo(file).Length));
    }

    public void Dispose()
    {
        _sound?.Dispose();
        try { Task.WaitAll([.. _writing]); }
        catch (AggregateException) { }
        _room.Dispose();
    }
}
