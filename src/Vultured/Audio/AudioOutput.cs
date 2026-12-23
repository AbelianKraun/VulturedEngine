using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.OpenAL;

namespace Vultured;

/// <summary>
/// Hands the mixer's blocks to the sound card. One OpenAL source plays a buffer that OpenAL Soft fills by calling back,
/// from its own thread, just before the samples are due. Without a card a thread draws the blocks in real time and drops them.
/// </summary>
internal sealed unsafe class AudioOutput : IDisposable
{
    private const string CallbackExtension = "AL_SOFT_callback_buffer";
    private const int FormatStereoFloat32 = 0x10011;
    private const int DirectChannels = 0x1033;
    private const int RemixUnmatched = 2;

    private readonly AudioRenderer _renderer;
    private readonly ALContext? _alc;
    private readonly AL? _al;
    private Device* _device;
    private Context* _context;
    private uint _source, _buffer;
    private GCHandle _self;
    private bool _pausedDevice;
    private volatile bool _paused, _disposed;

    /// <summary>Null without a sound card.</summary>
    public string? DeviceName { get; private set; }

    public AudioOutput(AudioRenderer renderer)
    {
        _renderer = renderer;
        try
        {
            _alc = ALContext.GetApi(soft: true);
            _al = AL.GetApi(soft: true);
            Open();
        }
        catch (Exception e) when (e is DllNotFoundException or FileNotFoundException or EntryPointNotFoundException or BadImageFormatException
                                      or InvalidOperationException or TypeInitializationException)
        {
            Log.Warning($"Audio: OpenAL is unavailable ({e.GetType().Name}: {e.Message}), running silent.");
            Release();
        }
        if (DeviceName is null) new Thread(RunSilent) { IsBackground = true, Name = "Vultured silent audio" }.Start();
    }

    private void Open()
    {
        _device = _alc!.OpenDevice(null);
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
        if (!_al!.IsExtensionPresent(CallbackExtension) || !_al.IsExtensionPresent("AL_EXT_FLOAT32"))
        {
            Log.Warning("Audio: this OpenAL library is not OpenAL Soft 1.22 or newer, running silent.");
            Release();
            return;
        }
        _self = GCHandle.Alloc(this);
        _buffer = _al.GenBuffer();
        _source = _al.GenSource();
        var attach = (delegate* unmanaged[Cdecl]<uint, int, int, delegate* unmanaged[Cdecl]<void*, void*, int, int>, void*, void>)
            _al.Context.GetProcAddress("alBufferCallbackSOFT");
        attach(_buffer, FormatStereoFloat32, AudioRenderer.SampleRate, &Fill, (void*)GCHandle.ToIntPtr(_self));
        _al.SetSourceProperty(_source, SourceInteger.Buffer, (int)_buffer);
        _al.SetSourceProperty(_source, SourceBoolean.SourceRelative, true);
        _al.SetSourceProperty(_source, SourceFloat.RolloffFactor, 0);
        // The mixer has placed every sound already, so the two channels go straight to the speakers.
        if (_al.IsExtensionPresent("AL_SOFT_direct_channels_remix")) _al.SetSourceProperty(_source, (SourceInteger)DirectChannels, RemixUnmatched);
        _al.SourcePlay(_source);
        if (!Check("start the output"))
        {
            Release();
            return;
        }
        DeviceName = _alc.GetContextProperty(_device, GetContextString.DeviceSpecifier);
        Log.Info($"Audio: {DeviceName}");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Fill(void* self, void* data, int bytes)
    {
        var output = new Span<float>(data, bytes / sizeof(float));
        try { ((AudioOutput)GCHandle.FromIntPtr((nint)self).Target!)._renderer.Render(output); }
        catch (Exception error)
        {
            // An exception must not reach the native caller.
            output.Clear();
            Log.Error($"Audio: the mixer failed: {error}");
        }
        return bytes;
    }

    private void RunSilent()
    {
        var block = new float[AudioRenderer.SampleRate / 100 * 2];
        var clock = Stopwatch.StartNew();
        var played = 0d;
        while (!_disposed)
        {
            Thread.Sleep(10);
            var now = clock.Elapsed.TotalSeconds;
            // After a long stall, such as a sleeping computer, go on from now.
            if (_paused || now - played > 1) played = now;
            for (; played + 0.01 <= now; played += 0.01) _renderer.Render(block);
        }
    }

    /// <summary>Holds the mixer's clock, music included, while the editor pauses the game.</summary>
    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (DeviceName is null || paused == _pausedDevice || !_alc!.IsExtensionPresent(_device, "ALC_SOFT_pause_device")) return;
        var address = _alc.GetProcAddress(_device, paused ? "alcDevicePauseSOFT" : "alcDeviceResumeSOFT");
        if (address == null) return;
        ((delegate* unmanaged[Cdecl]<Device*, void>)address)(_device);
        _pausedDevice = paused;
    }

    public void SetMuted(bool muted)
    {
        if (DeviceName is not null) _al!.SetSourceProperty(_source, SourceFloat.Gain, muted ? 0 : 1);
    }

    /// <summary>Logs and returns false when the last OpenAL call failed.</summary>
    public bool Check(string operation)
    {
        if (_context == null) return true;
        var error = _al!.GetError();
        if (error == AudioError.NoError) return true;
        Log.Warning($"Audio: could not {operation}: {error}.");
        return false;
    }

    private void Release()
    {
        DeviceName = null;
        if (_alc is null) return;
        if (_context != null)
        {
            if (_source != 0) _al!.DeleteSource(_source); // Waits for a callback in progress.
            if (_buffer != 0) _al!.DeleteBuffer(_buffer);
            _source = _buffer = 0;
            _alc.MakeContextCurrent(null);
            _alc.DestroyContext(_context);
            _context = null;
        }
        if (_device != null)
        {
            _alc.CloseDevice(_device);
            _device = null;
        }
        if (_self.IsAllocated) _self.Free();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Release();
        _al?.Dispose();
        _alc?.Dispose();
    }
}
