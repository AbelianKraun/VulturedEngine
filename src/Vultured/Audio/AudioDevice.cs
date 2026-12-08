using System.Numerics;
using Silk.NET.OpenAL;

namespace Vultured;

/// <summary>
/// The OpenAL output device and context, plus the listener. When no device can be opened Vultured
/// runs silent: <see cref="IsAvailable"/> is false and every buffer and source becomes a no-op.
/// </summary>
public sealed unsafe class AudioDevice : IDisposable
{
    private readonly ALContext? _alc;
    private Device* _device;
    private Context* _context;
    private float _masterGain = 1f;
    private bool _paused;

    internal AL? Al { get; }

    public bool IsAvailable { get; private set; }

    /// <summary>Name of the opened output device, or null when running silent.</summary>
    public string? DeviceName { get; }

    public AudioDevice()
    {
        try
        {
            _alc = ALContext.GetApi(soft: true);
            Al = AL.GetApi(soft: true);
            _device = _alc.OpenDevice(null);
            if (_device == null)
            {
                Log.Warning("Audio: no output device found, running silent.");
                return;
            }
            _context = _alc.CreateContext(_device, null);
            if (_context == null || !_alc.MakeContextCurrent(_context))
            {
                Log.Warning("Audio: could not create an OpenAL context, running silent.");
                Release();
                return;
            }
            Al.DistanceModel(DistanceModel.InverseDistanceClamped);
            DeviceName = _alc.GetContextProperty(_device, GetContextString.DeviceSpecifier);
            IsAvailable = true;
            Log.Info($"Audio: {DeviceName}");
        }
        catch (Exception e) when (e is DllNotFoundException or FileNotFoundException or EntryPointNotFoundException or BadImageFormatException
                                      or InvalidOperationException or TypeInitializationException)
        {
            Log.Warning($"Audio: OpenAL is unavailable ({e.GetType().Name}: {e.Message}), running silent.");
            Release();
        }
    }

    /// <summary>Overall volume, 0 and up. 1 leaves sources unchanged.</summary>
    public float MasterGain
    {
        get => _masterGain;
        set
        {
            _masterGain = Math.Max(value, 0f);
            if (IsAvailable) Al!.SetListenerProperty(ListenerFloat.Gain, _masterGain);
        }
    }

    /// <summary>Moves the listener, in world space. <paramref name="forward"/> and <paramref name="up"/> need not be normalized.</summary>
    public void SetListener(Vector3 position, Vector3 forward, Vector3 up)
    {
        if (!IsAvailable) return;
        Al!.SetListenerProperty(ListenerVector3.Position, position.X, position.Y, position.Z);
        var orientation = stackalloc float[] { forward.X, forward.Y, forward.Z, up.X, up.Y, up.Z };
        Al.SetListenerProperty(ListenerFloatArray.Orientation, orientation);
    }

    // OpenAL Soft suspends its mixer clock, including streams, while the editor steps the simulation.
    internal void SetPaused(bool paused)
    {
        if (!IsAvailable || paused == _paused || !_alc!.IsExtensionPresent(_device, "ALC_SOFT_pause_device")) return;
        var name = paused ? "alcDevicePauseSOFT" : "alcDeviceResumeSOFT";
        var address = _alc.GetProcAddress(_device, name);
        if (address == null) return;
        ((delegate* unmanaged[Cdecl]<Device*, void>)address)(_device);
        _paused = paused;
    }

    /// <summary>Logs and returns false when the last OpenAL call failed.</summary>
    internal bool Check(string operation)
    {
        var error = Al!.GetError();
        if (error == AudioError.NoError) return true;
        Log.Warning($"Audio: {operation} failed with {error}.");
        return false;
    }

    private void Release()
    {
        IsAvailable = false;
        if (_alc is null) return;
        if (_context != null)
        {
            _alc.MakeContextCurrent(null);
            _alc.DestroyContext(_context);
            _context = null;
        }
        if (_device != null)
        {
            _alc.CloseDevice(_device);
            _device = null;
        }
    }

    /// <summary>Sources and buffers must be disposed first.</summary>
    public void Dispose()
    {
        Release();
        Al?.Dispose();
        _alc?.Dispose();
    }
}
