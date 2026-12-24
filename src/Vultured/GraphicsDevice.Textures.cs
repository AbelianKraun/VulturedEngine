using Silk.NET.Vulkan;

namespace Vultured;

public readonly record struct Ktx2UploadStats(ulong DirectBytes, ulong RgbaBytes, int DirectUploads, int FallbackUploads,
    double LastLoadMilliseconds, float LastGpuMilliseconds);

public sealed unsafe partial class GraphicsDevice
{
    private GpuProfiler? _textureUploadProfiler;
    private readonly FrameTimings _textureUploadTimings = new();
    private const string TextureUploadScope = "KTX2 upload";
    public Ktx2UploadStats TextureUploads { get; private set; }
    /// <summary>What streams the textures of this device.</summary>
    internal TextureStreamer Streaming => field ??= new(this);

    internal void SubmitTextureUpload(Action<CommandBuffer> record)
    {
        var profiler = _textureUploadProfiler ??= new GpuProfiler(this, 1, _textureUploadTimings);
        SubmitAndWait(cmd =>
        {
            profiler.BeginFrame(cmd, 0);
            int scope = profiler.Begin(cmd, TextureUploadScope, includeWarmup: true);
            record(cmd);
            profiler.End(cmd, scope);
            profiler.EndFrame(cmd);
        });
        profiler.Collect(0);
    }

    internal void RecordKtx2(ulong bytes, bool direct, bool compressed, double loadMs)
    {
        var stats = TextureUploads;
        TextureUploads = stats with
        {
            DirectBytes = stats.DirectBytes + (direct ? bytes : 0),
            RgbaBytes = stats.RgbaBytes + (direct ? 0 : bytes),
            DirectUploads = stats.DirectUploads + (direct ? 1 : 0),
            FallbackUploads = stats.FallbackUploads + (compressed && !direct ? 1 : 0),
            LastLoadMilliseconds = loadMs,
            LastGpuMilliseconds = _textureUploadTimings.All.FirstOrDefault(series => series.Name == TextureUploadScope)?.Last ?? 0,
        };
    }

    /// <summary>A streamed texture took more memory, or less.</summary>
    internal void ResizeKtx2(long bytes, bool direct)
    {
        var stats = TextureUploads;
        TextureUploads = direct ? stats with { DirectBytes = (ulong)((long)stats.DirectBytes + bytes) }
            : stats with { RgbaBytes = (ulong)((long)stats.RgbaBytes + bytes) };
    }

    internal void ReleaseKtx2(ulong bytes, bool direct)
    {
        var stats = TextureUploads;
        TextureUploads = direct ? stats with { DirectBytes = stats.DirectBytes - bytes }
            : stats with { RgbaBytes = stats.RgbaBytes - bytes };
    }
}
