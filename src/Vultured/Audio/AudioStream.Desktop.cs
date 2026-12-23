namespace Vultured;

/// <summary>
/// A sound file that is decoded while it plays, half a second ahead, instead of being loaded whole: WAV, OGG, MP3, FLAC,
/// Opus or M4A. Open one with <c>App.OpenAudioStream</c> and give it to one <see cref="AudioSource"/>, or let
/// <see cref="MusicPlayer"/> do both.
/// </summary>
public sealed class AudioStream : IAudioInput, IDisposable
{
    private const double Ahead = 0.5;

    private readonly PcmInput? _memory;
    private readonly PcmData? _pcm;
    private readonly object _gate = new();
    private readonly Queue<VideoAudioFrame> _blocks = new();
    private double _queued;
    private VideoAudioFrame? _block;
    private int _offset;
    private double _duration;
    private double _target;
    private int _revision;
    private bool _drained, _disposed, _started, _loop;
    private double _loopStart, _loopEnd;

    internal AudioStream(string path)
    {
        new Thread(() => Decode(path)) { IsBackground = true, Name = "Vultured audio stream" }.Start();
    }

    /// <summary>Streams from samples in memory, as for a WAV that a build ships decoded.</summary>
    internal AudioStream(PcmData pcm)
    {
        _pcm = pcm;
        _memory = new(pcm);
        _duration = pcm.Duration;
    }

    /// <summary>Length in seconds. 0 until the file has been opened, which happens in the background.</summary>
    public double Duration
    {
        get
        {
            lock (_gate) return _duration;
        }
    }

    /// <summary>Where playback is in the file, in seconds.</summary>
    public double Position
    {
        get
        {
            lock (_gate)
                return _memory is not null ? _memory.Position
                    : _block is { } block ? block.Pts + (double)_offset / VideoAudioFrame.SampleRate : _target;
        }
    }

    /// <summary>Where a looping stream goes back to, in seconds. What lies before it plays once, as an intro.</summary>
    public double LoopStart { get => _loopStart; set => SetLoop(value, _loopEnd); }

    /// <summary>Where a looping stream turns back, in seconds. 0 is the end of the file.</summary>
    public double LoopEnd { get => _loopEnd; set => SetLoop(_loopStart, value); }

    /// <summary>Why the file does not play, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>Whether a source plays the stream from its position in the world, mixed down to mono.</summary>
    internal bool Positioned { get; set; }

    /// <summary>Whether reading waits for the decoder: when nobody listens in real time, a gap would only make the numbers vary.</summary>
    internal bool Waits { get; set; }

    int IAudioInput.SampleRate => _pcm?.SampleRate ?? VideoAudioFrame.SampleRate;
    bool IAudioInput.Positioned => Positioned;

    bool IAudioInput.Ended
    {
        get
        {
            lock (_gate) return _memory?.Ended ?? (_drained && _block is null && _blocks.Count == 0);
        }
    }

    private void SetLoop(double start, double end)
    {
        if (!double.IsFinite(start) || start < 0 || !double.IsFinite(end) || end < 0 || end > 0 && end <= start)
            throw new ArgumentException("Loop points are seconds from the start of the file, the end after the start.");
        lock (_gate)
        {
            if ((start, end) == (_loopStart, _loopEnd)) return;
            (_loopStart, _loopEnd) = (start, end);
            if (_loop) DecodeAgain();
        }
    }

    internal void SetLoop(bool loop)
    {
        lock (_gate)
        {
            if (loop == _loop) return;
            _loop = loop;
            DecodeAgain();
        }
    }

    // What was decoded ahead went by the old loop.
    private void DecodeAgain()
    {
        if (_memory is not null) return;
        _target = Position;
        Restart();
    }

    /// <summary>Goes on from <paramref name="seconds"/>.</summary>
    public void Seek(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        lock (_gate)
        {
            _memory?.Seek(seconds);
            _target = seconds;
            Restart();
        }
    }

    // A new stream already decodes from its start, or from where Seek put it.
    void IAudioInput.Rewind()
    {
        lock (_gate)
        {
            if (!_started)
            {
                _started = true;
                return;
            }
            _memory?.Rewind();
            _target = 0;
            Restart();
        }
    }

    private void Restart()
    {
        _blocks.Clear();
        _queued = 0;
        _block = null;
        _offset = 0;
        _drained = false;
        _revision++;
        Monitor.PulseAll(_gate);
    }

