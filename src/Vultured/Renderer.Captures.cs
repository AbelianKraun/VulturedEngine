using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>A picture asked of the renderer. The size may be cut to what the graphics card holds.</summary>
internal sealed class PictureShot
{
    public required int Width { get; set; }
    public required int Height { get; set; }
    public bool Supersampled { get; set; }
    public bool IncludeHud { get; init; }
    /// <summary>Draws over the picture, in units of a canvas of its size; null for nothing.</summary>
    public Action<Canvas2D>? Overlay { get; init; }
    /// <summary>Takes the pixels on the render thread and gives the buffer back with <see cref="Readback.Release"/> from any.</summary>
    public required Action<Readback> Taken { get; init; }
    public required Action<string> Failed { get; init; }
}

/// <summary>Takes frames for a clip. The renderer asks it once per frame, on the render thread.</summary>
internal interface IFrameSink
{
    int Width { get; }
    int Height { get; }
    bool IncludeHud { get; }
    /// <summary>Whether the frame being drawn belongs in the clip, and its number there.</summary>
    bool Wants(out long index);
    /// <summary>A buffer for a frame, or null when all are in use and the frame is dropped.</summary>
    Readback? Rent();
    /// <summary>The graphics card has filled the buffer.</summary>
    void Taken(Readback pixels, long index);
    /// <summary>Tells how long a frame of the clip held the render thread, in ticks of <see cref="System.Diagnostics.Stopwatch"/>.</summary>
    void Spent(long ticks);
}

/// <summary>Memory the graphics card copies a picture to: tightly packed RGBA rows, the top one first.</summary>
internal sealed unsafe class Readback(GraphicsDevice gd, int width, int height, Action<Readback>? release = null) : IClipFrame, IDisposable
{
    private const MemoryPropertyFlags Visible = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
    // The CPU reads every pixel back, which is very slow from memory it does not cache.
    private readonly GpuBuffer _buffer = new(gd, (ulong)width * (ulong)height * 4, BufferUsageFlags.TransferDstBit,
        gd.HasMemoryType(Visible | MemoryPropertyFlags.HostCachedBit) ? Visible | MemoryPropertyFlags.HostCachedBit : Visible, "Capture readback");

    public int Width => width;
    public int Height => height;
    internal GpuBuffer Buffer => _buffer;
    public ReadOnlySpan<byte> Span => new(_buffer.Map(), checked(width * height * 4));

    public void Release() => release?.Invoke(this);
    public void Dispose() => _buffer.Dispose();
}

// Pictures larger than the window and the frames of clips. A picture replaces the window as the end of the render chain
// for a few frames, so it holds everything the game's picture does; the window shows it shrunk meanwhile.
public sealed unsafe partial class Renderer
{
    /// <summary>Frames a picture of another size is drawn for, so that fog, clouds and screen-space effects fill their history.</summary>
    private const int SettleFrames = 8;
    private const Format CaptureFormat = Format.R8G8B8A8Srgb;

    private readonly Queue<PictureShot> _shots = [];
    private readonly List<(IFrameSink Sink, RenderTarget Image)> _sinks = [];
    private readonly List<(int Frame, Readback Pixels, Action<Readback> Taken)> _readbacks = [];
    private PictureShot? _shot;
    private ViewTexture? _shotTarget;
    private int _shotFrames;
    private Canvas2D? _shotCanvas;

    /// <summary>Creates the canvas that draws frames and logos into pictures.</summary>
    internal Func<Format, Canvas2D>? CreateShotCanvas { get; set; }

    internal void TakePicture(PictureShot shot) => _shots.Enqueue(shot);

    internal void AddSink(IFrameSink sink) =>
        _sinks.Add((sink, RenderTarget.CaptureImage(_gd, new((uint)sink.Width, (uint)sink.Height), CaptureFormat)));

    /// <summary>Stops asking the sink for frames. Those under way still arrive.</summary>
    internal void RemoveSink(IFrameSink sink)
    {
        var index = _sinks.FindIndex(entry => entry.Sink == sink);
        if (index < 0) return;
        _sinks[index].Image.Dispose();
        _sinks.RemoveAt(index);
    }

    /// <summary>Where the game's picture ends while a picture of its own size is drawn, or null for the window or the editor's view.</summary>
    private RenderTarget? ShotTarget => _shotTarget?.GetTarget(_gd);
    /// <summary>The same when the game draws into the window itself.</summary>
    private RenderTarget? WindowShot => CanvasInViewOnly ? null : ShotTarget;
    private Extent2D OutputExtent => WindowShot?.Extent ?? _swapchain.Extent;

