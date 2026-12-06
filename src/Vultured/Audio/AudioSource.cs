using System.Numerics;
using Silk.NET.OpenAL;

namespace Vultured;

/// <summary>One playing voice. Dispose it before its <see cref="SoundBuffer"/> and the <see cref="AudioDevice"/>.</summary>
public sealed class AudioSource : IDisposable
{
    private readonly AudioDevice _device;
    private readonly uint _handle;
    private bool _loop;
    private float _gain = 1f;
    private float _pitch = 1f;
    private Vector3? _position;
    private float _referenceDistance = 1f;
    private float _maxDistance = 50f;
    private float _rolloff = 1f;

    public AudioSource(AudioDevice device, SoundBuffer buffer)
    {
        _device = device;
        if (!device.IsAvailable) return;

        _handle = device.Al!.GenSource();
        device.Al.SetSourceProperty(_handle, SourceInteger.Buffer, (int)buffer.Handle);
        device.Check("create source");
        Apply();
    }

    public bool Loop
    {
        get => _loop;
        set { _loop = value; if (Live) _device.Al!.SetSourceProperty(_handle, SourceBoolean.Looping, value); }
    }

    /// <summary>Volume, 0 and up. Distance attenuation applies on top of it.</summary>
    public float Gain
    {
        get => _gain;
        set { _gain = Math.Max(value, 0f); if (Live) _device.Al!.SetSourceProperty(_handle, SourceFloat.Gain, _gain); }
    }

    /// <summary>Playback speed and pitch multiplier. 1 is unchanged.</summary>
    public float Pitch
    {
        get => _pitch;
        set { _pitch = Math.Max(value, 0.01f); if (Live) _device.Al!.SetSourceProperty(_handle, SourceFloat.Pitch, _pitch); }
    }

    /// <summary>
    /// World position of a 3D sound, heard relative to the listener. Null plays the sound flat,
    /// at full volume in the head. Only mono buffers are positioned.
    /// </summary>
    public Vector3? Position
    {
        get => _position;
        set { _position = value; if (Live) ApplyPosition(); }
    }

    /// <summary>Distance up to which the sound is not attenuated.</summary>
    public float ReferenceDistance
    {
        get => _referenceDistance;
        set { _referenceDistance = Math.Max(value, 0.001f); if (Live) _device.Al!.SetSourceProperty(_handle, SourceFloat.ReferenceDistance, _referenceDistance); }
    }

    /// <summary>Distance beyond which the sound stops getting quieter.</summary>
    public float MaxDistance
    {
        get => _maxDistance;
        set { _maxDistance = Math.Max(value, 0f); if (Live) _device.Al!.SetSourceProperty(_handle, SourceFloat.MaxDistance, _maxDistance); }
    }

    /// <summary>How quickly volume falls with distance. 0 disables attenuation, 1 is the inverse-distance law.</summary>
    public float RolloffFactor
    {
        get => _rolloff;
        set { _rolloff = Math.Max(value, 0f); if (Live) _device.Al!.SetSourceProperty(_handle, SourceFloat.RolloffFactor, _rolloff); }
    }

    public bool IsPlaying => State == SourceState.Playing;

    internal SourceState State
    {
        get
        {
            if (!Live) return SourceState.Initial;
            _device.Al!.GetSourceProperty(_handle, GetSourceInteger.SourceState, out var state);
            return (SourceState)state;
        }
    }

    private bool Live => _device.IsAvailable && _handle != 0;

    /// <summary>Starts from the beginning, restarting the sound when it is already playing.</summary>
    public void Play()
    {
        if (!Live) return;
        _device.Al!.SourcePlay(_handle);
        _device.Check("play");
    }

    public void Pause()
    {
        if (Live) _device.Al!.SourcePause(_handle);
    }

    public void Stop()
    {
        if (Live) _device.Al!.SourceStop(_handle);
    }

    private void Apply()
    {
        var al = _device.Al!;
        al.SetSourceProperty(_handle, SourceBoolean.Looping, _loop);
        al.SetSourceProperty(_handle, SourceFloat.Gain, _gain);
        al.SetSourceProperty(_handle, SourceFloat.Pitch, _pitch);
        al.SetSourceProperty(_handle, SourceFloat.ReferenceDistance, _referenceDistance);
        al.SetSourceProperty(_handle, SourceFloat.MaxDistance, _maxDistance);
        al.SetSourceProperty(_handle, SourceFloat.RolloffFactor, _rolloff);
        ApplyPosition();
        _device.Check("configure source");
    }

    private void ApplyPosition()
    {
        var al = _device.Al!;
        var relative = _position is null;
        var position = _position ?? Vector3.Zero;
        al.SetSourceProperty(_handle, SourceBoolean.SourceRelative, relative);
        al.SetSourceProperty(_handle, SourceVector3.Position, position.X, position.Y, position.Z);
    }

    public void Dispose()
    {
        if (!Live) return;
        _device.Al!.SourceStop(_handle);
        _device.Al.DeleteSource(_handle);
        _device.Check("delete source");
    }
}
