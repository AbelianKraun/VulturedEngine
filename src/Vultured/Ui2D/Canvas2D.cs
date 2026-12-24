using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Silk.NET.Windowing;
using Vultured.Ui;
using Image = Silk.NET.Vulkan.Image;

namespace Vultured;

/// <summary>
/// Immediate-mode 2D drawing in logical units (window units), with the origin at the top left and Y pointing down.
/// On a high-DPI display one unit is <see cref="Scale"/> framebuffer pixels, and text is rasterized at that scale.
/// Call the Draw methods from <c>OnUpdate</c>; the frame's shapes are batched into one vertex buffer
/// and drawn over the tone-mapped picture, under the debug UI. Colours are sRGB, non-premultiplied, 0..1.
/// <see cref="PushClip"/> limits drawing to a rectangle (a Vulkan scissor per batch).
/// </summary>
public sealed unsafe class Canvas2D : IGuiCanvas, IDisposable
{
    private const int MaxTextures = 64;

    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex2D
    {
        public Vector2 Position;
        public Vector2 Uv;
        public uint Color; // RGBA8, red in the lowest byte.
    }

    private struct Batch
    {
        public DescriptorSet Set;
        public ViewTexture? ViewTexture;
        public bool Backdrop;
        public int FirstVertex;
        public int VertexCount;
        public Vector4 Clip; // Logical units: min X, min Y, max X, max Y.
    }

    private static readonly Vector4 NoClip = new(float.NegativeInfinity, float.NegativeInfinity, float.PositiveInfinity, float.PositiveInfinity);

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly IWindow _window;
    private readonly byte[] _fontData;
    private BakedFont _font;
    private Texture _atlas;
    private readonly DescriptorSetLayout _setLayout;
    private readonly DescriptorPool _descriptorPool;
    private readonly DescriptorSet _atlasSet;
    private readonly PipelineLayout _pipelineLayout;
    private readonly Pipeline _pipeline;
    private readonly GpuBuffer?[] _vertexBuffers;
    private readonly Dictionary<Texture, DescriptorSet> _imageSets = [];
    private readonly List<DescriptorSet>?[] _viewSets;
    private readonly DescriptorSet[] _backdropSets;
    internal bool WantsBackdrop { get; private set; }
    private readonly Dictionary<ViewTexture, DescriptorSet> _frameViewSets = [];
    private DescriptorPool _viewPool;
    private readonly List<Vertex2D> _vertices = [];
    private readonly List<Batch> _batches = [];
    private readonly TextBlock _block = new();
    private readonly TextPages _pages = new();
    private readonly Dictionary<Texture, DescriptorSet> _pageSets = [];
    private readonly Stack<DescriptorSet> _freePageSets = [];
    private readonly Stack<Vector4> _clips = [];
    private Vector4 _clip = NoClip;

    /// <summary>Size of the drawing surface in logical units, updated at the start of each frame.</summary>
    public Vector2 Size { get; private set; }

    /// <summary>Framebuffer pixels per logical unit: above 1 on high-DPI displays. Updated at the start of each frame.</summary>
    public float Scale { get; private set; } = 1f;

    /// <summary>Metrics of the text font, in units of the text size.</summary>
    public IFontMetrics Font => _font;

    // World canvases draw with the same font and layouts.
    internal BakedFont BakedFont => _font;
    internal Texture Atlas => _atlas;
    internal PipelineLayout PipelineLayout => _pipelineLayout;

