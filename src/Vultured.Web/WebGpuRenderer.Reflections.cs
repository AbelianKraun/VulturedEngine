using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

/// <summary>
/// The Reflection probes of the loaded scenes with their baked pictures (Renderer.ReflectionProbes.cs on desktop). The
/// browser takes no pictures: a probe without a baked one leaves the sky, and the target views read the main view's probes.
/// </summary>
internal sealed partial class WebGpuRenderer
{
    // WebGPU guarantees 256 array layers, six to a cube.
    private const int MaxReflectionPictures = 42;

    private static readonly ReflectionProbes Probes = new();
    private static readonly List<(ReflectionProbe Probe, ReflectionPicture Picture)> _probePictures = [];
    private static bool _probePicturesUploaded;
    private static byte[] _probesSent = [];

    /// <summary>Loads the pictures of a scene that was baked, read from the package.</summary>
    internal static void LoadReflections(Scene scene, Func<string, Stream> open)
    {
        if (scene.Baking.ReflectionAsset is not { } key) return;
        using var stream = open(key);
        scene.Reflections = ReflectionBake.Read(stream);
    }

    private static void SendReflectionProbes(Vector3 eye)
    {
        Probes.Refresh(_loaded);
        if (_probePictures.RemoveAll(item => !Probes.Contains(item.Probe)) > 0) _probePicturesUploaded = false;
        foreach (var (probe, _, _, _) in Probes.Items)
        {
            if (probe.Baked is not { } picture) continue;
            probe.Baked = null;
            _probePictures.RemoveAll(item => item.Probe == probe);
            if (_probePictures.Count == MaxReflectionPictures)
            {
                Log.Warning($"The browser holds {MaxReflectionPictures} reflection probe pictures; '{probe.Node.Name}' reflects the sky.");
                probe.HasPicture = false;
                continue;
            }
            _probePictures.Add((probe, picture));
            _probePicturesUploaded = false;
        }
        var size = _probePictures.Count == 0 ? 1 : _probePictures.Max(item => item.Picture.Size);
        if (!_probePicturesUploaded)
        {
            ReflectionPictures(size, Math.Max(1, _probePictures.Count));
            for (var layer = 0; layer < _probePictures.Count; layer++)
            {
                var (probe, picture) = _probePictures[layer];
                (probe.Layer, probe.PictureSize, probe.HasPicture) = (layer, picture.Size, true);
                ReflectionPicture(layer, picture.Size, MemoryMarshal.AsBytes(picture.Texels.AsSpan()).ToArray());
            }
            _probePicturesUploaded = true;
        }
        Span<GpuReflectionProbe> visible = stackalloc GpuReflectionProbe[ReflectionProbes.MaxVisible];
        var count = Probes.Fill(eye, BitOperations.Log2((uint)size) + 1, capturing: false, visible);
        var bytes = new byte[16 + count * Marshal.SizeOf<GpuReflectionProbe>()];
        MemoryMarshal.Write(bytes, count);
        MemoryMarshal.AsBytes(visible[..count]).CopyTo(bytes.AsSpan(16));
        if (bytes.AsSpan().SequenceEqual(_probesSent)) return;
        ReflectionProbeValues(bytes);
        _probesSent = bytes;
    }

    /// <summary>A new device has none of the pictures; they go up again with the next frame.</summary>
    private static void ForgetReflections() => (_probePicturesUploaded, _probesSent) = (false, []);

    [JSImport("reflectionPictures", "vulturedWeb")]
    private static partial void ReflectionPictures(int size, int count);
    [JSImport("reflectionPicture", "vulturedWeb")]
    private static partial void ReflectionPicture(int layer, int size, byte[] texels);
    [JSImport("reflectionProbes", "vulturedWeb")]
    private static partial void ReflectionProbeValues(byte[] probes);
}
