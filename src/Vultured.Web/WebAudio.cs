using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

/// <summary>Buffers and voices in the page's Web Audio graph (media.js).</summary>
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

    public int AddVoice(int buffer)
    {
        var id = ++_next;
        CreateVoice(id, buffer);
        return id;
    }

    public void SetVoice(int voice, float gain, float pitch, bool loop, bool spatial, Vector3 position) =>
        UpdateVoice(voice, gain, pitch, loop, spatial, position.X, position.Y, position.Z);

    public void Play(int voice) => PlayVoice(voice);
    public void Pause(int voice) => PauseVoice(voice);
    public void Stop(int voice) => StopVoice(voice);
    public bool IsPlaying(int voice) => VoicePlaying(voice);
    public void ReleaseVoice(int voice) => DeleteVoice(voice);
    public void SetMasterGain(float gain) => MasterGain(gain);

    public void SetListener(Vector3 position, Vector3 forward, Vector3 up) =>
        Listener(position.X, position.Y, position.Z, forward.X, forward.Y, forward.Z, up.X, up.Y, up.Z);

    [JSImport("addSound", "vulturedWeb")]
    private static partial void AddSound(int id, int channels, int sampleRate, byte[] pcm);
    [JSImport("releaseSound", "vulturedWeb")]
    private static partial void ReleaseSound(int id);
    [JSImport("createVoice", "vulturedWeb")]
    private static partial void CreateVoice(int id, int sound);
    [JSImport("updateVoice", "vulturedWeb")]
    private static partial void UpdateVoice(int id, float gain, float pitch, bool loop, bool spatial, float x, float y, float z);
    [JSImport("playVoice", "vulturedWeb")]
    private static partial void PlayVoice(int id);
    [JSImport("pauseVoice", "vulturedWeb")]
    private static partial void PauseVoice(int id);
    [JSImport("stopVoice", "vulturedWeb")]
    private static partial void StopVoice(int id);
    [JSImport("voicePlaying", "vulturedWeb")]
    private static partial bool VoicePlaying(int id);
    [JSImport("deleteVoice", "vulturedWeb")]
    private static partial void DeleteVoice(int id);
    [JSImport("masterGain", "vulturedWeb")]
    private static partial void MasterGain(float gain);
    [JSImport("setListener", "vulturedWeb")]
    private static partial void Listener(float x, float y, float z, float fx, float fy, float fz, float ux, float uy, float uz);
}
