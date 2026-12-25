using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>Asks for what an image held right after a draw. The frame is drawn again for it.</summary>
/// <param name="Draw">The draw, from <see cref="FrameReportBuilder.KeyOf"/>.</param>
/// <param name="Slot">The <see cref="FrameTexture.Slot"/> of a texture of the draw, or null for a target.</param>
/// <param name="Target">The place in <see cref="FrameDraw.Targets"/>.</param>
/// <param name="Slice">The layer of an array or a cube, or the depth of a volume.</param>
/// <param name="Taken">Gets the picture on the render thread a few frames later.</param>
/// <param name="Failed">Gets the reason when there is none.</param>
internal sealed record FrameInspection(FrameDrawKey Draw, string? Slot, int Target, int Slice, Action<FramePicture> Taken, Action<string> Failed);

/// <summary>
/// Writes down one frame: the passes the profiler announces and the draws that <see cref="VulkanHooks"/> sees. Given a
/// <see cref="FrameInspection"/> it also copies an image right after a draw, and lets the frame go on as if nothing happened.
/// </summary>
internal sealed unsafe class FrameRecorder(GraphicsDevice gd, CommandBuffer cmd, Extent2D window, PipelineLayout surfaceLayout, FrameInspection? inspection = null) : IDisposable
{
    private const int MaxColors = 4, MaxSets = 4;

    private readonly FrameReportBuilder _builder = new();
    private readonly Dictionary<uint, RenderItem> _items = [];
    private readonly Pipeline[] _pipelines = new Pipeline[2];
    private readonly DescriptorSet[] _sets = new DescriptorSet[2 * MaxSets];
    private readonly bool[] _surfaceSets = new bool[2];
    private readonly RenderingAttachmentInfo[] _colors = new RenderingAttachmentInfo[MaxColors];
    private readonly Dictionary<(DescriptorSet Set, int Index, bool Surface), List<(FrameTexture Texture, BoundImage Image)>> _images = [];
    private readonly List<(int Pass, int Scope)> _timed = [];
    private RenderingAttachmentInfo _depth;
    private RenderingInfo _rendering;
    private bool _rendersDepth, _inside, _busy;
    /// <summary>Whether the draw in progress is a mesh of the scene.</summary>
    private bool _describes;
    private IReadOnlyList<FrameTarget> _targets = [];
    private DrawBatch<RenderItem>? _batch;
    private RenderItem? _previous;
    private FrameReport? _report;
    private GpuBuffer? _readback;
    private ViewInfo? _copied;
    private string? _problem;

    public bool Listens(CommandBuffer commands) => !_busy && commands.Handle == cmd.Handle;

    /// <summary>Starts a pass. <paramref name="scope"/> is its place among the profiler's scopes, or -1 when it is not timed.</summary>
    public int BeginPass(string name, int scope)
    {
        _previous = null;
        var pass = _builder.BeginPass(name);
        if (scope >= 0) _timed.Add((pass, scope));
        return pass;
    }

    public void EndPass(int pass) => _builder.EndPass(pass);
    public int ScopeOf(int pass) => _timed.FirstOrDefault(entry => entry.Pass == pass, (Pass: pass, Scope: -1)).Scope;

    /// <summary>Takes the times once the graphics card is done with the frame.</summary>
    public void Measured(float frame, Func<int, float> scope)
    {
        foreach (var (pass, index) in _timed) _builder.SetTime(pass, scope(index));
        Report.GpuMs = frame;
    }

    public FrameReport Report => _report ??= _builder.Build((int)window.Width, (int)window.Height);

    /// <summary>The item whose data is at <paramref name="instance"/> in the buffer of the view being drawn.</summary>
    public void Place(int instance, in RenderItem item) => _items[(uint)instance] = item;

    /// <summary>The next draw is this batch.</summary>
    public void Describe(in DrawBatch<RenderItem> batch) => _batch = batch;

    // From the hooks. An exception must not reach the native frames below them.