    /// <summary>Starts the next picture. Runs before the frame sizes its targets.</summary>
    private void BeginShot(ReadOnlySpan<View> views)
    {
        if (_shot is not null || !_shots.TryDequeue(out var shot)) return;
        var screen = _swapchain.Extent;
        var scaled = false;
        if (CanvasInViewOnly)
        {
            ViewTexture? game = null;
            foreach (var view in views)
                if (view.ShowCanvas) game = view.Target;
            if (game is null)
            {
                shot.Failed("The game's view is closed, so there is no picture to take.");
                return;
            }
            screen = new((uint)game.Width, (uint)game.Height);
        }
        else scaled = !_pictureExtent.Equals(screen);
        (_shot, _shotFrames) = (shot, 1);
        if (shot.IncludeHud) return;
        var same = shot.Width == screen.Width && shot.Height == screen.Height;
        if (same && !shot.Supersampled && !scaled) return;
        try
        {
            FitMemory(shot);
            var factor = shot.Supersampled ? 2 : 1;
            _shotTarget = new ViewTexture(_gd, _swapchain.Format, shot.Width * factor, shot.Height * factor, "Picture", copySource: true);
            _shotFrames = SettleFrames;
        }
        catch (VulkanException error)
        {
            _shot = null;
            shot.Failed($"The picture of {shot.Width}x{shot.Height} could not be drawn: {error.Message}");
        }
    }

    /// <summary>Gives up supersampling first and then size, so that the picture's targets leave room for the scene.</summary>
    private void FitMemory(PictureShot shot)
    {
        _vk.GetPhysicalDeviceProperties(_gd.PhysicalDevice, out var properties);
        _vk.GetPhysicalDeviceMemoryProperties(_gd.PhysicalDevice, out var memory);
        ulong heap = 0;
        for (var index = 0; index < memory.MemoryHeapCount; index++)
            if ((memory.MemoryHeaps[index].Flags & MemoryHeapFlags.DeviceLocalBit) != 0) heap = Math.Max(heap, memory.MemoryHeaps[index].Size);
        var (width, height, supersampled) = PictureLimits.Fit(shot.Width, shot.Height, shot.Supersampled,
            (int)properties.Limits.MaxImageDimension2D, PictureLimits.Pixels(heap, (int)_samples));
        if (width != shot.Width || height != shot.Height)
            Log.Warning($"A picture of {shot.Width}x{shot.Height} needs more graphics memory than there is: it becomes {width}x{height}.");
        else if (supersampled != shot.Supersampled)
            Log.Warning($"A supersampled picture of {width}x{height} needs more graphics memory than there is: it is drawn at its own size.");
        (shot.Width, shot.Height, shot.Supersampled) = (width, height, supersampled);
    }

    /// <summary>Hands out what the graphics card copied in the last frame of this slot, whose fence has signalled.</summary>
    private void DeliverReadbacks(int frame)
    {
        for (var index = 0; index < _readbacks.Count;)
        {
            var (slot, pixels, taken) = _readbacks[index];
            if (slot != frame)
            {
                index++;
                continue;
            }
            _readbacks.RemoveAt(index);
            taken(pixels);
        }
    }

    /// <summary>Waits for the frames under way and hands out what they copied. For the end of the application.</summary>
    internal void FlushCaptures()
    {
        _gd.WaitIdle();
        for (var frame = 0; frame < FramesInFlight; frame++) DeliverReadbacks(frame);
        while (_shots.TryDequeue(out var shot)) shot.Failed("The game ended before the picture was taken.");
        if (_shot is { } unfinished) unfinished.Failed("The game ended before the picture was taken.");
        EndShot();
    }

    private void DisposeCaptures()
    {
        EndShot();
        foreach (var (_, pixels, _) in _readbacks) pixels.Dispose();
        _readbacks.Clear();
        foreach (var (_, image) in _sinks) image.Dispose();
        _sinks.Clear();
        _shotCanvas?.Dispose();
        _shotCanvas = null;
    }

    private void EndShot()
    {
        _shotTarget?.Dispose();
        (_shot, _shotTarget) = (null, null);
    }

    /// <summary>
    /// Copies the game's picture for the captures that want it without the HUD, or with it when the canvas has been drawn.
    /// <paramref name="image"/> is in the colour attachment layout before and after.
    /// </summary>
    private void RecordCaptures(CommandBuffer cmd, Image image, Extent2D extent, bool hud)
    {
        if (_shot is { } shot && shot.IncludeHud == hud && --_shotFrames <= 0)
        {
            var scope = _profiler.Begin(cmd, "Picture capture");
            RecordShot(cmd, shot, hud ? null : ShotTarget, image, extent);
            _profiler.End(cmd, scope);
            _shot = null;
        }
        foreach (var (sink, picture) in _sinks)
        {
            if (sink.IncludeHud != hud || !sink.Wants(out var index)) continue;
            var began = System.Diagnostics.Stopwatch.GetTimestamp();
            if (sink.Rent() is not { } pixels) continue;
            var scope = _profiler.Begin(cmd, "Clip capture");
            if (hud || ShotTarget is not { } drawn) Shrink(cmd, image, extent, picture);
            else ShrinkTarget(cmd, drawn, picture);
            Read(cmd, picture, pixels);
            _profiler.End(cmd, scope);
            _readbacks.Add((_frameIndex, pixels, taken => sink.Taken(taken, index)));
            sink.Spent(System.Diagnostics.Stopwatch.GetTimestamp() - began);
        }
    }

