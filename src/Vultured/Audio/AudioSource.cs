using System.Numerics;

namespace Vultured;

/// <summary>What solid objects between a source and the listener do to it, when <see cref="AudioSource.Occlusion"/> has one.</summary>
public sealed record AudioOcclusion
{
    /// <summary>What remains of the volume behind an obstacle, as a factor.</summary>
    public float Volume { get; init; } = 0.4f;
    /// <summary>Cuts what lies above this frequency in Hz behind an obstacle. 0 is off.</summary>
    public float LowPass { get; init; } = 900;
    /// <summary>Physics layers of the bodies that block sound.</summary>
    public uint LayerMask { get; init; } = uint.MaxValue;

    public void Validate()
    {
        AudioMixerSettings.Range(Volume, "The occluded volume", 0, 1);
        AudioBusSettings.CheckCutoff(LowPass, "The occlusion cutoff");
    }
}

/// <summary>One playing voice. Dispose it before its <see cref="SoundBuffer"/> or <see cref="AudioStream"/>.</summary>
public sealed partial class AudioSource : IDisposable
{
    // Seconds in which a sound fades behind an obstacle, so that a thin pole does not chop it.
    private const float OcclusionFade = 0.15f;

    private readonly AudioDevice _device;
    private bool _loop;
    private float _gain = 1f;
    private float _pitch = 1f;
    private Vector3? _position;
    private float _referenceDistance = 1f;
    private float _maxDistance = 50f;
    private float _rolloff = 1f;
    private float _lowPass;
    private string _bus = AudioMixer.SfxBus;
    private AudioOcclusion? _occlusion;
    private bool _heard;

    /// <summary>
    /// The mixer bus the sound plays on, <see cref="AudioMixer.SfxBus"/> unless set. A name the mixer does not have plays
    /// on the master until a bus of that name appears.
    /// </summary>
    public string Bus
    {
        get => _bus;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _bus = value;
            Apply();
        }
    }

    public bool Loop { get => _loop; set { _loop = value; Apply(); } }

    /// <summary>Volume, 0 and up. Distance attenuation and the bus apply on top of it.</summary>
    public float Gain { get => _gain; set { _gain = Math.Max(value, 0f); Apply(); } }

    /// <summary>Playback speed and pitch multiplier. 1 is unchanged.</summary>
    public float Pitch { get => _pitch; set { _pitch = Math.Max(value, 0.01f); Apply(); } }

    /// <summary>Cuts what lies above this frequency in Hz, for this sound alone. 0 is off.</summary>
    public float LowPass { get => _lowPass; set { _lowPass = Math.Max(value, 0f); Apply(); } }

    /// <summary>
    /// World position of a 3D sound, heard relative to the listener. Null plays the sound flat, at full volume in the
    /// head. Only mono buffers are positioned; a stream is mixed down to mono when it has a position.
    /// </summary>
    public Vector3? Position { get => _position; set { _position = value; Apply(); } }

    /// <summary>Distance up to which the sound is not attenuated.</summary>
    public float ReferenceDistance { get => _referenceDistance; set { _referenceDistance = Math.Max(value, 0.001f); Apply(); } }

    /// <summary>Distance beyond which the sound stops getting quieter.</summary>
    public float MaxDistance { get => _maxDistance; set { _maxDistance = Math.Max(value, 0f); Apply(); } }

    /// <summary>How quickly volume falls with distance. 0 disables attenuation, 1 is the inverse-distance law.</summary>
    public float RolloffFactor { get => _rolloff; set { _rolloff = Math.Max(value, 0f); Apply(); } }

    /// <summary>
    /// Muffles a positioned sound while a physics body stands between it and the listener. Null, the default, casts no
    /// rays. Triggers, the bodies of <see cref="Owner"/> and a body around the listener never block.
    /// </summary>
    public AudioOcclusion? Occlusion
    {
        get => _occlusion;
        set
        {
            value?.Validate();
            _occlusion = value;
            if (value is null) Obstruction = 0;
            Apply();
        }
    }

    /// <summary>The node that makes the sound, whose own bodies do not occlude it.</summary>
    public Node? Owner { get; set; }

    /// <summary>How far the sound is behind an obstacle now, from 0 in the open to 1.</summary>
    public float Obstruction { get; private set; }

    /// <summary>
    /// The gain the voice plays at before its bus: <see cref="Gain"/> attenuated by the distance to the listener and by
    /// what stands between them.
    /// </summary>
    public float EffectiveGain => _gain * OcclusionState.Gain * (_position is { } position
        ? AudioAttenuation.InverseClamped(Vector3.Distance(position, _device.ListenerPosition), _referenceDistance, _maxDistance, _rolloff) : 1);

    private (float Gain, float LowPass) OcclusionState => _occlusion is { } occlusion && Obstruction > 0
        ? (float.Lerp(1, occlusion.Volume, Obstruction), AudioFilter.LerpLowPass(0, occlusion.LowPass, Obstruction)) : (1, 0);

    /// <summary>Follows whether an obstacle blocks the sound now.</summary>
    internal void Occlude(Func<AudioSource, bool> blocked, float seconds)
    {
        if (_occlusion is null || _position is null || !IsPlaying) return;
        var target = blocked(this) ? 1f : 0f;
        // A sound that has just started has nothing to fade from.
        var next = _heard ? Math.Clamp(Obstruction + MathF.CopySign(seconds / OcclusionFade, target - Obstruction), 0, 1) : target;
        _heard = true;
        if (Obstruction == target) return;
        Obstruction = next;
        Apply();
    }
}
