using System.Numerics;

namespace Vultured;

/// <summary>Where a voice gets its samples. Called by the mixer while it holds its lock.</summary>
internal interface IAudioInput
{
    int SampleRate { get; }
    /// <summary>True when a positioned voice pans the sound; a stereo clip plays as it is.</summary>
    bool Positioned { get; }
    /// <summary>Writes interleaved stereo frames and returns how many there were. Fewer than asked, and not <see cref="Ended"/>, means that more will come.</summary>
    int Read(Span<float> stereo, bool loop);
    bool Ended { get; }
    void Rewind();
}

/// <summary>A clip in memory.</summary>
internal sealed class PcmInput(PcmData pcm) : IAudioInput
{
    private const float Scale = 1f / 32768;
    private int _frame;

    public int SampleRate => pcm.SampleRate;
    public bool Positioned => pcm.Channels == 1;
    public bool Ended { get; private set; }
    public double Position => (double)_frame / pcm.SampleRate;

    public int Read(Span<float> stereo, bool loop)
    {
        var frames = stereo.Length / 2;
        var written = 0;
        while (written < frames)
        {
            if (_frame >= pcm.Frames)
            {
                Ended = !loop || pcm.Frames == 0;
                if (Ended) break;
                _frame = 0;
            }
            var count = Math.Min(frames - written, pcm.Frames - _frame);
            var output = stereo.Slice(written * 2, count * 2);
            if (pcm.Channels == 1)
            {
                var samples = pcm.Samples.AsSpan(_frame, count);
                for (var index = 0; index < count; index++) output[index * 2] = output[index * 2 + 1] = samples[index] * Scale;
            }
            else
            {
                var samples = pcm.Samples.AsSpan(_frame * 2, count * 2);
                for (var index = 0; index < samples.Length; index++) output[index] = samples[index] * Scale;
            }
            _frame += count;
            written += count;
        }
        return written;
    }

    public void Rewind() => Seek(0);

    public void Seek(double seconds)
    {
        _frame = Math.Clamp((int)(seconds * pcm.SampleRate), 0, pcm.Frames);
        Ended = false;
    }
}

internal enum VoiceState { Initial, Playing, Paused, Stopped }

/// <summary>One sound in the mixer: it resamples its input to the pitch, filters it and places it between the speakers.</summary>
internal sealed class AudioVoice(IAudioInput input)
{
    // Frames of the input around the read position: one before, two after.
    private const int History = 1, Lookahead = 2;
    private const float MaxStep = 32;
    private const double FilterFollow = 0.02;

    private float[] _buffer = new float[1024];
    private int _filled;
    private double _read;
    private float _left, _right, _send;
    private bool _placed;
    private float _cutoff;
    private Biquad _filter = new(highPass: false);

    public IAudioInput Input => input;
    public VoiceState State { get; private set; }

    public string Bus { get; set; } = AudioMixer.SfxBus;
    public bool Loop { get; set; }
    public float Gain { get; set; } = 1;
    public float Pitch { get; set; } = 1;
    public float LowPass { get; set; }
    /// <summary>What stands between the voice and the listener: a factor on the volume and a cutoff in Hz.</summary>
    public (float Gain, float LowPass) Occlusion { get; set; } = (1, 0);
    public Vector3? Position { get; set; }
    public float ReferenceDistance { get; set; } = 1;
    public float MaxDistance { get; set; } = 50;
    public float Rolloff { get; set; } = 1;

    public void Play()
    {
        if (State != VoiceState.Paused) Restart();
        State = VoiceState.Playing;
    }

    public void Pause()
    {
        if (State == VoiceState.Playing) State = VoiceState.Paused;
    }

    public void Stop()
    {
        if (State is not VoiceState.Initial) State = VoiceState.Stopped;
    }

    private void Restart()
    {
        input.Rewind();
        Flush();
    }

    /// <summary>Drops what was read ahead, after the input moved to another place.</summary>
    public void Flush()
    {
        _filled = 0;
        _read = 0;
        _placed = false;
        _filter = new(highPass: false);
        _cutoff = 0;
    }

