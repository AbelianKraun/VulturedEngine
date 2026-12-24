namespace Vultured;

/// <summary>
/// The desktop mixer: it sums the voices into their buses, runs each bus's effects and gives out stereo blocks. The sound
/// card's thread calls it; tests call it directly and read the numbers.
/// </summary>
internal sealed class AudioRenderer(AudioMixer mixer)
{
    public const int SampleRate = 48000;
    private const int BlockFrames = 256;

    private readonly List<AudioVoice> _voices = [];
    private readonly float[] _scratchLeft = new float[BlockFrames], _scratchRight = new float[BlockFrames], _echo = new float[BlockFrames];
    private readonly Reverb _surroundings = new();
    private float _surroundingsMix;
    private float _decay = 1, _damping;

    public object Sync => mixer.Sync;

    /// <summary>The listener for the next blocks.</summary>
    public AudioListener Listener { get; set; } = new(default, System.Numerics.Vector3.UnitX);

    public int Voices
    {
        get
        {
            lock (Sync) return _voices.Count;
        }
    }

    public void Add(AudioVoice voice)
    {
        lock (Sync) _voices.Add(voice);
    }

    public void Remove(AudioVoice voice)
    {
        lock (Sync) _voices.Remove(voice);
    }

    /// <summary>Writes the next frames, interleaved.</summary>
    public void Render(Span<float> stereo)
    {
        lock (Sync)
        {
            for (var from = 0; from < stereo.Length; from += BlockFrames * 2)
                RenderBlock(stereo.Slice(from, Math.Min(BlockFrames * 2, stereo.Length - from)));
            foreach (var tap in _taps) tap.Write(stereo);
        }
    }

    private readonly List<AudioTap> _taps = [];

    /// <summary>Gives everything mixed from now on to a clip as well.</summary>
    public void AddTap(AudioTap tap)
    {
        lock (Sync) _taps.Add(tap);
    }

    public void RemoveTap(AudioTap tap)
    {
        lock (Sync) _taps.Remove(tap);
    }

    private void RenderBlock(Span<float> stereo)
    {
        var frames = stereo.Length / 2;
        var seconds = (float)frames / SampleRate;
        mixer.Advance(seconds);
        foreach (var bus in mixer.ChildrenFirst) StripOf(bus).Clear(frames);

        var echo = _echo.AsSpan(0, frames);
        echo.Clear();
        var echoes = false;
        var listener = Listener;
        foreach (var voice in _voices)
        {
            if (voice.State != VoiceState.Playing) continue;
            var bus = mixer.Route(voice.Bus);
            var strip = StripOf(bus);
            strip.Used = true;
            echoes |= voice.Mix(bus, listener, strip.Left.AsSpan(0, frames), strip.Right.AsSpan(0, frames), echo,
                _scratchLeft.AsSpan(0, frames), _scratchRight.AsSpan(0, frames));
        }

        foreach (var bus in mixer.ChildrenFirst)
        {
            var strip = StripOf(bus);
            if (bus.Parent is null) AddSurroundings(strip, echo, echoes, listener);
            strip.Process(bus, frames);
            if (bus.Parent is { } parent && strip.Used)
            {
                var above = StripOf(parent);
                above.Used = true;
                for (var index = 0; index < frames; index++)
                {
                    above.Left[index] += strip.Left[index];
                    above.Right[index] += strip.Right[index];
                }
            }
        }

        var master = StripOf(mixer.Master);
        for (var index = 0; index < frames; index++)
            (stereo[index * 2], stereo[index * 2 + 1]) = (master.Left[index], master.Right[index]);
    }

    private void AddSurroundings(Strip master, ReadOnlySpan<float> echo, bool echoes, in AudioListener listener)
    {
        // Outside every zone the last room rings out.
        if (listener.ReverbMix > 0) (_decay, _damping) = (listener.ReverbDecay, listener.ReverbDamping);
        var frames = echo.Length;
        _surroundings.Process(echo, !echoes, master.Left.AsSpan(0, frames), master.Right.AsSpan(0, frames), _decay, _damping, _surroundingsMix, listener.ReverbMix);
        _surroundingsMix = listener.ReverbMix;
        master.Used |= _surroundings.Tail > 0;
    }

    private static Strip StripOf(AudioBus bus) => (Strip)(bus.Backend ??= new Strip(bus));

    /// <summary>The samples and the effects of one bus.</summary>
    private sealed class Strip(AudioBus bus)
    {
        public readonly float[] Left = new float[BlockFrames], Right = new float[BlockFrames];
        private readonly float[] _mono = new float[BlockFrames];
        private Biquad _highPass = new(highPass: true), _lowPass = new(highPass: false);
        private Compressor _compressor;
        private Reverb? _reverb;
        private float _mix;
        private float _volume = bus.EffectiveVolume;

        /// <summary>Whether there is anything in the block besides silence.</summary>
        public bool Used { get; set; }

        public void Clear(int frames)
        {
            Used = false;
            Left.AsSpan(0, frames).Clear();
            Right.AsSpan(0, frames).Clear();
        }

        public void Process(AudioBus bus, int frames)
        {
            var left = Left.AsSpan(0, frames);
            var right = Right.AsSpan(0, frames);
            if (Used)
            {
                _highPass.Process(left, right, bus.EffectiveHighPass);
                _lowPass.Process(left, right, bus.EffectiveLowPass);
                if (bus.Compressor is { } compressor) _compressor.Process(left, right, compressor);
            }
            Reverberate(bus.Reverb, left, right);

            var volume = bus.EffectiveVolume;
            var step = (volume - _volume) / frames;
            float peak = 0, square = 0;
            if (Used)
            {
                for (var index = 0; index < frames; index++)
                {
                    _volume += step;
                    var (l, r) = (left[index] * _volume, right[index] * _volume);
                    (left[index], right[index]) = (l, r);
                    peak = MathF.Max(peak, MathF.Max(MathF.Abs(l), MathF.Abs(r)));
                    square += MathF.Max(l * l, r * r);
                }
            }
            _volume = volume;
            bus.Meter(peak, square / frames, (float)frames / SampleRate);
        }

        private void Reverberate(AudioReverbSettings? settings, Span<float> left, Span<float> right)
        {
            if (settings is null)
            {
                _reverb = null;
                _mix = 0;
                return;
            }
            var mono = _mono.AsSpan(0, left.Length);
            for (var index = 0; index < mono.Length; index++) mono[index] = (left[index] + right[index]) * 0.5f;
            _reverb ??= new();
            _reverb.Process(mono, !Used, left, right, settings.Decay, settings.Damping, _mix, settings.Mix);
            _mix = settings.Mix;
            Used |= _reverb.Tail > 0;
        }
    }
}