    /// <param name="fontPath">TrueType file to bake, or null to use the first font found in the system font folder.</param>
    internal Canvas2D(GraphicsDevice gd, IWindow window, Format outputFormat, int framesInFlight, string? fontPath = null)
    {
        _gd = gd;
        _vk = gd.Vk;
        _window = window;
        _vertexBuffers = new GpuBuffer?[framesInFlight];
        _viewSets = new List<DescriptorSet>?[framesInFlight];
        _backdropSets = new DescriptorSet[framesInFlight];

        fontPath ??= SystemFonts.FindDefault();
        _fontData = File.ReadAllBytes(fontPath);
        Scale = QueryScale();
        _font = BakeFont();
        Log.Info($"Canvas2D: font {Path.GetFileName(fontPath)}, scale {Scale:0.##}, {_font.Width}x{_font.Height} atlas");
        // Coverage lives in alpha, so the atlas is data, not a colour image.
        _atlas = new Texture(gd, _font.Width, _font.Height, _font.Pixels, srgb: false);

        var binding = new DescriptorSetLayoutBinding
        {
            Binding = 0,
            DescriptorType = DescriptorType.CombinedImageSampler,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.FragmentBit,
        };
        var setLayoutInfo = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 1,
            PBindings = &binding,
        };
        _vk.CreateDescriptorSetLayout(gd.Device, in setLayoutInfo, null, out _setLayout)
            .ThrowOnError("vkCreateDescriptorSetLayout");