    int IAudioInput.Read(Span<float> stereo, bool loop)
    {
        lock (_gate)
        {
            var written = _memory is not null ? ReadMemory(stereo) : ReadBlocks(stereo);
            // The decoder gives each speaker its share of a mono file, and a clip in memory does not yet.
            if (Positioned || _pcm is { Channels: 1 })
            {
                var scale = _pcm is { Channels: 1 } ? Positioned ? 0.5f : AudioListener.Center * 0.5f : AudioListener.Center;
                for (var index = 0; index < written * 2; index += 2) stereo[index] = stereo[index + 1] = (stereo[index] + stereo[index + 1]) * scale;
            }
            return written;
        }
    }

    private int ReadMemory(Span<float> stereo)
    {
        if (!_loop) return _memory!.Read(stereo, false);
        var frames = stereo.Length / 2;
        var end = _loopEnd > 0 ? Math.Min(_loopEnd, _duration) : _duration;
        var start = Math.Min(_loopStart, end);
        var written = 0;
        while (written < frames)
        {
            var left = (int)Math.Round((end - _memory!.Position) * _pcm!.SampleRate);
            if (left <= 0)
            {
                if (end - start < 1e-3) break;
                _memory.Seek(start);
                continue;
            }
            var count = Math.Min(left, frames - written);
            var read = _memory.Read(stereo.Slice(written * 2, count * 2), false);
            if (read == 0) break;
            written += read;
        }
        return written;
    }

    private int ReadBlocks(Span<float> stereo)
    {
        var frames = stereo.Length / 2;
        var written = 0;
        while (written < frames)
        {
            if (_block is null)
            {
                while (Waits && _blocks.Count == 0 && !_drained && !_disposed) Monitor.Wait(_gate);
                if (!_blocks.TryDequeue(out _block)) break;
                _queued -= (double)_block.Frames / VideoAudioFrame.SampleRate;
                _offset = 0;
                Monitor.PulseAll(_gate);
            }
            var count = Math.Min(frames - written, _block.Frames - _offset);
            var samples = _block.Samples.AsSpan(_offset * 2, count * 2);
            var output = stereo.Slice(written * 2, count * 2);
            for (var index = 0; index < samples.Length; index++) output[index] = samples[index] / 32768f;
            _offset += count;
            written += count;
            if (_offset < _block.Frames) continue;
            _target = _block.End;
            _block = null;
        }
        return written;
    }

    private void Decode(string path)
    {
        try
        {
            using var decoder = new VideoDecoder(path, audio: true);
            if (!decoder.HasStream) throw new InvalidDataException("the file has no sound");
            lock (_gate) _duration = decoder.Duration;
            var active = 0;
            var decoded = false;
            // Whether this pass began at the loop's start, and not at a place someone chose.
            var turned = false;
            while (true)
            {
                double target, start, end;
                bool loop;
                lock (_gate)
                {
                    while (!_disposed && active == _revision && (_drained || _queued >= Ahead)) Monitor.Wait(_gate);
                    if (_disposed) return;
                    if (active == _revision) target = -1;
                    else (target, active) = (_target, _revision);
                    (loop, start, end) = (_loop, _loopStart, _loopEnd);
                }
                if (target >= 0)
                {
                    decoder.Seek(target);
                    decoded = turned = false;
                }
                var block = decoder.ReadAudio();
                var turns = loop && (block is null || end > 0 && block.End >= end);
                if (turns)
                {
                    if (block is not null)
                    {
                        // Keep what comes before the loop point, to the sample.
                        var frames = (int)Math.Round((end - block.Pts) * VideoAudioFrame.SampleRate);
                        block = frames > 0 ? block with { Frames = frames } : null;
                    }
                    // A loop that holds no sound would turn for ever. A start behind the loop's end turns back into it once.
                    turns = decoded || block is not null || !turned;
                    if (turns) decoder.Seek(start);
                    (decoded, turned) = (false, true);
                }
                lock (_gate)
                {
                    if (active != _revision) continue;
                    if (block is not null)
                    {
                        _blocks.Enqueue(block);
                        _queued += (double)block.Frames / VideoAudioFrame.SampleRate;
                        decoded |= !turns;
                    }
                    else if (!turns) _drained = true;
                    Monitor.PulseAll(_gate);
                }
            }
        }
        catch (Exception error)
        {
            Log.Write(LogLevel.Warning, $"Audio stream '{Path.GetFileName(path)}': {error.Message}", new(LogTopic.Game));
            lock (_gate)
            {
                Error = error.Message;
                _drained = true;
                Monitor.PulseAll(_gate);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _blocks.Clear();
            Monitor.PulseAll(_gate);
        }
    }
}
