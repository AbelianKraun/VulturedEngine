using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

/// <summary>Buses, buffers, streams and voices in the page's Web Audio graph (audio.js).</summary>
internal sealed partial class WebAudio : IWebAudio
{
    private int _next;

    public int AddBuffer(PcmData pcm)
    {
        var id = ++_next;
        AddSound(id, pcm.Channels, pcm.SampleRate, MemoryMarshal.AsBytes(pcm.Samples.AsSpan()).ToArray());
        return id;
    }

    public void ReleaseBuffer(int buffer) => ReleaseSound(buffer);

    public int AddStream(string file, byte[] bytes)
    {
        var id = ++_next;
        AddFile(id, file, bytes);
        return id;
    }

    public void ReleaseStream(int stream) => ReleaseSound(stream);

    public int AddVoice(int sound, bool streamed)
    {
        var id = ++_next;
        CreateVoice(id, sound, streamed);
        return id;
    }

    public void SetVoice(int voice, WebVoice state) => UpdateVoice(voice, state.Bus, state.Gain, state.Pitch, state.Loop,
        state.LowPass, state.Send, state.Spatial, state.Position.X, state.Position.Y, state.Position.Z);

    public void SetLoopPoints(int voice, double start, double end) => LoopVoice(voice, start, end);
    public void Play(int voice) => PlayVoice(voice);
    public void Pause(int voice) => PauseVoice(voice);
    public void Stop(int voice) => StopVoice(voice);
    public void Seek(int voice, double seconds) => SeekVoice(voice, seconds);
    public bool IsPlaying(int voice) => VoicePlaying(voice);
    public double Position(int voice) => VoicePosition(voice);
    public double Duration(int voice) => VoiceDuration(voice);
    public string Error(int voice) => VoiceError(voice);
    public void ReleaseVoice(int voice) => DeleteVoice(voice);

    public void SetBus(WebBus bus)
    {
        // Zeros stand for no reverb and no compressor.
        var reverb = bus.Reverb;
        var compressor = bus.Compressor;
        UpdateBus(bus.Name, bus.Parent ?? "", bus.Volume, bus.LowPass, bus.HighPass, reverb?.Mix ?? 0, reverb?.Decay ?? 0, reverb?.Damping ?? 0,
            compressor?.Ratio ?? 0, compressor?.Threshold ?? 0, compressor?.Attack ?? 0, compressor?.Release ?? 0, compressor?.Makeup ?? 0);
    }

    public void RemoveBus(string name) => DeleteBus(name);
    public double[] ReadMeters(string names) => ReadBuses(names);

    public void SetSurroundings(AcousticSurroundings surroundings) =>
        Surroundings(surroundings.ReverbMix, surroundings.ReverbDecay, surroundings.ReverbDamping);

    public void SetMuted(bool muted) => Mute(muted);

    public void SetListener(Vector3 position, Vector3 forward, Vector3 up) =>
        Listener(position.X, position.Y, position.Z, forward.X, forward.Y, forward.Z, up.X, up.Y, up.Z);

    [JSImport("addSound", "vulturedWeb")]
    private static partial void AddSound(int id, int channels, int sampleRate, byte[] pcm);
    [JSImport("addFile", "vulturedWeb")]
    private static partial void AddFile(int id, string file, byte[] bytes);
    [JSImport("releaseSound", "vulturedWeb")]
    private static partial void ReleaseSound(int id);
    [JSImport("createVoice", "vulturedWeb")]
    private static partial void CreateVoice(int id, int sound, bool streamed);
    [JSImport("updateVoice", "vulturedWeb")]
    private static partial void UpdateVoice(int id, string bus, float gain, float pitch, bool loop, float lowPass, float send, bool spatial, float x, float y, float z);
    [JSImport("loopVoice", "vulturedWeb")]
    private static partial void LoopVoice(int id, double start, double end);
    [JSImport("playVoice", "vulturedWeb")]
    private static partial void PlayVoice(int id);
    [JSImport("pauseVoice", "vulturedWeb")]
    private static partial void PauseVoice(int id);
    [JSImport("stopVoice", "vulturedWeb")]
    private static partial void StopVoice(int id);
    [JSImport("seekVoice", "vulturedWeb")]
    private static partial void SeekVoice(int id, double seconds);
    [JSImport("voicePlaying", "vulturedWeb")]
    private static partial bool VoicePlaying(int id);
    [JSImport("voicePosition", "vulturedWeb")]
    private static partial double VoicePosition(int id);
    [JSImport("voiceDuration", "vulturedWeb")]
    private static partial double VoiceDuration(int id);
    [JSImport("voiceError", "vulturedWeb")]
    private static partial string VoiceError(int id);
    [JSImport("deleteVoice", "vulturedWeb")]
    private static partial void DeleteVoice(int id);
    [JSImport("updateBus", "vulturedWeb")]
    private static partial void UpdateBus(string name, string parent, float volume, float lowPass, float highPass, float reverbMix,
        float reverbDecay, float reverbDamping, float ratio, float threshold, float attack, float release, float makeup);
    [JSImport("deleteBus", "vulturedWeb")]
    private static partial void DeleteBus(string name);
    [JSImport("readBuses", "vulturedWeb")]
    private static partial double[] ReadBuses(string names);
    [JSImport("setSurroundings", "vulturedWeb")]
    private static partial void Surroundings(float mix, float decay, float damping);
    [JSImport("muteAudio", "vulturedWeb")]
    private static partial void Mute(bool muted);
    [JSImport("setListener", "vulturedWeb")]
    private static partial void Listener(float x, float y, float z, float fx, float fy, float fz, float ux, float uy, float uz);
}
