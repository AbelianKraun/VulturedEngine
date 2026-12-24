namespace Vultured;

/// <summary>Collects what the mixer gives out, for a clip. The mixer's thread writes and the encoder's thread reads.</summary>
internal sealed class AudioTap
{
    // The encoder reads many times a second; whoever falls ten seconds behind loses sound instead of memory.
    private const int Most = AudioRenderer.SampleRate * 2 * 10;
    private readonly Lock _lock = new();
    private float[] _samples = new float[AudioRenderer.SampleRate / 2];
    private int _count;

    public void Write(ReadOnlySpan<float> stereo)
    {
        lock (_lock)
        {
            if (_count + stereo.Length > Most) return;
            if (_count + stereo.Length > _samples.Length) Array.Resize(ref _samples, Math.Max(_samples.Length * 2, _count + stereo.Length));
            stereo.CopyTo(_samples.AsSpan(_count));
            _count += stereo.Length;
        }
    }

    /// <summary>Takes everything written since the last call.</summary>
    public float[] Read()
    {
        lock (_lock)
        {
            if (_count == 0) return [];
            var read = _samples.AsSpan(0, _count).ToArray();
            _count = 0;
            return read;
        }
    }
}