    public void BeginRendering(RenderingInfo* info)
    {
        Guard(() =>
        {
            _rendering = *info;
            for (var i = 0; i < Math.Min(info->ColorAttachmentCount, MaxColors); i++) _colors[i] = info->PColorAttachments[i];
            _rendersDepth = info->PDepthAttachment is not null && info->PDepthAttachment->ImageView.Handle != 0;
            if (_rendersDepth) _depth = *info->PDepthAttachment;
            if (inspection is not null)
            {
                // The pass may be interrupted, so nothing of it may be left unwritten.
                foreach (ref var color in _colors.AsSpan()) Keep(ref color);
                Keep(ref _depth);
            }
            var targets = new List<FrameTarget>();
            for (var i = 0; i < Colors; i++)
                if (_colors[i].ImageView.Handle != 0) targets.Add(Target(_colors[i].ImageView));
            if (_rendersDepth) targets.Add(Target(_depth.ImageView));
            _targets = targets;
            _inside = true;
        });
        if (inspection is not null && _inside && info->ColorAttachmentCount <= MaxColors && info->PStencilAttachment is null) Render(load: false);
        else VulkanHooks.DriverBeginRendering(cmd, info);

        static void Keep(ref RenderingAttachmentInfo attachment)
        {
            if (attachment.StoreOp == AttachmentStoreOp.DontCare) attachment.StoreOp = AttachmentStoreOp.Store;
            // What the pass has not drawn yet would show whatever the memory held.
            if (attachment.LoadOp == AttachmentLoadOp.DontCare) (attachment.LoadOp, attachment.ClearValue) = (AttachmentLoadOp.Clear, default);
        }
    }

    public void EndRendering() => _inside = false;

    public void Bind(PipelineBindPoint point, Pipeline pipeline)
    {
        if ((int)point < _pipelines.Length) _pipelines[(int)point] = pipeline;
    }

    public void Bind(PipelineBindPoint point, PipelineLayout layout, uint first, ReadOnlySpan<DescriptorSet> sets)
    {
        if ((int)point >= _pipelines.Length) return;
        _surfaceSets[(int)point] = layout.Handle == surfaceLayout.Handle;
        for (var i = 0; i < sets.Length && first + i < MaxSets; i++) _sets[(int)point * MaxSets + first + i] = sets[i];
    }

    public void Draw(uint count, uint instances, uint firstInstance) => Guard(() =>
    {
        _describes = _batch is not null;
        var draw = Issued(FrameDrawKind.Draw, out var options);
        draw = draw with { Instances = (int)instances, Triangles = Triangles(options?.Topology ?? PrimitiveTopology.TriangleList, count) * instances, Targets = _targets };
        if (_batch is { } batch)
        {
            draw = Describe(draw, batch, firstInstance, instances);
            _previous = batch.Representative;
            _batch = null;
        }
        else _previous = null;
        Finish(draw, draw.Target.Length > 0 ? draw.Target : draw.Pipeline);
    });

    public void DrawIndirect(uint draws) => Guard(() =>
    {
        _describes = false;
        var draw = Issued(FrameDrawKind.Draw, out _) with { Instances = (int)draws, IsIndirect = true, Targets = _targets };
        Finish(draw, draw.Target);
    });

    public void Dispatch(bool indirect) => Guard(() =>
    {
        _describes = false;
        var written = Images(PipelineBindPoint.Compute).Where(image => image.Image.Type == DescriptorType.StorageImage);
        var draw = Issued(FrameDrawKind.Dispatch, out _) with { IsIndirect = indirect, Targets = [.. written.Select(image => Target(image.Image.View))] };
        Finish(draw, draw.Pipeline);
    });

    public void Copy(Image source, Image target) => Guard(() =>
        Finish(new() { Kind = FrameDrawKind.Copy, Pipeline = source.Handle == target.Handle ? "Mips" : "Copy" }, "Copies"));

    internal static long Triangles(PrimitiveTopology topology, uint count) => topology switch
    {
        PrimitiveTopology.TriangleList or PrimitiveTopology.PatchList => count / 3,
        PrimitiveTopology.TriangleStrip or PrimitiveTopology.TriangleFan => Math.Max(0, (long)count - 2),
        _ => 0,
    };

