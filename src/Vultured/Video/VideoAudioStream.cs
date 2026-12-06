using Silk.NET.OpenAL;

namespace Vultured;

/// <summary>OpenAL streaming voice on the game thread. PCM and timestamps arrive from the decoder.</summary>
internal sealed unsafe class VideoAudioStream : IDisposable
{
    private readonly AL _al;
    private readonly uint _source;
    private readonly uint[] _buffers = new uint[4];
    private readonly Queue<uint> _free = new(4);
    private readonly Queue<VideoAudioFrame> _queued = new(4);

    internal VideoAudioStream(AudioDevice device)
    {
        _al = device.Al!;
        _source = _al.GenSource();
        for (int i = 0; i < _buffers.Length; i++)
        {
            _buffers[i] = _al.GenBuffer();
            _free.Enqueue(_buffers[i]);
        }
        _al.SetSourceProperty(_source, SourceBoolean.SourceRelative, true);
        _al.SetSourceProperty(_source, SourceFloat.RolloffFactor, 0);
        if (!device.Check("create video voice"))
        {
            Dispose();
            throw new InvalidOperationException("OpenAL could not create a video voice.");
        }
    }

    internal bool Empty => _queued.Count == 0;
    internal double? LastPlayed { get; private set; }

    internal void Pause() => _al.SourcePause(_source);

    internal double? Update(VideoDecodeQueue<VideoAudioFrame> decoder, double position, float rate, float volume)
    {
        // Read state before removing buffers, then derive the clock from the new queue head.
        _al.GetSourceProperty(_source, GetSourceInteger.SourceState, out int stateValue);
        var state = (SourceState)stateValue;
        _al.GetSourceProperty(_source, GetSourceInteger.BuffersProcessed, out int processed);
        while (processed-- > 0 && _queued.TryDequeue(out var done))
        {
            uint buffer;
            _al.SourceUnqueueBuffers(_source, 1, &buffer);
            _free.Enqueue(buffer);
            LastPlayed = done.End;
        }

        while (_free.Count > 0 && decoder.Take() is { } frame)
        {
            uint buffer = _free.Dequeue();
            fixed (short* samples = frame.Samples)
                _al.BufferData(buffer, BufferFormat.Stereo16, samples, checked(frame.Frames * 4), VideoAudioFrame.SampleRate);
            _al.SourceQueueBuffers(_source, 1, &buffer);
            _queued.Enqueue(frame);
        }

        if (!_queued.TryPeek(out var first)) return LastPlayed;
        _al.SetSourceProperty(_source, SourceFloat.Pitch, rate);
        _al.SetSourceProperty(_source, SourceFloat.Gain, volume);
        if (state != SourceState.Playing)
        {
            if (!VideoTiming.IsDue(first.Pts, position)) return null;
            _al.SourcePlay(_source);
        }

        _al.GetSourceProperty(_source, SourceFloat.SecOffset, out float seconds);
        // The offset is measured in queued PCM, so map it back to the PTS of the containing block.
        foreach (var frame in _queued)
        {
            var duration = (double)frame.Frames / VideoAudioFrame.SampleRate;
            if (seconds < duration) return frame.Pts + seconds;
            seconds -= (float)duration;
        }
        return _queued.Last().End;
    }

    internal void Reset()
    {
        if (_queued.Count != 0)
        {
            // Detaching with AL_BUFFER=0 also handles queues that never started playing.
            _al.SourceStop(_source);
            _al.SetSourceProperty(_source, SourceInteger.Buffer, 0);
            _queued.Clear();
            _free.Clear();
            foreach (var buffer in _buffers) _free.Enqueue(buffer);
        }
        LastPlayed = null;
    }

    public void Dispose()
    {
        if (_source != 0) _al.DeleteSource(_source);
        foreach (var buffer in _buffers)
            if (buffer != 0) _al.DeleteBuffer(buffer);
    }
}