    /// <summary>Adds the voice's next block to its bus and what the listener's surroundings echo of it to <paramref name="echo"/>.</summary>
    /// <returns>Whether it wrote anything to <paramref name="echo"/>.</returns>
    public bool Mix(AudioBus bus, in AudioListener listener, Span<float> left, Span<float> right, Span<float> echo, Span<float> scratchLeft, Span<float> scratchRight)
    {
        var frames = left.Length;
        var step = Math.Clamp((double)Pitch * bus.PathPitch * input.SampleRate / AudioRenderer.SampleRate, 1e-3, MaxStep);
        if (!Resample(step, scratchLeft, scratchRight)) return false;

        var position = input.Positioned ? Position : null;
        var gain = bus.Heard ? Gain * Occlusion.Gain : 0;
        float toLeft, toRight;
        if (position is { } place)
        {
            gain *= AudioAttenuation.InverseClamped(Vector3.Distance(place, listener.Position), ReferenceDistance, MaxDistance, Rolloff);
            (toLeft, toRight) = listener.Pan(place);
        }
        else (toLeft, toRight) = input.Positioned ? (AudioListener.Center, AudioListener.Center) : (1f, 1f);
        toLeft *= gain;
        toRight *= gain;
        // Reverberation of the surroundings follows the bus volumes but not the direction of the sound.
        var send = position is not null && listener.ReverbMix > 0 ? gain * bus.PathVolume : 0;
        var starts = !_placed;
        if (starts) (_left, _right, _send, _placed) = (toLeft, toRight, send, true);

        var cutoff = AudioFilter.LowPass(LowPass, Occlusion.LowPass);
        if (position is not null) cutoff = AudioFilter.LowPass(cutoff, listener.LowPass);
        // A filter opens and closes over a few blocks, since a jump would click.
        _cutoff = starts ? cutoff : AudioFilter.LerpLowPass(_cutoff, cutoff, 1 - (float)Math.Exp(-frames / (FilterFollow * AudioRenderer.SampleRate)));
        if (cutoff <= 0 && _cutoff > AudioBusSettings.MaxCutoff * 0.97f) _cutoff = 0;
        _filter.Process(scratchLeft, scratchRight, _cutoff);

        var (leftStep, rightStep, sendStep) = ((toLeft - _left) / frames, (toRight - _right) / frames, (send - _send) / frames);
        var echoes = send > 0 || _send > 0;
        for (var index = 0; index < frames; index++)
        {
            _left += leftStep;
            _right += rightStep;
            left[index] += scratchLeft[index] * _left;
            right[index] += scratchRight[index] * _right;
            if (!echoes) continue;
            _send += sendStep;
            echo[index] += (scratchLeft[index] + scratchRight[index]) * 0.5f * _send;
        }
        (_left, _right, _send) = (toLeft, toRight, send);
        return echoes;
    }

    /// <summary>Fills the block by cubic interpolation. False when there was nothing to play.</summary>
    private bool Resample(double step, Span<float> left, Span<float> right)
    {
        var frames = left.Length;
        if (_filled == 0)
        {
            // The first frame needs one before it.
            _buffer.AsSpan(0, History * 2).Clear();
            _filled = History;
            _read = History;
        }
        var needed = (int)(_read + step * frames) + Lookahead + 1;
        if (_buffer.Length < needed * 2) Array.Resize(ref _buffer, needed * 2);
        if (!input.Ended && _filled < needed) _filled += input.Read(_buffer.AsSpan(_filled * 2, (needed - _filled) * 2), Loop);
        var end = _filled;
        if (input.Ended) _buffer.AsSpan(end * 2, Math.Max(0, needed - end) * 2).Clear();
        else if (end < needed)
        {
            // The decoder is late: play nothing rather than half a block, and go on from here.
            return false;
        }

        // A clip at the mixer's own rate needs no interpolation.
        if (step == 1 && _read == Math.Floor(_read))
        {
            var from = (int)_read * 2;
            for (var index = 0; index < frames; index++, from += 2) (left[index], right[index]) = (_buffer[from], _buffer[from + 1]);
        }
        else
        {
            for (var index = 0; index < frames; index++)
            {
                var at = _read + step * index;
                var frame = (int)at;
                var share = (float)(at - frame);
                var offset = (frame - 1) * 2;
                left[index] = Cubic(_buffer[offset], _buffer[offset + 2], _buffer[offset + 4], _buffer[offset + 6], share);
                right[index] = Cubic(_buffer[offset + 1], _buffer[offset + 3], _buffer[offset + 5], _buffer[offset + 7], share);
            }
        }
        _read += step * frames;
        if (input.Ended && _read >= end)
        {
            State = VoiceState.Stopped;
            return true;
        }
        var used = Math.Min((int)_read - History, _filled);
        _buffer.AsSpan(used * 2, (_filled - used) * 2).CopyTo(_buffer);
        _filled -= used;
        _read -= used;
        return true;
    }

    private static float Cubic(float before, float from, float to, float after, float share)
    {
        var slope = (to - before) * 0.5f;
        var curve = before - 2.5f * from + 2 * to - 0.5f * after;
        var twist = (after - before) * 0.5f + 1.5f * (from - to);
        return ((twist * share + curve) * share + slope) * share + from;
    }
}

/// <summary>Where the listener is, and what the acoustic zones around it do to the sounds placed in the world.</summary>
internal readonly record struct AudioListener(Vector3 Position, Vector3 Right)
{
    /// <summary>Share of a centred sound that each speaker plays, so that both together are as loud as one alone at full.</summary>
    public const float Center = 0.70710678f;

    public float LowPass { get; init; }
    public float ReverbMix { get; init; }
    public float ReverbDecay { get; init; }
    public float ReverbDamping { get; init; }

    /// <summary>The shares of the speakers for a sound at <paramref name="place"/>, at constant power.</summary>
    public (float Left, float Right) Pan(Vector3 place)
    {
        var way = place - Position;
        var distance = way.Length();
        if (distance < 1e-4f) return (Center, Center);
        var side = Math.Clamp(Vector3.Dot(way, Right) / distance, -1, 1);
        var (sin, cos) = MathF.SinCos((side + 1) * MathF.PI / 4);
        return (cos, sin);
    }
}
