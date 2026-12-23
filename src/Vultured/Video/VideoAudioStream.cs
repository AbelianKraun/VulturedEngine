namespace Vultured;

/// <summary>The sound of a video: a voice in the mixer fed with the decoder's blocks and their timestamps, from the game thread.</summary>
internal sealed class VideoAudioStream : IAudioInput, IDisposable
{
    private const int Capacity = 4;

    private readonly AudioDevice _device;
    private readonly AudioVoice _voice;
    private readonly Queue<VideoAudioFrame> _queued = new(Capacity);
    private int _offset;

    internal VideoAudioStream(AudioDevice device)
    {
        _device = device;
        _voice = new(this);
        device.Renderer.Add(_voice);
    }

    internal string Bus { set => _voice.Bus = value; }

    internal bool Empty
    {
        get
        {
            lock (_device.Renderer.Sync) return _queued.Count == 0;
        }
    }

    internal double? LastPlayed { get; private set; }

    int IAudioInput.SampleRate => VideoAudioFrame.SampleRate;
    bool IAudioInput.Positioned => false;
    bool IAudioInput.Ended => false;
    void IAudioInput.Rewind() { }

    int IAudioInput.Read(Span<float> stereo, bool loop)
    {
        var frames = stereo.Length / 2;
        var written = 0;
        while (written < frames && _queued.TryPeek(out var block))
        {
            var count = Math.Min(frames - written, block.Frames - _offset);
            var samples = block.Samples.AsSpan(_offset * 2, count * 2);
            var output = stereo.Slice(written * 2, count * 2);
            for (var index = 0; index < samples.Length; index++) output[index] = samples[index] / 32768f;
            written += count;
            _offset += count;
            if (_offset < block.Frames) continue;
            LastPlayed = block.End;
            _queued.Dequeue();
            _offset = 0;
        }
        return written;
    }

    internal void Pause()
    {
        lock (_device.Renderer.Sync) _voice.Pause();
    }

    internal double? Update(VideoDecodeQueue<VideoAudioFrame> decoder, double position, float rate, float volume)
    {
        lock (_device.Renderer.Sync)
        {
            // The voice ran dry: the next block waits for its time again, as the first one did.
            if (_queued.Count == 0) _voice.Pause();
            while (_queued.Count < Capacity && decoder.Take() is { } block) _queued.Enqueue(block);
            if (!_queued.TryPeek(out var first)) return LastPlayed;
            _voice.Pitch = rate;
            _voice.Gain = volume;
            if (_voice.State != VoiceState.Playing)
            {
                if (_offset == 0 && !VideoTiming.IsDue(first.Pts, position)) return null;
                _voice.Play();
            }
            return first.Pts + (double)_offset / VideoAudioFrame.SampleRate;
        }
    }

    internal void Reset()
    {
        lock (_device.Renderer.Sync)
        {
            _voice.Stop();
            _voice.Flush();
            _queued.Clear();
            _offset = 0;
            LastPlayed = null;
        }
    }

    public void Dispose() => _device.Renderer.Remove(_voice);
}