    private int Colors => (int)Math.Min(_rendering.ColorAttachmentCount, MaxColors);

    private FrameDraw Issued(FrameDrawKind kind, out PipelineOptions? options)
    {
        var point = kind == FrameDrawKind.Dispatch ? PipelineBindPoint.Compute : PipelineBindPoint.Graphics;
        (var name, options) = gd.Objects.Pipeline(_pipelines[(int)point]);
        return new()
        {
            Kind = kind, Pipeline = name, State = options is { } known ? State(known) : null,
            Textures = [.. Images(point).Where(image => image.Image.Type != DescriptorType.StorageImage).Select(image => image.Texture)],
        };
    }

    internal static FrameDrawState State(in PipelineOptions options) => new(
        options.FragmentShader is null ? options.VertexShader : $"{options.VertexShader} + {options.FragmentShader}", options.Blend.ToString(),
        options.DepthCompare?.ToString() ?? "None", options.DepthWrite,
        options.CullMode switch { CullModeFlags.BackBit => "Back", CullModeFlags.FrontBit => "Front", CullModeFlags.None => "None", _ => "Both" },
        options.Topology.ToString(), options.Wireframe);

    private FrameDraw Describe(FrameDraw draw, in DrawBatch<RenderItem> batch, uint firstInstance, uint instances)
    {
        var item = batch.Representative;
        var nodes = new List<Node>();
        for (var i = 0u; i < instances; i++)
            if (_items.TryGetValue(firstInstance + i, out var placed) && NodeOf(placed) is { } node) nodes.Add(node);
        if (nodes.Count == 0 && NodeOf(item) is { } only) nodes.Add(only);
        var settings = nodes.Count > 0 ? nodes[0].MeshRenderer?.Settings : null;
        return draw with
        {
            Nodes = nodes, Mesh = settings?.Mesh, Material = settings?.Material,
            SplitReason = _previous is { } previous ? DrawBatching.SplitReason(previous, item) : null,
            Textures = Textures(draw.Textures, MaterialTextures(item)),
        };

        static Node? NodeOf(in RenderItem item) => item.MotionKey as Node ?? (item.MotionKey as WorldCanvas)?.Node;
    }

    /// <summary>What was bound, with what the material knows of its own textures. That is all of it in a game, where bindings are not tracked.</summary>
    private IReadOnlyList<FrameTexture> Textures(IReadOnlyList<FrameTexture> bound, FrameTexture[] material) => !gd.Objects.Tracking ? material
        : [.. bound.Select(texture => Array.Find(material, map => map.Slot == texture.Slot) is { MissingLevels: > 0 } map ? texture with { MissingLevels = map.MissingLevels } : texture)];

    private static FrameTexture[] MaterialTextures(in RenderItem item) =>
        [.. new[] { (0u, (Texture?)item.Albedo), (1u, item.NormalMap), (2u, item.MetallicRoughnessMap), (4u, item.EmissiveMap) }
            .Where(map => map.Item2 is not null).Select(map => new FrameTexture(MaterialSlot(map.Item1), map.Item2!.Name, map.Item2.Width, map.Item2.Height, MissingLevels: map.Item2.Streaming?.Loaded ?? 0))];

    private static string MaterialSlot(uint binding) => binding switch
    {
        0 => "Base colour", 1 => "Normal map", 2 => "Metallic and roughness", 3 => "Occlusion", 4 => "Emission", _ => $"Material {binding}",
    };

    /// <summary>Names for what every surface can read, from <see cref="Renderer.FrameBindings"/>.</summary>
    private static string FrameSlot(uint binding) => binding switch
    {
        1 => "Sun shadows", 6 => "Opaque scene", 7 => "Sky reflections", 8 => "Sky light", 9 => "BRDF table", 10 => "Light images", 11 => "Light cubes",
        12 => "Area light tables", 13 => "Scene depth", 16 => "Sky", 19 => "Fog", 20 => "Ambient occlusion", 21 => "Screen-space reflections", 22 => "Precipitation depth", 28 => "Ray-traced reflections",
        29 => "Local shadows", 32 => "Decal colours", 33 => "Decal normals", 34 => "Projector shadows", 40 => "Reflection probes", 42 => "Cloud shadows", 43 => "Ground marks",
        _ => $"Scene {binding}",
    };