    private void RecordShot(CommandBuffer cmd, PictureShot shot, RenderTarget? drawn, Image image, Extent2D extent)
    {
        var picture = RenderTarget.CaptureImage(_gd, new((uint)shot.Width, (uint)shot.Height), CaptureFormat);
        if (drawn is not null) ShrinkTarget(cmd, drawn, picture);
        else Shrink(cmd, image, extent, picture);
        if (shot.Overlay is { } overlay && CreateShotCanvas is { } create)
        {
            var canvas = _shotCanvas ??= create(CaptureFormat);
            canvas.BeginFrame();
            canvas.SetFrameSize(new(shot.Width, shot.Height));
            overlay(canvas);
            _gd.RecordTextureUpdates(cmd, _frameIndex); // Characters the overlay is the first to show.
            picture.BeginWrite(cmd, keepContents: true);
            canvas.Record(cmd, _frameIndex, picture.Image, picture.View, picture.Extent);
        }
        var pixels = new Readback(_gd, shot.Width, shot.Height, static done => done.Dispose());
        Read(cmd, picture, pixels);
        picture.Dispose();
        _readbacks.Add((_frameIndex, pixels, shot.Taken));
    }

    private void ShrinkTarget(CommandBuffer cmd, RenderTarget source, RenderTarget picture)
    {
        source.BeginWrite(cmd, keepContents: true);
        Shrink(cmd, source.Image, source.Extent, picture);
        source.BeginRead(cmd);
    }

    /// <summary>Copies an image into <paramref name="picture"/>, filtered, with black bars where the shapes differ.</summary>
    private void Shrink(CommandBuffer cmd, Image source, Extent2D from, RenderTarget picture)
    {
        var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
        var layers = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1);
        ImageCommands.Transition(_vk, cmd, source, range, ImageLayout.ColorAttachmentOptimal, ImageLayout.TransferSrcOptimal,
            PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit,
            PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit);
        picture.BeginCopyInto(cmd);
        var (x, y, width, height) = PictureLimits.Fit((int)from.Width, (int)from.Height, (int)picture.Extent.Width, (int)picture.Extent.Height);
        if (width != picture.Extent.Width || height != picture.Extent.Height)
        {
            var black = new ClearColorValue(0f, 0f, 0f, 1f);
            _vk.CmdClearColorImage(cmd, picture.Image, ImageLayout.TransferDstOptimal, in black, 1, in range);
            var written = new MemoryBarrier2(StructureType.MemoryBarrier2, null, PipelineStageFlags2.AllTransferBit,
                AccessFlags2.TransferWriteBit, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
            var dependency = new DependencyInfo(StructureType.DependencyInfo, memoryBarrierCount: 1, pMemoryBarriers: &written);
            _vk.CmdPipelineBarrier2(cmd, in dependency);
        }
        var blit = new ImageBlit { SrcSubresource = layers, DstSubresource = layers };
        blit.SrcOffsets[1] = new((int)from.Width, (int)from.Height, 1);
        blit.DstOffsets[0] = new(x, y, 0);
        blit.DstOffsets[1] = new(x + width, y + height, 1);
        // Between two sRGB images the filter averages light, so a picture of half the size is the exact mean of four pixels.
        _vk.CmdBlitImage(cmd, source, ImageLayout.TransferSrcOptimal, picture.Image, ImageLayout.TransferDstOptimal, 1, in blit,
            width == from.Width && height == from.Height ? Filter.Nearest : Filter.Linear);
        ImageCommands.Transition(_vk, cmd, source, range, ImageLayout.TransferSrcOptimal, ImageLayout.ColorAttachmentOptimal,
            PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit,
            PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentReadBit | AccessFlags2.ColorAttachmentWriteBit);
    }

    private void Read(CommandBuffer cmd, RenderTarget picture, Readback pixels)
    {
        picture.BeginCopyFrom(cmd);
        var region = new BufferImageCopy
        {
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageExtent = new Extent3D(picture.Extent.Width, picture.Extent.Height, 1),
        };
        _vk.CmdCopyImageToBuffer(cmd, picture.Image, ImageLayout.TransferSrcOptimal, pixels.Buffer.Handle, 1, in region);
        var readable = new MemoryBarrier2(StructureType.MemoryBarrier2, null, PipelineStageFlags2.AllTransferBit,
            AccessFlags2.TransferWriteBit, PipelineStageFlags2.HostBit, AccessFlags2.HostReadBit);
        var dependency = new DependencyInfo(StructureType.DependencyInfo, memoryBarrierCount: 1, pMemoryBarriers: &readable);
        _vk.CmdPipelineBarrier2(cmd, in dependency);
    }
}
