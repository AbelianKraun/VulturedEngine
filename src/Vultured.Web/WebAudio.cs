using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using Vultured.Player;

namespace Vultured.Web;

internal sealed partial class WebAudio(PackedAssets assets)
{
    private readonly HashSet<string> _sounds = new(StringComparer.Ordinal);

    internal void Prepare(string key)
    {
        if (!_sounds.Contains(key))
        {
            var pcm = assets.ReadAudio(key);
            AddSound(key, pcm.Channels, pcm.SampleRate, MemoryMarshal.AsBytes(pcm.Samples.AsSpan()).ToArray());
            _sounds.Add(key);
        }
    }

    internal void PlayEffect(string key, float gain)
    {
        Prepare(key);
        PlaySound(key, Math.Max(0, gain));
    }

    [JSImport("addSound", "vulturedWeb")]
    private static partial void AddSound(string key, int channels, int sampleRate, byte[] pcm);
    [JSImport("playSound", "vulturedWeb")]
    private static partial void PlaySound(string key, float gain);
}