    private IEnumerable<(FrameTexture Texture, BoundImage Image)> Images(PipelineBindPoint point)
    {
        if (!gd.Objects.Tracking) return [];
        var found = new List<(FrameTexture, BoundImage)>();
        // Only a mesh is sure to have a material in set 1.
        var surface = _describes && _surfaceSets[(int)point];
        // The material's textures are what one looks for first.
        foreach (var index in new[] { 1, 2, 3, 0 })
        {
            var set = _sets[(int)point * MaxSets + index];
            if (set.Handle == 0) continue;
            var key = (set, index, surface);
            if (!_images.TryGetValue(key, out var images)) _images.Add(key, images = Read(set, index, surface));
            found.AddRange(images);
        }
        return found;
    }

    private List<(FrameTexture, BoundImage)> Read(DescriptorSet set, int index, bool surface)
    {
        var images = new List<(FrameTexture, BoundImage)>();
        foreach (var (binding, element, image) in gd.Objects.Images(set))
            // A one-pixel stand-in is what the shader reads where nothing is set.
            if (gd.Objects.View(image.View) is { } view && !view.Name.StartsWith(Texture.SolidName, StringComparison.Ordinal))
                images.Add((new(Slot(binding) + (element > 0 ? $"[{element}]" : ""), view.Name, (int)view.Extent.Width, (int)view.Extent.Height, view.Format.ToString()), image));
        return images;

        string Slot(uint binding) => (surface, index) switch
        {
            (true, 0) => FrameSlot(binding), (true, 1) => MaterialSlot(binding), _ => $"set {index}, binding {binding}",
        };
    }

    private FrameTarget Target(ImageView view) => gd.Objects.View(view) is { } info
        ? new(info.Name, (int)info.Extent.Width, (int)info.Extent.Height, info.Format.ToString(), info.IsDepth, (int)info.Samples)
        : new("Unnamed image", (int)_rendering.RenderArea.Extent.Width, (int)_rendering.RenderArea.Extent.Height);

    private void Finish(FrameDraw draw, string fallback)
    {
        var key = _builder.Add(draw, fallback);
        if (inspection is null || _copied is not null || key != inspection.Draw) return;
        _busy = true;
        try { Inspect(inspection, draw.Kind); }
        finally { _busy = false; }
    }

    // Copying an image out in the middle of the frame.

    private void Inspect(FrameInspection asked, FrameDrawKind kind)
    {
        if (!gd.Objects.Tracking) throw new InvalidOperationException("The application was started without the frame debugger, so its images cannot be read.");
        var point = kind == FrameDrawKind.Dispatch ? PipelineBindPoint.Compute : PipelineBindPoint.Graphics;
        ImageView view;
        ImageLayout layout;
        if (asked.Slot is { } slot)
            (view, layout) = Images(point).Where(image => image.Texture.Slot == slot).Select(image => (image.Image.View, image.Image.Layout)).FirstOrDefault();
        else if (kind == FrameDrawKind.Dispatch)
            (view, layout) = Images(point).Where(image => image.Image.Type == DescriptorType.StorageImage).Select(image => (image.Image.View, image.Image.Layout))
                .ElementAtOrDefault(asked.Target);
        else
        {
            var attachments = _colors.Take(Colors).Where(color => color.ImageView.Handle != 0).ToList();
            if (_rendersDepth) attachments.Add(_depth);
            (view, layout) = kind == FrameDrawKind.Copy ? default : attachments.Select(target => (target.ImageView, target.ImageLayout)).ElementAtOrDefault(asked.Target);
        }
        var info = gd.Objects.View(view) ?? throw new InvalidOperationException("The draw no longer has this image. Capture the frame again.");
        var inside = _inside;
        if (inside) VulkanHooks.DriverEndRendering(cmd);
        try
        {
            Barrier();
            if (info.Samples == SampleCountFlags.Count1Bit) Read(info, layout, asked.Slice);
            else
            {
                var drawn = info.IsDepth ? ImageLayout.DepthAttachmentOptimal : ImageLayout.ColorAttachmentOptimal;
                var now = LayoutNow(info.Image, info.Range, layout);
                if (now != drawn) Move(info.Image, info.Range, now, drawn);
                using var resolved = Resolve(view, info, drawn);
                if (now != drawn) Move(info.Image, info.Range, drawn, now);
                Read(info with { Image = resolved.Image, Range = new(info.Range.AspectMask, 0, 1, 0, 1), Samples = SampleCountFlags.Count1Bit }, drawn, 0);
            }
            _copied = info;
        }
        finally
        {
            Barrier();
            if (inside) Render(load: true);
        }
    }

