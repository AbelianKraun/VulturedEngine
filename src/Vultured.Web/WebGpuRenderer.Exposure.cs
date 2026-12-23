using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using Vultured.Player;

namespace Vultured.Web;

/// <summary>Post volumes, colour tables and automatic exposure of the main camera (PostProcess.Exposure.cs on desktop).</summary>
internal sealed partial class WebGpuRenderer
{
    // Key, width and height before the texels of a metered picture.
    private const int MeterHeader = 3;

    private static readonly PostVolumes Volumes = new();
    private static Scene[] _loaded = [];
    private static (ExposureMeter Meter, int Generation)? _metered;
    // Goes with every picture sent to be metered, so one of another scene or from before a reset is dropped when it returns.
    private static int _meterKey;

    private static void RefreshVolumes(Scene active, IEnumerable<Scene> scenes)
    {
        Scene[] loaded = [active, .. scenes.Where(scene => scene != active)];
        if (!_loaded.AsSpan().SequenceEqual(loaded)) _loaded = loaded;
        foreach (var scene in _loaded) scene.LoadedWith = _loaded;
        Volumes.Refresh(_loaded);
    }

    /// <summary>The WebGPU texture of a colour table and its levels per channel, zeros without a usable one.</summary>
    private static (int Texture, int Size) LutTexture(PackedAssets assets, Texture? lut)
    {
        if (lut is null || ColorLut.Size(lut.Width, lut.Height) is var size && size == 0) return default;
        return TextureId(assets, lut) is > 0 and var id ? (id, size) : default;
    }

    /// <summary>Takes the picture metered since the last frame and adapts to it. Returns the exposure multiplier.</summary>
    private static float AdaptExposure(ExposureMeter meter, PostProcessSettings settings, float seconds)
    {
        if (_metered != (meter, meter.Generation))
        {
            _metered = (meter, meter.Generation);
            _meterKey = (_meterKey + 1) % (1 << 20); // It travels as a float.
        }
        if (settings.AutoExposure && MeteredPicture() is { Length: > MeterHeader * sizeof(int) } picture)
        {
            var header = MemoryMarshal.Cast<byte, int>(picture.AsSpan(0, MeterHeader * sizeof(int)));
            if (header[0] == _meterKey)
                meter.Measured(ExposureMeter.Measure(MemoryMarshal.Cast<byte, Half>(picture.AsSpan(MeterHeader * sizeof(int))),
                    header[1], header[2], settings.Metering));
        }
        return meter.Advance(settings, seconds, (ulong)_frameNumber);
    }

    /// <summary>The last picture the GPU returned for metering, once: its header and RGBA half floats. Empty without a new one.</summary>
    [JSImport("meteredPicture", "vulturedWeb")]
    private static partial byte[] MeteredPicture();
}
