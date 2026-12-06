using System.Numerics;

namespace Vultured.Audio;

internal sealed class WeatherThunder(AudioDevice audio) : IDisposable
{
    private readonly List<(Vector3 Position, double Due)> _pending = [];
    private readonly List<AudioSource> _sources = [];
    private SoundBuffer? _buffer;
    private WeatherSystem? _weather;

    public void Update(WeatherSystem? weather, Vector3 listener, double now)
    {
        if (!ReferenceEquals(weather, _weather))
        {
            _weather = weather;
            _pending.Clear();
            foreach (var source in _sources) source.Stop();
        }
        if (weather is null) return;
        if (audio.IsAvailable)
        {
            foreach (var position in weather.PendingThunder)
                _pending.Add((position, now + WeatherSystem.ThunderDelay(position, listener)));
        }
        weather.PendingThunder.Clear();

        for (var i = _pending.Count - 1; i >= 0; i--)
        {
            var (position, due) = _pending[i];
            if (due > now) continue;
            _pending.RemoveAt(i);
            Play(position);
        }
    }

    private void Play(Vector3 position)
    {
        var source = _sources.Find(static source => !source.IsPlaying);
        if (source is null)
        {
            if (_sources.Count >= 8) return;
            _buffer ??= new SoundBuffer(audio, Synthesize());
            source = new AudioSource(audio, _buffer) { ReferenceDistance = 35, MaxDistance = 1100, Gain = 0.85f };
            _sources.Add(source);
        }
        source.Position = position;
        source.Play();
    }

    internal static PcmData Synthesize()
    {
        const int rate = 22050;
        var pcm = new short[rate * 4];
        var random = new Random(73);
        float low = 0, rumble = 0, crack = 0;
        for (var i = 0; i < pcm.Length; i++)
        {
            var t = (float)i / rate;
            var noise = random.NextSingle() * 2 - 1;
            low += 0.021f * (noise - low);
            rumble += 0.055f * (low - rumble);
            crack += 0.34f * (noise - crack);
            var envelope = Math.Min(t / 0.025f, 1f) * MathF.Exp(-1.65f * t) * (0.7f + 0.3f * MathF.Cos(19 * t));
            var echo = MathF.Exp(-30 * MathF.Abs(t - 0.17f));
            var tail = Math.Clamp((4 - t) * 4, 0, 1);
            var sample = tail * (rumble * 9 * envelope + crack * 0.7f * (MathF.Exp(-42 * t) + echo * 0.4f))
                * Math.Min(t * 400, 1);
            pcm[i] = (short)(Math.Clamp(sample, -1, 1) * short.MaxValue);
        }
        return new PcmData(pcm, 1, rate);
    }

    public void Dispose()
    {
        foreach (var source in _sources) source.Dispose();
        _buffer?.Dispose();
    }
}