    /// <summary>Begins the pass in progress with its own attachments, or takes it up again after an interruption.</summary>
    private void Render(bool load)
    {
        var colors = stackalloc RenderingAttachmentInfo[MaxColors];
        for (var i = 0; i < MaxColors; i++)
        {
            colors[i] = _colors[i];
            if (load) colors[i].LoadOp = AttachmentLoadOp.Load;
        }
        var depth = _depth;
        if (load) depth.LoadOp = AttachmentLoadOp.Load;
        var info = _rendering;
        info.PColorAttachments = colors;
        info.PDepthAttachment = _rendersDepth ? &depth : null;
        VulkanHooks.DriverBeginRendering(cmd, &info);
    }

    /// <summary>Averages the samples of a colour, or takes the first of a depth, with a pass that draws nothing.</summary>
    private RenderTarget Resolve(ImageView view, ViewInfo info, ImageLayout layout)
    {
        var target = info.IsDepth ? RenderTarget.Depth(gd, info.Extent, SampleCountFlags.Count1Bit, "Inspected depth")
            : RenderTarget.SampledColor(gd, info.Extent, info.Format, "Inspected colour", copySource: true);
        target.BeginWrite(cmd);
        var attachment = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo, ImageView = view, ImageLayout = layout, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store,
            ResolveMode = info.IsDepth ? ResolveModeFlags.SampleZeroBit : ResolveModeFlags.AverageBit, ResolveImageView = target.View, ResolveImageLayout = layout,
        };
        var rendering = new RenderingInfo { SType = StructureType.RenderingInfo, RenderArea = new(default, info.Extent), LayerCount = 1 };
        if (info.IsDepth) rendering.PDepthAttachment = &attachment;
        else
        {
            rendering.ColorAttachmentCount = 1;
            rendering.PColorAttachments = &attachment;
        }
        VulkanHooks.DriverBeginRendering(cmd, &rendering);
        VulkanHooks.DriverEndRendering(cmd);
        Barrier();
        return target;
    }

    private void Read(ViewInfo info, ImageLayout layout, int slice)
    {
        var volume = info.Depth > 1;
        var slices = volume ? info.Depth : info.Range.LayerCount == Vk.RemainingArrayLayers ? 1 : info.Range.LayerCount;
        if (slice < 0 || slice >= slices) throw new InvalidOperationException($"The image has {slices} layers.");
        var range = new ImageSubresourceRange(info.Range.AspectMask, info.Range.BaseMipLevel, 1, volume ? 0 : info.Range.BaseArrayLayer + (uint)slice, 1);
        layout = LayoutNow(info.Image, range, layout);
        var layers = new ImageSubresourceLayers(range.AspectMask, range.BaseMipLevel, range.BaseArrayLayer, 1);
        var extent = info.Extent;
        var readback = new GpuBuffer(gd, (ulong)extent.Width * extent.Height * (ulong)FramePicture.BytesPerPixel(info.IsDepth), BufferUsageFlags.TransferDstBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "Frame debugger readback");
        // Its owner before anything can fail, so that it is freed.
        _readback = readback;
        if (!info.IsDepth) CheckBlit(info.Format);
        Move(info.Image, range, layout, ImageLayout.TransferSrcOptimal);
        var region = new BufferImageCopy { ImageSubresource = layers, ImageExtent = new(extent.Width, extent.Height, 1) };
        if (info.IsDepth) gd.Vk.CmdCopyImageToBuffer(cmd, info.Image, ImageLayout.TransferSrcOptimal, readback.Handle, 1, in region);
        else
        {
            // A blit turns every format, compressed ones too, into the same half floats.
            using var floats = RenderTarget.CaptureImage(gd, extent, RenderTarget.HdrFormat);
            floats.BeginCopyInto(cmd);
            region.ImageSubresource = new(ImageAspectFlags.ColorBit, 0, 0, 1);
            var blit = new ImageBlit { SrcSubresource = layers, DstSubresource = region.ImageSubresource };
            blit.SrcOffsets[0] = new(0, 0, volume ? slice : 0);
            blit.SrcOffsets[1] = new((int)extent.Width, (int)extent.Height, volume ? slice + 1 : 1);
            blit.DstOffsets[1] = new((int)extent.Width, (int)extent.Height, 1);
            gd.Vk.CmdBlitImage(cmd, info.Image, ImageLayout.TransferSrcOptimal, floats.Image, ImageLayout.TransferDstOptimal, 1, in blit, Filter.Nearest);
            floats.BeginCopyFrom(cmd);
            gd.Vk.CmdCopyImageToBuffer(cmd, floats.Image, ImageLayout.TransferSrcOptimal, readback.Handle, 1, in region);
        }
        Move(info.Image, range, ImageLayout.TransferSrcOptimal, layout);
    }

    private ImageLayout LayoutNow(Image image, ImageSubresourceRange range, ImageLayout stated) =>
        gd.Objects.Layout(image, range.BaseMipLevel, range.BaseArrayLayer, stated) is var layout and not ImageLayout.Undefined
            ? layout : throw new InvalidOperationException("Nothing has been written to this image yet.");

    private void CheckBlit(Format format)
    {
        gd.Vk.GetPhysicalDeviceFormatProperties(gd.PhysicalDevice, format, out var properties);
        var name = format.ToString();
        if ((properties.OptimalTilingFeatures & FormatFeatureFlags.BlitSrcBit) == 0 || name.Contains("Uint", StringComparison.Ordinal) || name.Contains("Sint", StringComparison.Ordinal))
            throw new InvalidOperationException($"An image in the format {name} cannot be shown.");
    }

    private void Move(Image image, ImageSubresourceRange range, ImageLayout from, ImageLayout to) => ImageCommands.Transition(gd.Vk, cmd, image, range, from, to,
        PipelineStageFlags2.AllCommandsBit, AccessFlags2.MemoryWriteBit, PipelineStageFlags2.AllCommandsBit, AccessFlags2.MemoryReadBit | AccessFlags2.MemoryWriteBit);

    /// <summary>Whatever comes next waits for all that was recorded so far.</summary>
    private void Barrier()
    {
        var barrier = new MemoryBarrier2(StructureType.MemoryBarrier2, null, PipelineStageFlags2.AllCommandsBit, AccessFlags2.MemoryWriteBit,
            PipelineStageFlags2.AllCommandsBit | PipelineStageFlags2.HostBit, AccessFlags2.MemoryReadBit | AccessFlags2.MemoryWriteBit | AccessFlags2.HostReadBit);
        var dependency = new DependencyInfo(StructureType.DependencyInfo, memoryBarrierCount: 1, pMemoryBarriers: &barrier);
        gd.Vk.CmdPipelineBarrier2(cmd, in dependency);
    }

    /// <summary>Hands out the picture. The graphics card must be done with the frame.</summary>
    public void Deliver()
    {
        if (inspection is null) return;
        if (_copied is { } info && _readback is { } readback)
            inspection.Taken(new(info.Name, info.Format.ToString(), (int)info.Extent.Width, (int)info.Extent.Height, info.IsDepth,
                new ReadOnlySpan<byte>(readback.Map(), (int)readback.Size).ToArray()));
        else inspection.Failed(_problem ?? "The frame no longer has this draw. Capture it again.");
    }

    public void Dispose() => _readback?.Dispose();

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception error)
        {
            if (_problem is null) Log.Warning($"Frame capture: {error.Message}");
            _problem ??= error.Message;
        }
    }
}