        var capacity = MaxTextures + GlyphPages.MaxPages + (uint)framesInFlight;
        var poolSize = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, capacity);
        var poolInfo = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = capacity,
            PoolSizeCount = 1,
            PPoolSizes = &poolSize,
        };
        _vk.CreateDescriptorPool(gd.Device, in poolInfo, null, out _descriptorPool)
            .ThrowOnError("vkCreateDescriptorPool");
        _atlasSet = CreateSet(_atlas);

        var setLayout = _setLayout;
        var pushConstants = new PushConstantRange(ShaderStageFlags.VertexBit, 0, (uint)sizeof(Vector4));
        var layoutInfo = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &setLayout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &pushConstants,
        };
        _vk.CreatePipelineLayout(gd.Device, in layoutInfo, null, out _pipelineLayout)
            .ThrowOnError("vkCreatePipelineLayout");
        // The vertex layout (2D position, texture coordinate, packed colour) is the same one ImGui uses.
        _pipeline = PipelineFactory.Create(gd, _pipelineLayout, new PipelineOptions(
            "canvas.vert", "canvas.frag", VertexInput.ImGui, outputFormat, Blend: BlendMode.Alpha));
    }

    /// <summary>Framebuffer pixels per window unit. Keeps the last scale while the window is minimized.</summary>
    private float QueryScale()
    {
        var window = _window.Size;
        var framebuffer = _window.FramebufferSize;
        if (window.X <= 0 || framebuffer.X <= 0) return Scale;
        return (float)framebuffer.X / window.X;
    }

    /// <summary>Rasterizes the font at the default sizes times the current scale.</summary>
    private BakedFont BakeFont() =>
        new(_fontData, [.. BakedFont.DefaultSizes.Select(s => Math.Max(4, (int)MathF.Round(s * Scale)))]);

    /// <summary>Replaces the atlas with one rasterized at the new scale. Waits for the GPU, as frames in flight may still read the old one.</summary>
    private void Rebake()
    {
        _vk.DeviceWaitIdle(_gd.Device);
        _font.Dispose();
        _font = BakeFont();
        foreach (var set in _pageSets.Values) _freePageSets.Push(set);
        _pageSets.Clear();
        _atlas.Dispose();
        _atlas = new Texture(_gd, _font.Width, _font.Height, _font.Pixels, srgb: false);
        WriteSet(_atlasSet, _atlas);
        Log.Info($"Canvas2D: scale {Scale:0.##}, {_font.Width}x{_font.Height} atlas");
    }

    /// <summary>Measures text as <see cref="DrawText"/> would lay it out. Returns width and height in logical units.</summary>
    public Vector2 MeasureText(string text, float size, float maxWidth = float.PositiveInfinity)
    {
        TextLayout.Layout(_block, _font, text, size, maxWidth);
        return new Vector2(_block.Width, _block.Height);
    }

    /// <summary>
    /// Draws text. <paramref name="position"/> is the top left of the text for <see cref="TextAlign.Left"/>, the
    /// middle of its top edge for <see cref="TextAlign.Center"/> and the top right for <see cref="TextAlign.Right"/>.
    /// With a finite <paramref name="maxWidth"/> lines wrap, and the box is that wide. Sizes are pixels of
    /// font height in logical units; the font is baked at a few sizes (times <see cref="Scale"/>), so sizes between them are scaled from the nearest.
    /// </summary>
    public void DrawText(string text, Vector2 position, float size, Vector4 color,
        TextAlign align = TextAlign.Left, float maxWidth = float.PositiveInfinity)
    {
        TextLayout.Layout(_block, _font, text, size, maxWidth, align);
        var boxWidth = float.IsFinite(maxWidth) ? maxWidth : _block.Width;
        var originX = position.X - align switch
        {
            TextAlign.Center => boxWidth / 2,
            TextAlign.Right => boxWidth,
            _ => 0f,
        };

        var sizeIndex = _font.NearestSizeIndex(size * Scale);
        var ratio = size * Scale / _font.Sizes[sizeIndex];
        var packed = Pack(color);
        foreach (var page in _pages.Of(_block, _font, sizeIndex))
        {
            BeginBatch(page is null ? _atlasSet : PageSet(page));
            foreach (var placed in _block.Glyphs)
            {
                if (!_font.TryGetGlyph(sizeIndex, placed.Rune, out var glyph) || glyph.Width == 0 || glyph.Page != page) continue;
                // Whole framebuffer pixels keep glyph edges sharp at the baked size.
                var x = MathF.Round((originX + placed.X) * Scale + glyph.OffsetX * ratio);
                var y = MathF.Round((position.Y + placed.Y) * Scale + glyph.OffsetY * ratio);
                AddQuad(new Vector2(x, y) / Scale, new Vector2(x + glyph.Width * ratio, y + glyph.Height * ratio) / Scale,
                    new Vector2(glyph.U0, glyph.V0), new Vector2(glyph.U1, glyph.V1), packed);
            }
        }
    }

    public void DrawRect(Vector2 position, Vector2 size, Vector4 color)
    {
        var uv = new Vector2(_font.WhiteUv.U, _font.WhiteUv.V);
        BeginBatch(_atlasSet);
        AddQuad(position, position + size, uv, uv, Pack(color));
    }

    /// <summary>Draws a texture stretched over a rectangle. <paramref name="tint"/> multiplies its colour. The texture must outlive the frames drawn with it.</summary>
    /// <param name="uv">Sub-rectangle of the texture as (left, top, right, bottom) in 0..1. Defaults to the whole image.</param>
    public void DrawImage(Texture texture, Vector2 position, Vector2 size, Vector4? tint = null, Vector4? uv = null)
    {
        if (!_imageSets.TryGetValue(texture, out var set))
            _imageSets[texture] = set = CreateSet(texture);
        AddImage(set, null, position, size, tint, uv);
    }

    /// <summary>Draws the current output of a view, including changes made by a resize.</summary>
    public void DrawImage(ViewTexture texture, Vector2 position, Vector2 size, Vector4? tint = null, Vector4? uv = null)
    {
        ArgumentNullException.ThrowIfNull(texture);
        AddImage(default, texture, position, size, tint, uv);
    }

    /// <summary>Draws the screen-aligned scene backdrop captured before Canvas2D and ImGui.</summary>
    public void DrawBlurredBackground(Vector2 position, Vector2 size, float opacity = 1f)
    {
        if (Size.X <= 0 || Size.Y <= 0 || size.X <= 0 || size.Y <= 0 || opacity <= 0) return;
        WantsBackdrop = true;
        BeginBatch(default, backdrop: true);
        AddQuad(position, position + size, position / Size, (position + size) / Size,
            Pack(new Vector4(1, 1, 1, opacity)));
    }

    private void AddImage(DescriptorSet set, ViewTexture? texture, Vector2 position, Vector2 size, Vector4? tint, Vector4? uv)
    {
        var rect = uv ?? new Vector4(0, 0, 1, 1);
        BeginBatch(set, texture);
        AddQuad(position, position + size, new Vector2(rect.X, rect.Y), new Vector2(rect.Z, rect.W),
            Pack(tint ?? Vector4.One));
    }

    /// <summary>
    /// Clips what is drawn until the matching <see cref="PopClip"/> to a rectangle, intersected with the clip already
    /// in force. Clips nest; the frame starts unclipped.
    /// </summary>
    public void PushClip(Vector2 position, Vector2 size)
    {
        _clips.Push(_clip);
        var max = position + size;
        _clip = new Vector4(MathF.Max(_clip.X, position.X), MathF.Max(_clip.Y, position.Y),
            MathF.Min(_clip.Z, max.X), MathF.Min(_clip.W, max.Y));
    }

    public void PopClip()
    {
        if (_clips.Count == 0) throw new InvalidOperationException("PopClip without a matching PushClip.");
        _clip = _clips.Pop();
    }

    internal void SetFrameSize(Vector2 pixels) => Size = pixels / Scale;

    /// <summary>Shows a picture over the whole surface, under everything drawn this frame and with bars where the shapes differ.</summary>
    internal void PutUnder(ViewTexture picture)
    {
        var (x, y, width, height) = PictureLimits.Fit(picture.Width, picture.Height, (int)MathF.Round(Size.X * Scale), (int)MathF.Round(Size.Y * Scale));
        _batches.Add(new Batch { ViewTexture = picture, FirstVertex = _vertices.Count, Clip = NoClip });
        AddQuad(new Vector2(x, y) / Scale, new Vector2(x + width, y + height) / Scale, Vector2.Zero, Vector2.One, uint.MaxValue);
        _batches.Insert(0, _batches[^1]);
        _batches.RemoveAt(_batches.Count - 1);
    }

    /// <summary>Takes the picture of <see cref="PutUnder"/> out again, for a canvas that keeps its drawing while the game is paused.</summary>
    internal void TakeUnder()
    {
        var under = _batches[0];
        _batches.RemoveAt(0);
        _vertices.RemoveRange(under.FirstVertex, _vertices.Count - under.FirstVertex);
    }

    /// <summary>Forgets what was drawn since the frame began, to leave the game's own drawing out of a photo.</summary>
    internal void Discard()
    {
        WantsBackdrop = false;
        _vertices.Clear();
        _batches.Clear();
    }

    /// <summary>Starts a frame: forgets last frame's shapes and clips, and reads the surface size.</summary>
    internal void BeginFrame()
    {
        WantsBackdrop = false;
        _vertices.Clear();
        _batches.Clear();
        _clips.Clear();
        _clip = NoClip;
        var scale = QueryScale();
        if (Math.Abs(scale - Scale) >= 1e-3f)
        {
            Scale = scale;
            Rebake();
        }
        _font.BeginFrame();
        var size = _window.FramebufferSize;
        SetFrameSize(new Vector2(size.X, size.Y));
    }

    /// <summary>Draws the frame's shapes over <paramref name="target"/>, in the colour attachment layout.</summary>
    internal void Record(CommandBuffer cmd, int frameIndex, Image image, ImageView target, Extent2D extent,
        ImageFilter.Input backdrop = default)
    {
        if (_vertices.Count == 0) return;
        _frameViewSets.Clear();

        var bytes = (ulong)(_vertices.Count * sizeof(Vertex2D));
        ref var buffer = ref _vertexBuffers[frameIndex];
        if (buffer is null || buffer.Size < bytes)
        {
            // Safe to replace: the frame that last used this buffer has finished.
            buffer?.Dispose();
            buffer = new GpuBuffer(_gd, Math.Max(bytes * 2, 64 * 1024), BufferUsageFlags.VertexBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        }
        buffer.Write(CollectionsMarshal.AsSpan(_vertices));
        var backdropSet = default(DescriptorSet);
        if (backdrop.View.Handle != 0)
        {
            ref var set = ref _backdropSets[frameIndex];
            if (set.Handle == 0) set = AllocateSet(_descriptorPool);
            WriteSet(set, backdrop.Sampler, backdrop.View);
            backdropSet = set;
        }

        var color = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = target,
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Load,
            StoreOp = AttachmentStoreOp.Store,
        };
        var renderingInfo = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D(new Offset2D(0, 0), extent),
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &color,
        };
        ImageCommands.ContinueColor(_vk, cmd, image);
        _vk.CmdBeginRendering(cmd, in renderingInfo);

        var viewport = new Viewport(0, 0, extent.Width, extent.Height, 0, 1);
        var scissor = new Rect2D(new Offset2D(0, 0), extent);
        _vk.CmdSetViewport(cmd, 0, 1, in viewport);
        _vk.CmdSetScissor(cmd, 0, 1, in scissor);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _pipeline);
        var vertexBuffer = buffer.Handle;
        ulong offset = 0;
        _vk.CmdBindVertexBuffers(cmd, 0, 1, in vertexBuffer, in offset);

        // Logical units (origin top left) to clip space.
        var scale = new Vector2(2f * Scale / extent.Width, 2f * Scale / extent.Height);
        var transform = new Vector4(scale, -1f, -1f);
        _vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.VertexBit, 0, (uint)sizeof(Vector4), &transform);

        foreach (var batch in _batches)
        {
            if (batch.VertexCount == 0) continue;
            if (!ScissorFor(batch.Clip, extent, out var batchScissor)) continue;
            _vk.CmdSetScissor(cmd, 0, 1, in batchScissor);
            var set = batch.Backdrop ? backdropSet
                : batch.ViewTexture is { } view ? GetViewSet(frameIndex, view) : batch.Set;
            if (set.Handle == 0) continue;
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, in set, 0, null);
            _vk.CmdDraw(cmd, (uint)batch.VertexCount, 1, (uint)batch.FirstVertex, 0);
        }
        _vk.CmdEndRendering(cmd);
    }

    /// <summary>The clip rectangle in framebuffer pixels, rounded outwards and limited to the target. False when it is empty.</summary>
    private bool ScissorFor(Vector4 clip, Extent2D extent, out Rect2D scissor)
    {
        var x0 = (int)Math.Clamp(MathF.Floor(clip.X * Scale), 0, extent.Width);
        var y0 = (int)Math.Clamp(MathF.Floor(clip.Y * Scale), 0, extent.Height);
        var x1 = (int)Math.Clamp(MathF.Ceiling(clip.Z * Scale), 0, extent.Width);
        var y1 = (int)Math.Clamp(MathF.Ceiling(clip.W * Scale), 0, extent.Height);
        scissor = new Rect2D(new Offset2D(x0, y0), new Extent2D((uint)Math.Max(0, x1 - x0), (uint)Math.Max(0, y1 - y0)));
        return x1 > x0 && y1 > y0;
    }

    /// <summary>Continues the current batch when it uses the same texture and clip, so consecutive shapes cost one draw.</summary>
    private void BeginBatch(DescriptorSet set, ViewTexture? texture = null, bool backdrop = false)
    {
        if (_batches.Count > 0 && _batches[^1].Set.Handle == set.Handle && _batches[^1].ViewTexture == texture && _batches[^1].Backdrop == backdrop && _batches[^1].Clip == _clip) return;
        _batches.Add(new Batch { Set = set, ViewTexture = texture, Backdrop = backdrop, FirstVertex = _vertices.Count, Clip = _clip });
    }

    private void AddQuad(Vector2 min, Vector2 max, Vector2 uvMin, Vector2 uvMax, uint color)
    {
        Vertex2D V(float x, float y, float u, float v) => new() { Position = new Vector2(x, y), Uv = new Vector2(u, v), Color = color };
        _vertices.Add(V(min.X, min.Y, uvMin.X, uvMin.Y));
        _vertices.Add(V(max.X, min.Y, uvMax.X, uvMin.Y));
        _vertices.Add(V(max.X, max.Y, uvMax.X, uvMax.Y));
        _vertices.Add(V(min.X, min.Y, uvMin.X, uvMin.Y));
        _vertices.Add(V(max.X, max.Y, uvMax.X, uvMax.Y));
        _vertices.Add(V(min.X, max.Y, uvMin.X, uvMax.Y));
        var last = _batches[^1];
        last.VertexCount += 6;
        _batches[^1] = last;
    }

    private static uint Pack(Vector4 color)
    {
        var c = Vector4.Clamp(color, Vector4.Zero, Vector4.One) * 255f + new Vector4(0.5f);
        return (uint)c.X | (uint)c.Y << 8 | (uint)c.Z << 16 | (uint)c.W << 24;
    }

    private DescriptorSet CreateSet(Texture texture)
    {
        if (_imageSets.Count + 1 >= MaxTextures)
            throw new InvalidOperationException($"Canvas2D can draw at most {MaxTextures - 1} different images.");
        var set = AllocateSet(_descriptorPool);
        WriteSet(set, texture);
        return set;
    }

    private DescriptorSet PageSet(Texture page)
    {
        if (_pageSets.TryGetValue(page, out var set)) return set;
        page.CanBind(_gd); // Its image is made here, so its pixels are on the way before the frame is recorded.
        if (!_freePageSets.TryPop(out set)) set = AllocateSet(_descriptorPool);
        WriteSet(set, page);
        return _pageSets[page] = set;
    }

    private DescriptorSet GetViewSet(int frameIndex, ViewTexture texture)
    {
        if (_frameViewSets.TryGetValue(texture, out var set)) return set;
        var index = _frameViewSets.Count;
        if (index >= MaxTextures)
            throw new InvalidOperationException($"Canvas2D can draw at most {MaxTextures} view textures per frame.");
        if (_viewPool.Handle == 0)
        {
            var capacity = (uint)(_viewSets.Length * MaxTextures);
            var size = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, capacity);
            var info = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                MaxSets = capacity,
                PoolSizeCount = 1,
                PPoolSizes = &size,
            };
            _vk.CreateDescriptorPool(_gd.Device, in info, null, out _viewPool).ThrowOnError("vkCreateDescriptorPool");
        }
        var sets = _viewSets[frameIndex] ??= [];
        if (index == sets.Count) sets.Add(AllocateSet(_viewPool));
        set = sets[index];
        WriteSet(set, texture.Sampler, texture.GetTarget(_gd).View);
        _frameViewSets.Add(texture, set);
        return set;
    }

    internal DescriptorSet AllocateSet(DescriptorPool pool)
    {
        var setLayout = _setLayout;
        var allocInfo = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = pool,
            DescriptorSetCount = 1,
            PSetLayouts = &setLayout,
        };
        _vk.AllocateDescriptorSets(_gd.Device, in allocInfo, out var set).ThrowOnError("vkAllocateDescriptorSets");
        return set;
    }

    internal void WriteSet(DescriptorSet set, Texture texture) => WriteSet(set, texture.Sampler, texture.View);

    private void WriteSet(DescriptorSet set, Sampler sampler, ImageView view)
    {
        var imageInfo = new DescriptorImageInfo(sampler, view, ImageLayout.ShaderReadOnlyOptimal);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imageInfo,
        };
        _vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
    }

    public void Dispose()
    {
        foreach (var buffer in _vertexBuffers) buffer?.Dispose();
        _vk.DestroyPipeline(_gd.Device, _pipeline, null);
        _vk.DestroyPipelineLayout(_gd.Device, _pipelineLayout, null);
        _vk.DestroyDescriptorPool(_gd.Device, _descriptorPool, null);
        if (_viewPool.Handle != 0) _vk.DestroyDescriptorPool(_gd.Device, _viewPool, null);
        _vk.DestroyDescriptorSetLayout(_gd.Device, _setLayout, null);
        _atlas.Dispose();
        _font.Dispose();
    }
}
